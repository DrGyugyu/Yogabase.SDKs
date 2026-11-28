"""Headless password sign-in: the identity cookie from ``/auth/login`` stands in for the browser in the PKCE code flow."""

from __future__ import annotations

import asyncio
import base64
import binascii
import hashlib
import hmac
import json
import re
import secrets
import time
from contextlib import nullcontext
from typing import Any
from urllib.parse import parse_qsl, quote, urlsplit

import httpx
from kiota_abstractions.authentication import AuthenticationProvider
from kiota_abstractions.request_information import RequestInformation

from ._gateway import normalize_host, read_problem
from .delivery import platform_ssl_context


class YogabaseAuthError(Exception):
    """A refused sign-in or token request: the gateway's ``status`` and ``code`` and the ``correlation_id`` to quote."""

    def __init__(self, message: str, status: int, code: str, correlation_id: str | None = None) -> None:
        super().__init__(message)
        self.status, self.code, self.correlation_id = status, code, correlation_id


def _refusal(response: httpx.Response) -> YogabaseAuthError:
    problem = read_problem(response)
    error = (problem.problem or {}).get("error")  # a token endpoint names its code "error", the gateway "code"
    return YogabaseAuthError(problem.message, problem.status, error if isinstance(error, str) else problem.code, problem.correlation_id)


_TOKEN = re.compile(r"[\x20-\x7e]+")  # an access or refresh token as RFC 6749 appendix A writes one: printable ASCII


def _is_token(value: Any) -> bool:
    return isinstance(value, str) and _TOKEN.fullmatch(value) is not None


_MAXIMUM_ID_TOKEN_LENGTH = 64 * 1024  # the gateway's identity token is about a kilobyte; its access token is the large one
_MAXIMUM_SUBJECT_LENGTH = 256
# The hash behind an at_hash, by the identity token's signing algorithm: the asymmetric JWS algorithms only. "none" is
# unsigned, and an HMAC would be keyed with a client secret that a public client does not have.
_TOKEN_HASHES = {f"{family}{bits}": f"sha{bits}" for family in ("RS", "PS", "ES") for bits in (256, 384, 512)}
_BASE64URL = re.compile(r"[A-Za-z0-9_-]+")


def _id_token_invalid(reason: str) -> YogabaseAuthError:
    return YogabaseAuthError(f"The Yogabase authorization server returned an identity token that {reason}.", 502, "id_token_invalid")


def _jwt_segment(segment: str) -> dict[str, Any] | None:
    """One base64url segment of a compact JWT as the JSON object it encodes, or None."""
    if _BASE64URL.fullmatch(segment) is None or len(segment) % 4 == 1:
        return None
    try:
        value = json.loads(base64.urlsafe_b64decode(segment + "=" * (-len(segment) % 4)).decode("utf-8"))
    except (ValueError, binascii.Error):
        return None
    return value if isinstance(value, dict) else None


def _identity_token_subject(id_token: str, issuer: str | None, client_id: str, access_token: str) -> str:
    """The user id an identity token names (OpenID Connect Core 1.0 section 2), for display and correlation, never for an
    authorization decision: the gateway makes those from the access token, which it encrypts for itself. The token came
    straight from the issuer's token endpoint over this exchange's own connection, which section 3.1.3.7 accepts in place
    of checking its signature, and this client holds no keys, so the signature is not checked. What ties it to this
    client and exchange is checked, as the .NET client checks it: a compact JWS under an asymmetric algorithm, the
    discovered issuer exactly, this client in ``aud`` and as ``azp`` when present (required with several audiences), a
    bounded, trimmed ``sub``, and, when it carries one, an ``at_hash`` of the access token beside it. Its times are not
    compared with this machine's clock."""
    parts = id_token.split(".") if len(id_token) <= _MAXIMUM_ID_TOKEN_LENGTH else []
    if len(parts) != 3 or not all(parts):
        raise _id_token_invalid("is not a signed JWT of a bounded size")
    header, claims = _jwt_segment(parts[0]), _jwt_segment(parts[1])
    if header is None or claims is None:
        raise _id_token_invalid("is not readable")
    algorithm = header.get("alg")
    hash_name = _TOKEN_HASHES.get(algorithm) if isinstance(algorithm, str) else None
    if hash_name is None:
        raise _id_token_invalid("is not signed with an asymmetric algorithm")
    if issuer is None or claims.get("iss") != issuer:
        raise _id_token_invalid("names another issuer")
    audience = claims.get("aud")
    audiences = [audience] if isinstance(audience, str) else audience if isinstance(audience, list) and all(isinstance(item, str) for item in audience) else []
    if client_id not in audiences or (len(audiences) > 1 and "azp" not in claims) or ("azp" in claims and claims["azp"] != client_id):
        raise _id_token_invalid("was not issued to this client")
    subject = claims.get("sub")
    if not isinstance(subject, str) or not subject.strip() or len(subject) > _MAXIMUM_SUBJECT_LENGTH or subject != subject.strip():
        raise _id_token_invalid("names no usable user id")
    try:
        subject.encode("utf-8")  # a lone surrogate, which JSON's \u escapes can carry, is no user id
    except UnicodeEncodeError:
        raise _id_token_invalid("names no usable user id") from None
    if "at_hash" in claims:
        digest = hashlib.new(hash_name, access_token.encode("ascii")).digest()
        if claims["at_hash"] != base64.urlsafe_b64encode(digest[: len(digest) // 2]).rstrip(b"=").decode():
            raise _id_token_invalid("belongs to another access token")
    return subject


class YogabaseSession(AuthenticationProvider):
    """A signed-in user's tokens, refreshed when about to expire. It is the Kiota authentication provider (the
    bearer goes to the gateway only); the authored clients take ``get_access_token`` as their ``access_token``.

    A refresh can end the session: the gateway rotates refresh tokens with no reuse leeway, so a 200 answer has redeemed the
    one sent whatever its body turned out to be, and ``400 invalid_grant`` says the token is invalid, expired, revoked or
    already redeemed (RFC 6749 section 5.2). After either, ``access_token`` is empty, ``refresh_token`` is ``None`` and
    ``get_access_token`` raises ``401 authentication_required`` until the user signs in again. Any other refusal, and a
    refresh that is never answered, keeps the tokens.

    ``user_id`` names the signed-in user: the ``sub`` of the identity token the token endpoint returned, held to this
    client as the .NET client's ``Subject`` is (a failing token is ``502 id_token_invalid`` and nothing is kept), for
    display and correlation only. It is ``None`` for a sign-in answered without one; a refresh keeps it, and one whose
    identity token names another user ends the session."""

    def __init__(self, gateway_host: str, project_id: str, client_id: str, token_endpoint: str, http_client: httpx.AsyncClient | None,
                 issuer: str | None = None, revocation_endpoint: str | None = None) -> None:
        self.gateway_host, self.project_id = gateway_host, project_id
        self.access_token, self.refresh_token, self.user_id = "", None, None
        self._client_id, self._token_endpoint, self._http_client = client_id, token_endpoint, http_client
        self._issuer, self._revocation_endpoint = issuer, revocation_endpoint
        self._expires_at, self._lock = 0.0, asyncio.Lock()

    async def get_access_token(self) -> str:
        async with self._lock:  # the refresh token rotates, so two callers must not both spend it
            if self.refresh_token and time.monotonic() > self._expires_at - 60:
                async with _open(self._http_client) as http:
                    await self._token_request(http, {"grant_type": "refresh_token", "refresh_token": self.refresh_token})
            if not self.access_token:
                raise YogabaseAuthError("This session has ended: sign in again.", 401, "authentication_required")
            return self.access_token

    async def sign_out(self) -> None:
        """Signs out at the gateway, then drops the tokens. The logout carries the access token as a bearer, which revokes
        the authorization the tokens belong to, so the refresh token is refused from then on (the user's other devices stay
        signed in). An access token within a minute of its expiry is not sent, and the refresh token is revoked at the
        discovery document's ``revocation_endpoint`` (RFC 7009) instead; nothing is refreshed to sign out. A gateway that
        advertises none predates revocation, and its refresh token lapses on its own. A refusal of either step raises
        :class:`YogabaseAuthError` and keeps the tokens, so the call can be repeated. A session holding no tokens sends nothing."""
        async with self._lock:
            if not self.access_token and not self.refresh_token:
                return
            bearer = self.access_token if self.access_token and time.monotonic() < self._expires_at - 60 else None
            async with _open(self._http_client) as http:
                response = await http.post(f"{self.gateway_host}/auth/logout", headers={"Authorization": f"Bearer {bearer}"} if bearer else {})
                if response.status_code != 204:
                    raise _refusal(response)
                if bearer is None and self.refresh_token and self._revocation_endpoint:
                    response = await http.post(self._revocation_endpoint, data={
                        "token": self.refresh_token, "token_type_hint": "refresh_token", "client_id": self._client_id})
                    if response.status_code != 200:
                        problem = read_problem(response)
                        error = (problem.problem or {}).get("error")
                        raise YogabaseAuthError("The Yogabase authorization server did not revoke the refresh token.", problem.status,
                                                error if isinstance(error, str) else "token_revocation_failed", problem.correlation_id)
            self._end()

    async def authenticate_request(self, request: RequestInformation, additional_authentication_context: dict[str, Any] | None = None) -> None:
        if request.url.lower().startswith(self.gateway_host.lower() + "/"):  # never send the token to another host
            request.headers.try_add("Authorization", f"Bearer {await self.get_access_token()}")

    async def _token_request(self, http: httpx.AsyncClient, fields: dict[str, str]) -> None:
        refresh = fields["grant_type"] == "refresh_token"
        response = await http.post(self._token_endpoint, data={"client_id": self._client_id, **fields})
        if response.status_code != 200:
            refusal = _refusal(response)
            if refresh and (refusal.status, refusal.code) == (400, "invalid_grant"):
                self._end()
            raise refusal
        try:
            body = response.json()
            access, kind, lifetime, renewed = body["access_token"], body["token_type"], body["expires_in"], body.get("refresh_token")
            id_token = body.get("id_token")
            if not (_is_token(access) and (renewed is None or _is_token(renewed)) and isinstance(kind, str) and kind.lower() == "bearer"
                    and type(lifetime) is int and 1 <= lifetime <= 86_400 and (id_token is None or (isinstance(id_token, str) and id_token))):
                raise ValueError
        except (ValueError, KeyError, TypeError, AttributeError):
            if refresh:
                self._end()  # the 200 redeemed the refresh token that was sent: never keep it to send again
            raise YogabaseAuthError("The token endpoint returned an invalid token response.", 502, "token_response_invalid") from None
        # A refresh without an identity token continues the same user, and one naming another user is refused (OpenID
        # Connect Core 1.0 section 12.2); like any refused refresh answer, that ends the session.
        user_id = self.user_id if refresh else None
        if id_token is not None:
            try:
                named = _identity_token_subject(id_token, self._issuer, self._client_id, access)
                if user_id is not None and named != user_id:
                    raise _id_token_invalid("names another user than the session it refreshes")
            except YogabaseAuthError:
                if refresh:
                    self._end()
                raise
            user_id = named
        self.access_token, self.refresh_token, self._expires_at, self.user_id = access, renewed, time.monotonic() + lifetime, user_id

    def _end(self) -> None:
        self.access_token, self.refresh_token, self._expires_at, self.user_id = "", None, 0.0, None


def _open(client: httpx.AsyncClient | None):
    return nullcontext(client) if client is not None else httpx.AsyncClient(verify=platform_ssl_context())


async def _read(http: httpx.AsyncClient, url: str, *names: str, lists: tuple[str, ...] = (), optional: tuple[str, ...] = ()) -> list[Any]:
    """The named members of the JSON object at ``url``: each a non-empty string, or for a name in ``lists`` a non-empty list of
    them; a name in ``optional`` may be absent, and is then ``None``."""
    response = await http.get(url)
    if response.status_code != 200:
        raise _refusal(response)
    try:
        body = response.json()
        values = [body.get(name) if name in optional else body[name] for name in names]
        for name, value in zip(names, values):
            if value is None and name in optional:
                continue
            strings = value if name in lists and isinstance(value, list) else [value] if name not in lists else []
            if not strings or not all(isinstance(item, str) and item for item in strings):
                raise ValueError
        return values
    except (ValueError, KeyError, TypeError, AttributeError):
        raise YogabaseAuthError(f"{url} did not return {', '.join(names)}.", 502, "response_invalid") from None


def _s256(verifier: str) -> str:
    return base64.urlsafe_b64encode(hashlib.sha256(verifier.encode("ascii")).digest()).rstrip(b"=").decode()


async def _discover(http: httpx.AsyncClient, gateway: str, publishable_key: str) -> tuple[Any, ...]:
    """The bootstrap's project, client, redirect URIs and scopes, the two endpoints the code flow calls, and the issuer and
    revocation endpoint, which a gateway from before 2026-11-25 may not name."""
    project_id, client_id, redirect_uris, scopes, discovery = await _read(
        http, f"{gateway}/v1/client-config/{quote(publishable_key, safe='')}",
        "projectId", "oidcPublicClientId", "oidcRedirectUris", "oidcScopes", "oidcDiscoveryEndpoint", lists=("oidcRedirectUris", "oidcScopes"))
    authorize_url, token_url, issuer, revoke_url = await _read(
        http, discovery, "authorization_endpoint", "token_endpoint", "issuer", "revocation_endpoint", optional=("issuer", "revocation_endpoint"))
    if not all(url.startswith(gateway + "/") for url in (authorize_url, token_url, revoke_url) if url is not None):
        raise YogabaseAuthError("The discovery document points outside the gateway.", 502, "oidc_discovery_invalid")
    return project_id, client_id, redirect_uris, scopes, authorize_url, token_url, issuer, revoke_url


def _read_redirect(redirect: str, registered: str, state: str) -> str:
    """The code in what came back to ``registered``, held to that address and to the ``state`` sent."""
    location, expected = urlsplit(redirect), urlsplit(registered)
    if (location.scheme, location.netloc.lower(), location.path) != (expected.scheme, expected.netloc.lower(), expected.path) or location.fragment:
        raise YogabaseAuthError("The authorization response used another redirect URI.", 400, "authorization_redirect_mismatch")
    pairs = parse_qsl(location.query, keep_blank_values=True)
    query = dict(pairs)
    if len(query) != len(pairs) or not hmac.compare_digest(query.get("state", "").encode(), state.encode()):
        raise YogabaseAuthError("The authorization response repeats a parameter or came back with another state.", 400, "authorization_response_invalid")
    if "error" in query:
        raise YogabaseAuthError("The authorization server rejected sign-in.", 400, query["error"])
    if not query.get("code"):
        raise YogabaseAuthError("The authorization response lacks a code.", 400, "authorization_response_invalid")
    return query["code"]


async def _authorize(http: httpx.AsyncClient, gateway: str, found: tuple[Any, ...], http_client: httpx.AsyncClient | None) -> YogabaseSession:
    """The PKCE code flow, the identity cookie just set answering ``/connect/authorize`` whose redirect is read, never followed."""
    project_id, client_id, redirect_uris, scopes, authorize_url, token_url, issuer, revoke_url = found
    redirect_uri = redirect_uris[0]
    verifier, state = secrets.token_urlsafe(48), secrets.token_urlsafe(32)
    response = await http.get(authorize_url, follow_redirects=False, params={
        "response_type": "code", "client_id": client_id, "redirect_uri": redirect_uri, "scope": " ".join(scopes),
        "code_challenge": _s256(verifier), "code_challenge_method": "S256", "state": state})
    if response.status_code != 302 or "location" not in response.headers:
        raise _refusal(response)  # without the cookie this is 401 interactive_login_required
    code = _read_redirect(response.headers["location"], redirect_uri, state)
    session = YogabaseSession(gateway, project_id, client_id, token_url, http_client, issuer, revoke_url)
    await session._token_request(http, {"grant_type": "authorization_code", "code": code, "redirect_uri": redirect_uri, "code_verifier": verifier})
    return session


async def sign_in_with_password(
    gateway_host: str,
    publishable_key: str,
    email: str,
    password: str,
    *,
    mfa_code: str | None = None,
    recovery_code: str | None = None,
    http_client: httpx.AsyncClient | None = None,
) -> YogabaseSession:
    """Signs in with no browser: logs in for the identity cookie, then runs the PKCE code flow with that cookie
    answering ``/connect/authorize``, whose redirect is read and never followed. A refusal is a
    :class:`YogabaseAuthError` with the gateway's code: ``invalid_credentials`` (401: a wrong password, an
    unknown, unconfirmed or locked account, never told apart), ``credentials_required`` (400: no address or
    password), ``mfa_enrollment_required`` (403), ``authentication_rate_limited`` (429), and ``mfa_required`` (202)
    for an account with MFA and neither ``mfa_code`` nor ``recovery_code``: call again with the authenticator code,
    or with one unused recovery code for a user who lost the authenticator (``400 recovery_code_invalid``,
    ``401 mfa_challenge_missing``; an account without MFA signs in without spending it). A ``http_client`` you pass
    must keep cookies and not follow redirects (httpx's default)."""
    if mfa_code is not None and recovery_code is not None:
        raise ValueError("pass mfa_code or recovery_code, not both")
    if recovery_code is not None and (not recovery_code or len(recovery_code) > 256 or recovery_code != recovery_code.strip()):
        raise ValueError("recovery_code must be 1 to 256 characters with no surrounding white space")
    gateway = normalize_host(gateway_host, False)
    async with _open(http_client) as http:
        found = await _discover(http, gateway, publishable_key)

        response = await http.post(f"{gateway}/auth/login", json={"email": email, "password": password})
        if response.status_code == 202:
            if recovery_code is not None:
                response = await http.post(f"{gateway}/auth/mfa/recovery/use", json={"code": recovery_code})
            elif mfa_code is None:
                raise YogabaseAuthError("Complete the second authentication factor: pass mfa_code.", 202, "mfa_required")
            else:
                response = await http.post(f"{gateway}/auth/mfa/verify", json={"code": mfa_code})
        if response.status_code != 204:
            raise _refusal(response)

        return await _authorize(http, gateway, found, http_client)


class ExternalSignIn:
    """A started external sign-in: open ``authorization_url`` in the system browser, then pass the address it is redirected to, with this
    object, to :func:`complete_external_sign_in`, once. It holds the verifier and the cookies the gateway sets, not an HTTP client: nothing to close."""

    def __init__(self, authorization_url: str, gateway: str, key: str, route: str, redirect_uri: str, state: str, verifier: str) -> None:
        self.authorization_url = authorization_url
        self._gateway, self._key, self._route, self._redirect_uri = gateway, key, route, redirect_uri
        self._state, self._verifier, self._cookies = state, verifier, httpx.Cookies()
        self._status: int | None = None  # what the callback answered: the code is spent once it has (202 awaits the MFA code)


async def start_external_sign_in(
    gateway_host: str,
    publishable_key: str,
    provider: str,
    redirect_uri: str,
    *,
    http_client: httpx.AsyncClient | None = None,
) -> ExternalSignIn:
    """Starts signing in with a provider the project configured, under the id it gave it (``google``, ``microsoft``, ``apple``);
    ``redirect_uri`` must be one the project registered. Only the S256 challenge of a random verifier is sent. A refusal is a
    :class:`YogabaseAuthError` with the gateway's code, or ``external_start_invalid`` for an answer that is not an https address and a state.
    A ``http_client`` you pass here and to the completion must keep cookies and not follow redirects."""
    gateway, verifier = normalize_host(gateway_host, False), secrets.token_urlsafe(48)
    route = f"{gateway}/auth/external/{quote(provider, safe='')}"
    async with _open(http_client) as http:
        response = await http.post(f"{route}/start", json={"redirectUri": redirect_uri, "codeChallenge": _s256(verifier)})
        if response.status_code != 200:
            raise _refusal(response)
        try:
            body = response.json()
            url, state = body["authorizationUrl"], body["state"]
            if not (isinstance(url, str) and isinstance(state, str) and state and urlsplit(url).scheme == "https" and urlsplit(url).hostname):
                raise ValueError
        except (ValueError, KeyError, TypeError):
            raise YogabaseAuthError("The gateway returned an invalid external sign-in start.", 502, "external_start_invalid") from None
        return ExternalSignIn(url, gateway, publishable_key, route, redirect_uri, state, verifier)


async def complete_external_sign_in(
    pending: ExternalSignIn,
    redirect: str,
    *,
    mfa_code: str | None = None,
    http_client: httpx.AsyncClient | None = None,
) -> YogabaseSession:
    """Completes ``pending`` from ``redirect``, the full address the browser was redirected to, then signs in as :func:`sign_in_with_password`
    does. A redirect with another state, an ``error``, no code or another address ends the call before any request. A refusal is a
    :class:`YogabaseAuthError` with the gateway's code. An account with MFA raises ``mfa_required`` (202): call again with ``mfa_code=``."""
    async with _open(http_client) as http:
        http.cookies.update(pending._cookies)
        try:
            code = _read_redirect(redirect, pending._redirect_uri, pending._state) if pending._status is None else ""
            found = await _discover(http, pending._gateway, pending._key)  # a bad discovery document ends the call before the one-time code is sent
            if pending._status is None:
                response = await http.post(f"{pending._route}/callback", json={"code": code, "state": pending._state, "codeVerifier": pending._verifier})
                if response.status_code not in (202, 204):
                    raise _refusal(response)
                pending._status = response.status_code
            if pending._status == 202:
                if mfa_code is None:
                    raise YogabaseAuthError("Complete the second authentication factor: pass mfa_code.", 202, "mfa_required")
                response = await http.post(f"{pending._gateway}/auth/mfa/verify", json={"code": mfa_code})
                if response.status_code != 204:
                    raise _refusal(response)
                pending._status = 204
            return await _authorize(http, pending._gateway, found, http_client)
        finally:
            pending._cookies = httpx.Cookies(http.cookies)  # the second factor's cookie and a retry need what the gateway has set

"""The signed-in user's id from the identity token, signing out at the gateway, and the recovery-code sign-in."""

import base64
import hashlib
import json
import unittest
from contextlib import aclosing
from urllib.parse import parse_qs

import httpx

from yogabase_client import YogabaseAuthError, sign_in_with_password

GATEWAY = "https://apps.example.test"
REDIRECT = "https://app.example.test/callback"
PROJECT = "11111111-1111-4111-8111-111111111111"
ISSUER = f"{GATEWAY}/p/{PROJECT}"
CLIENT = "client-1"
USER_A = "0b6f3c1e-7a42-4d4e-9f1a-2c3b4d5e6f70"
USER_B = "9c8d7e6f-5a4b-4c3d-8e2f-1a0b9c8d7e6f"
CONFIG = {"projectId": PROJECT, "oidcPublicClientId": CLIENT, "oidcRedirectUris": [REDIRECT], "oidcScopes": ["openid", "offline_access"],
          "oidcDiscoveryEndpoint": f"{GATEWAY}/.well-known/openid-configuration"}
DISCOVERY = {"issuer": ISSUER, "authorization_endpoint": f"{GATEWAY}/connect/authorize", "token_endpoint": f"{GATEWAY}/connect/token",
             "revocation_endpoint": f"{GATEWAY}/connect/revoke"}
COOKIE = {"Set-Cookie": "yogabase.project.identity=cookie-1; Path=/; Secure; HttpOnly"}


def b64url(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def at_hash(access_token: str, name: str = "sha256") -> str:
    digest = hashlib.new(name, access_token.encode("ascii")).digest()
    return b64url(digest[: len(digest) // 2])


def claims(sub: str = USER_A, access_token: str = "access-1", **changes) -> dict:
    values = {"iss": ISSUER, "aud": CLIENT, "azp": CLIENT, "sub": sub, "at_hash": at_hash(access_token), "iat": 1, "exp": 2}
    values.update(changes)
    return {name: value for name, value in values.items() if value is not None}


def id_token(payload: dict | None = None, alg: str = "RS256", raw_payload: str | None = None) -> str:
    # The client does not verify the signature (it holds no keys), so these bytes stand in for one.
    return f"{b64url(json.dumps({'alg': alg, 'kid': 'k1'}).encode())}.{raw_payload or b64url(json.dumps(payload).encode())}.c2lnbmF0dXJl"


def tokens(access: str = "access-1", refresh: str = "refresh-1", identity: object = None, expires_in: int = 3600) -> dict:
    body = {"access_token": access, "token_type": "Bearer", "expires_in": expires_in, "refresh_token": refresh}
    if identity is not None:
        body["id_token"] = identity
    return body


def problem(status: int, code: str, **members) -> httpx.Response:
    return httpx.Response(status, json={"status": status, "code": code, **members}, headers={"Content-Type": "application/problem+json"})


class Gateway:
    """The sign-in, logout and revocation routes. ``token`` answers each token request in turn (the last one repeats)."""

    def __init__(self, token=None, discovery=DISCOVERY, login=204, recovery=None, logout=None, revoke=None):
        self.requests: list[httpx.Request] = []
        self.token = list(token or [tokens(identity=id_token(claims()))])
        self.discovery, self.login, self.recovery, self.logout, self.revoke = discovery, login, recovery, logout, revoke

    @property
    def paths(self) -> list[str]:
        return [request.url.path for request in self.requests]

    def __call__(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        path = request.url.path
        if path.startswith("/v1/client-config/"):
            return httpx.Response(200, json=CONFIG)
        if path == "/.well-known/openid-configuration":
            return httpx.Response(200, json=self.discovery)
        if path == "/auth/login":
            return httpx.Response(202, headers={"Set-Cookie": "yogabase.mfa=mfa-1; Path=/"}) if self.login == 202 else httpx.Response(204, headers=COOKIE)
        if path == "/auth/mfa/recovery/use":
            return self.recovery or httpx.Response(204, headers=COOKIE)
        if path == "/connect/authorize":
            if "cookie-1" not in request.headers.get("cookie", ""):
                return problem(401, "interactive_login_required")
            state = parse_qs(request.url.query.decode())["state"][0]
            return httpx.Response(302, headers={"Location": f"{REDIRECT}?code=code-1&state={state}"})
        if path == "/connect/token":
            answer = self.token.pop(0) if len(self.token) > 1 else self.token[0]
            return answer if isinstance(answer, httpx.Response) else httpx.Response(200, json=answer)
        if path == "/auth/logout":
            return self.logout or httpx.Response(204)
        if path == "/connect/revoke":
            return self.revoke or httpx.Response(200)
        raise AssertionError(f"unexpected request to {path}")


async def signed_in(gateway: Gateway, **options):
    client = httpx.AsyncClient(transport=httpx.MockTransport(gateway))
    session = await sign_in_with_password(GATEWAY, "sy_pub_test", "user@example.com", "pw", http_client=client, **options)
    return client, session


class UserIdTests(unittest.IsolatedAsyncioTestCase):
    async def test_the_session_names_the_user_and_a_sign_in_without_an_identity_token_names_nobody(self) -> None:
        client, session = await signed_in(Gateway())
        async with aclosing(client):
            self.assertEqual(session.user_id, USER_A)
        client, bare = await signed_in(Gateway(token=[tokens()]))
        async with aclosing(client):
            self.assertIsNone(bare.user_id)
            self.assertEqual(await bare.get_access_token(), "access-1")

    async def test_an_identity_token_held_to_this_client_as_dotnet_holds_it_is_accepted(self) -> None:
        accepted = {
            "an audience list with this client as authorized party": id_token(claims(aud=[CLIENT, f"yogabase:project:{PROJECT}"])),
            "one audience and no authorized party": id_token(claims(azp=None)),
            "no access-token hash": id_token(claims(at_hash=None)),
            "RS512 with its own hash": id_token(claims(at_hash=at_hash("access-1", "sha512")), alg="RS512"),
        }
        for name, identity in accepted.items():
            client, session = await signed_in(Gateway(token=[tokens(identity=identity)]))
            async with aclosing(client):
                self.assertEqual(session.user_id, USER_A, name)

    async def test_an_identity_token_that_is_not_this_clients_is_refused_and_nothing_is_kept(self) -> None:
        header = lambda alg: b64url(json.dumps({"alg": alg}).encode())  # noqa: E731
        body = b64url(json.dumps(claims()).encode())
        refused = {
            "another issuer": id_token(claims(iss=f"{GATEWAY}/p/33333333-3333-4333-8333-333333333333")),
            "an issuer with a trailing slash": id_token(claims(iss=ISSUER + "/")),
            "no issuer": id_token(claims(iss=None)),
            "another audience": id_token(claims(aud="another-client", azp=None)),
            "no audience": id_token(claims(aud=None)),
            "an audience that is a number": id_token(claims(aud=7)),
            "two audiences without an authorized party": id_token(claims(aud=[CLIENT, "another-client"], azp=None)),
            "another authorized party": id_token(claims(azp="another-client")),
            "another access token's hash": id_token(claims(at_hash=at_hash("access-2"))),
            "no subject": id_token(claims(sub=None)),
            "a blank subject": id_token(claims(sub="  ")),
            "a subject with white space around it": id_token(claims(sub=f" {USER_A}")),
            "a subject over 256 characters": id_token(claims(sub="s" * 257)),
            "a subject holding a lone surrogate": id_token(raw_payload=b64url(json.dumps(claims()).replace(USER_A, "\\ud800").encode())),
            "an unsigned token": f"{header('none')}.{body}.",
            "an HMAC token": f"{header('HS256')}.{body}.c2ln",
            "an encrypted token": f"{header('RSA-OAEP')}.a.b.c.d",
            "a payload that is not JSON": f"{header('RS256')}.{b64url(b'not json')}.c2ln",
            "a payload that is not UTF-8": f"{header('RS256')}.{b64url(bytes([0x7B, 0xFF, 0x7D]))}.c2ln",
            "a payload that is an array": f"{header('RS256')}.{b64url(b'[]')}.c2ln",
            "a segment that is not base64url": f"{header('RS256')}.e30+.c2ln",
            "a token over 64 KiB": id_token(claims(pad="p" * 70_000)),
        }
        for name, identity in refused.items():
            gateway = Gateway(token=[tokens(identity=identity)])
            async with httpx.AsyncClient(transport=httpx.MockTransport(gateway)) as client:
                with self.assertRaises(YogabaseAuthError, msg=name) as raised:
                    await sign_in_with_password(GATEWAY, "sy_pub_test", "user@example.com", "pw", http_client=client)
            self.assertEqual((raised.exception.status, raised.exception.code), (502, "id_token_invalid"), name)
        no_issuer = {name: value for name, value in DISCOVERY.items() if name != "issuer"}
        async with httpx.AsyncClient(transport=httpx.MockTransport(Gateway(discovery=no_issuer))) as client:
            with self.assertRaises(YogabaseAuthError) as raised:
                await sign_in_with_password(GATEWAY, "sy_pub_test", "user@example.com", "pw", http_client=client)
        self.assertEqual(raised.exception.code, "id_token_invalid")
        for identity in (42, ""):
            async with httpx.AsyncClient(transport=httpx.MockTransport(Gateway(token=[tokens(identity=identity)]))) as client:
                with self.assertRaises(YogabaseAuthError) as raised:
                    await sign_in_with_password(GATEWAY, "sy_pub_test", "user@example.com", "pw", http_client=client)
            self.assertEqual(raised.exception.code, "token_response_invalid", repr(identity))

    async def test_a_refresh_keeps_the_user_id_and_one_naming_another_user_ends_the_session(self) -> None:
        first = tokens(identity=id_token(claims()), expires_in=30)
        for second, expected in (
            (tokens("access-2", "refresh-2", id_token(claims(access_token="access-2"))), USER_A),
            (tokens("access-2", "refresh-2"), USER_A),
        ):
            client, session = await signed_in(Gateway(token=[first, second]))
            async with aclosing(client):
                self.assertEqual(await session.get_access_token(), "access-2")
                self.assertEqual(session.user_id, expected)
        gateway = Gateway(token=[first, tokens("access-2", "refresh-2", id_token(claims(USER_B, "access-2")))])
        client, session = await signed_in(gateway)
        async with aclosing(client):
            with self.assertRaises(YogabaseAuthError) as raised:
                await session.get_access_token()
            self.assertEqual(raised.exception.code, "id_token_invalid")
            self.assertIsNone(session.user_id)
            self.assertIsNone(session.refresh_token)
            with self.assertRaises(YogabaseAuthError) as ended:
                await session.get_access_token()
            self.assertEqual(ended.exception.code, "authentication_required")
            self.assertEqual(gateway.paths.count("/connect/token"), 2)


class SignOutTests(unittest.IsolatedAsyncioTestCase):
    async def test_signing_out_sends_the_bearer_to_the_logout_and_drops_the_tokens(self) -> None:
        gateway = Gateway()
        client, session = await signed_in(gateway)
        async with aclosing(client):
            await session.sign_out()
            self.assertEqual(gateway.paths[-1], "/auth/logout")
            self.assertEqual(gateway.requests[-1].headers.get("authorization"), "Bearer access-1")
            self.assertEqual((session.access_token, session.refresh_token, session.user_id), ("", None, None))
            await session.sign_out()  # nothing held: nothing sent
            self.assertEqual(gateway.paths.count("/auth/logout"), 1)

    async def test_an_expiring_access_token_is_not_sent_and_the_refresh_token_is_revoked(self) -> None:
        gateway = Gateway(token=[tokens(expires_in=30), problem(500, "must_not_refresh")])
        client, session = await signed_in(gateway)
        async with aclosing(client):
            await session.sign_out()
            self.assertEqual(gateway.paths[-2:], ["/auth/logout", "/connect/revoke"])
            self.assertIsNone(gateway.requests[-2].headers.get("authorization"))
            self.assertEqual(parse_qs(gateway.requests[-1].content.decode()),
                             {"token": ["refresh-1"], "token_type_hint": ["refresh_token"], "client_id": [CLIENT]})
            self.assertEqual(gateway.paths.count("/connect/token"), 1)
            self.assertEqual(session.access_token, "")

    async def test_a_refused_sign_out_keeps_the_tokens_so_it_can_be_repeated(self) -> None:
        client, session = await signed_in(Gateway(logout=problem(503, "unavailable")))
        async with aclosing(client):
            with self.assertRaises(YogabaseAuthError) as raised:
                await session.sign_out()
            self.assertEqual((raised.exception.status, raised.exception.code), (503, "unavailable"))
            self.assertEqual(session.access_token, "access-1")
        for answer, status, code in ((httpx.Response(400, json={"error": "invalid_client"}), 400, "invalid_client"),
                                     (httpx.Response(503), 503, "token_revocation_failed")):
            gateway = Gateway(token=[tokens(expires_in=30)], revoke=answer)
            client, session = await signed_in(gateway)
            async with aclosing(client):
                with self.assertRaises(YogabaseAuthError) as raised:
                    await session.sign_out()
                self.assertEqual((raised.exception.status, raised.exception.code), (status, code))
                self.assertEqual(session.refresh_token, "refresh-1")
                gateway.revoke = None
                await session.sign_out()
                self.assertIsNone(session.refresh_token)

    async def test_a_gateway_without_a_revocation_endpoint_is_signed_out_of_with_the_logout_alone(self) -> None:
        discovery = {name: value for name, value in DISCOVERY.items() if name != "revocation_endpoint"}
        gateway = Gateway(token=[tokens(identity=id_token(claims()), expires_in=30)], discovery=discovery)
        client, session = await signed_in(gateway)
        async with aclosing(client):
            await session.sign_out()
            self.assertEqual(gateway.paths[-1], "/auth/logout")
            self.assertNotIn("/connect/revoke", gateway.paths)

    async def test_a_revocation_endpoint_outside_the_gateway_is_refused_before_the_password_is_sent(self) -> None:
        gateway = Gateway(discovery={**DISCOVERY, "revocation_endpoint": "https://elsewhere.example.test/connect/revoke"})
        async with httpx.AsyncClient(transport=httpx.MockTransport(gateway)) as client:
            with self.assertRaises(YogabaseAuthError) as raised:
                await sign_in_with_password(GATEWAY, "sy_pub_test", "user@example.com", "pw", http_client=client)
        self.assertEqual(raised.exception.code, "oidc_discovery_invalid")
        self.assertNotIn("/auth/login", gateway.paths)


class RecoveryCodeTests(unittest.IsolatedAsyncioTestCase):
    async def test_a_recovery_code_completes_the_sign_in_the_password_started(self) -> None:
        gateway = Gateway(login=202)
        client, session = await signed_in(gateway, recovery_code="recovery-1")
        async with aclosing(client):
            self.assertEqual(gateway.paths[2:], ["/auth/login", "/auth/mfa/recovery/use", "/connect/authorize", "/connect/token"])
            self.assertEqual(json.loads(gateway.requests[3].content), {"code": "recovery-1"})
            self.assertIn("mfa-1", gateway.requests[3].headers.get("cookie", ""))
            self.assertEqual(session.user_id, USER_A)
        plain = Gateway()
        client, _ = await signed_in(plain, recovery_code="recovery-1")
        async with aclosing(client):
            self.assertNotIn("/auth/mfa/recovery/use", plain.paths)

    async def test_a_refused_recovery_code_requests_no_token(self) -> None:
        for status, code in ((400, "recovery_code_invalid"), (401, "mfa_challenge_missing"), (429, "authentication_rate_limited")):
            gateway = Gateway(login=202, recovery=problem(status, code))
            async with httpx.AsyncClient(transport=httpx.MockTransport(gateway)) as client:
                with self.assertRaises(YogabaseAuthError) as raised:
                    await sign_in_with_password(GATEWAY, "sy_pub_test", "user@example.com", "pw", recovery_code="recovery-1", http_client=client)
            self.assertEqual((raised.exception.status, raised.exception.code), (status, code))
            self.assertNotIn("/connect/token", gateway.paths)

    async def test_a_malformed_recovery_code_or_both_factors_is_refused_before_anything_is_sent(self) -> None:
        for options in ({"recovery_code": ""}, {"recovery_code": " code"}, {"recovery_code": "x" * 257}, {"recovery_code": "a", "mfa_code": "1"}):
            gateway = Gateway(login=202)
            async with httpx.AsyncClient(transport=httpx.MockTransport(gateway)) as client:
                with self.assertRaises(ValueError):
                    await sign_in_with_password(GATEWAY, "sy_pub_test", "user@example.com", "pw", http_client=client, **options)
            self.assertEqual(gateway.paths, [], options)

    async def test_a_login_without_its_credentials_is_named_credentials_required(self) -> None:
        class Refusing(Gateway):
            def __call__(self, request):
                return problem(400, "credentials_required") if request.url.path == "/auth/login" else super().__call__(request)
        async with httpx.AsyncClient(transport=httpx.MockTransport(Refusing())) as client:
            with self.assertRaises(YogabaseAuthError) as raised:
                await sign_in_with_password(GATEWAY, "sy_pub_test", "", "", http_client=client)
        self.assertEqual((raised.exception.status, raised.exception.code), (400, "credentials_required"))


if __name__ == "__main__":
    unittest.main()

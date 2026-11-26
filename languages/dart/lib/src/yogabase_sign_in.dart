import 'dart:convert';
import 'dart:math';

import 'package:crypto/crypto.dart';
import 'package:http/http.dart' as http;
import 'package:microsoft_kiota_abstractions/microsoft_kiota_abstractions.dart';

import 'yogabase_gateway_support.dart';

const _timeout = Duration(seconds: 30);

/// A refused sign-in or token request: the gateway's [status] and [code] (an OAuth `error` for the token
/// endpoint) and the [correlationId] to quote when asking about it.
class YogabaseAuthException implements Exception {
  YogabaseAuthException(this.status, this.code, this.message, [this.correlationId]);

  final int status;
  final String code;
  final String message;
  final String? correlationId;

  @override
  String toString() => 'YogabaseAuthException($status $code): $message';
}

/// A signed-in user's tokens, refreshed when about to expire. It is the Kiota authentication provider
/// (`DefaultRequestAdapter(authProvider: session)`): the token goes to the gateway's origin and nowhere else.
///
/// A refresh can end the session. The gateway rotates refresh tokens with no reuse leeway, so a 200 answer has
/// redeemed the one sent whatever its body turned out to be, and `400 invalid_grant` says the token is invalid,
/// expired, revoked or already redeemed (RFC 6749 section 5.2). After either, [getAccessToken] throws
/// `401 authentication_required` until the user signs in again. Any other refusal, and a refresh that is never
/// answered, keeps the tokens.
class YogabaseSession implements AuthenticationProvider {
  YogabaseSession._(this._gateway, this.projectId, this._clientId, this._tokenEndpoint, this._http, this._issuer, this._revocationEndpoint);

  /// The project's id from its client configuration.
  final String projectId;
  final Uri _gateway;
  final String _clientId;
  final Uri _tokenEndpoint;
  final http.Client? _http;
  final String? _issuer;
  final Uri? _revocationEndpoint;
  String _accessToken = '';
  String? _refreshToken;
  String? _userId;
  DateTime _expiresAt = DateTime.fromMillisecondsSinceEpoch(0);
  Future<void>? _refreshing;

  /// The signed-in user's id: the `sub` of the identity token the token endpoint returned, held to this client as the
  /// .NET client's `Subject` is (see [_identityTokenSubject]), for display and correlation, never for authorization.
  /// Null for a sign-in answered without one and once the session has ended. A refresh keeps it, and a refresh whose
  /// identity token names another user ends the session.
  String? get userId => _userId;

  /// Signs out at the gateway, then drops the tokens. The logout carries the access token as a bearer, which revokes
  /// the authorization the tokens belong to, so the refresh token is refused from then on (the user's other devices stay
  /// signed in). An access token within a minute of its expiry is not sent, and the refresh token is revoked at the
  /// discovery document's `revocation_endpoint` (RFC 7009) instead; nothing is refreshed to sign out. A gateway that
  /// advertises none predates revocation, and its refresh token lapses on its own. A refusal of either step throws
  /// [YogabaseAuthException] and keeps the tokens, so the call can be repeated. A session holding no tokens sends nothing.
  Future<void> signOut() async {
    if (_accessToken.isEmpty && _refreshToken == null) return;
    final bearer = _accessToken.isNotEmpty && _expiresAt.difference(DateTime.now()) > const Duration(minutes: 1) ? _accessToken : null;
    final refreshToken = _refreshToken;
    final client = _http ?? http.Client();
    try {
      final logout = await client.post(_gateway.replace(path: '/auth/logout'),
          headers: bearer == null ? const {} : {'authorization': 'Bearer $bearer'}).timeout(_timeout);
      if (logout.statusCode != 204) throw _refusal(logout);
      final revocation = _revocationEndpoint;
      if (bearer == null && refreshToken != null && revocation != null) {
        final revoked = await client.post(revocation,
            body: {'token': refreshToken, 'token_type_hint': 'refresh_token', 'client_id': _clientId}).timeout(_timeout);
        if (revoked.statusCode != 200) {
          final refusal = _refusal(revoked);
          final body = _json(revoked);
          throw YogabaseAuthException(refusal.status, body is Map<String, dynamic> && body['error'] is String ? body['error'] as String : 'token_revocation_failed',
              'The Yogabase authorization server did not revoke the refresh token.', refusal.correlationId);
        }
      }
    } finally {
      if (_http == null) client.close();
    }
    _end();
  }

  @override
  Future<void> authenticateRequest(RequestInformation request, [Map<String, Object>? additionalAuthenticationContext]) async {
    if (_sameOrigin(request.uri, _gateway)) request.headers.put('Authorization', 'Bearer ${await getAccessToken()}');
  }

  /// The access token, refreshed first when it expires within a minute.
  Future<String> getAccessToken() async {
    if (_refreshToken != null && _expiresAt.difference(DateTime.now()) < const Duration(minutes: 1)) {
      // The refresh token rotates, so concurrent callers share one refresh.
      await (_refreshing ??= _exchange({'grant_type': 'refresh_token', 'refresh_token': _refreshToken!})
          .whenComplete(() => _refreshing = null));
    }
    if (_accessToken.isEmpty) throw YogabaseAuthException(401, 'authentication_required', 'This session has ended: sign in again.');
    return _accessToken;
  }

  Future<void> _exchange(Map<String, String> form) async {
    final refresh = form['grant_type'] == 'refresh_token';
    final post = _http?.post ?? http.post;
    final response = await post(_tokenEndpoint, body: {'client_id': _clientId, ...form}).timeout(_timeout);
    if (response.statusCode != 200) {
      final refusal = _refusal(response);
      if (refresh && refusal.status == 400 && refusal.code == 'invalid_grant') _end();
      throw refusal;
    }
    if (_json(response) case {
      'access_token': final String token,
      'token_type': final String type,
      'expires_in': final int seconds,
    } && final Map<String, dynamic> body
        when _isToken(token) && type.toLowerCase() == 'bearer' && seconds >= 1 && seconds <= 86400 &&
            (body['refresh_token'] == null || _isToken(body['refresh_token'])) &&
            (body['id_token'] == null || (body['id_token'] is String && (body['id_token'] as String).isNotEmpty))) {
      // A refresh without an identity token continues the same user, and one naming another user is refused (OpenID
      // Connect Core 1.0 section 12.2); like any refused refresh answer, that ends the session.
      var userId = refresh ? _userId : null;
      if (body['id_token'] case final String idToken) {
        try {
          final named = _identityTokenSubject(idToken, _issuer, _clientId, token);
          if (userId != null && named != userId) throw _idTokenInvalid('names another user than the session it refreshes');
          userId = named;
        } on YogabaseAuthException {
          if (refresh) _end();
          rethrow;
        }
      }
      _accessToken = token;
      _refreshToken = body['refresh_token'] as String?;
      _userId = userId;
      _expiresAt = DateTime.now().add(Duration(seconds: seconds));
    } else {
      if (refresh) _end(); // the 200 redeemed the refresh token that was sent: never keep it to send again
      throw YogabaseAuthException(502, 'token_response_invalid', 'Yogabase returned an invalid token response.');
    }
  }

  void _end() {
    _accessToken = '';
    _refreshToken = null;
    _userId = null;
  }
}

// The gateway's identity token is about a kilobyte; its access token is the large one.
const _maximumIdentityTokenLength = 64 * 1024;
const _maximumSubjectLength = 256;
// The hash behind an at_hash, by the identity token's signing algorithm: the asymmetric JWS algorithms only. "none" is
// unsigned, and an HMAC would be keyed with a client secret that a public client does not have.
final _tokenHashes = <String, Hash>{
  for (final family in ['RS', 'PS', 'ES']) ...{'${family}256': sha256, '${family}384': sha384, '${family}512': sha512},
};
final _base64UrlSegment = RegExp(r'^[A-Za-z0-9_-]+$');

YogabaseAuthException _idTokenInvalid(String reason) =>
    YogabaseAuthException(502, 'id_token_invalid', 'The Yogabase authorization server returned an identity token that $reason.');

// One base64url segment of a compact JWT as the JSON object it encodes, or null.
Map<String, dynamic>? _jwtSegment(String segment) {
  if (!_base64UrlSegment.hasMatch(segment) || segment.length % 4 == 1) return null;
  try {
    final value = jsonDecode(utf8.decode(base64Url.decode(base64Url.normalize(segment))));
    return value is Map<String, dynamic> ? value : null;
  } on FormatException {
    return null;
  }
}

bool _hasLoneSurrogate(String value) {
  final units = value.codeUnits;
  for (var index = 0; index < units.length; index++) {
    final unit = units[index];
    if (unit >= 0xD800 && unit <= 0xDBFF) {
      if (index + 1 >= units.length || units[index + 1] < 0xDC00 || units[index + 1] > 0xDFFF) return true;
      index++;
    } else if (unit >= 0xDC00 && unit <= 0xDFFF) {
      return true;
    }
  }
  return false;
}

/// The user id an identity token names (OpenID Connect Core 1.0 section 2), for display and correlation, never for an
/// authorization decision: the gateway makes those from the access token, which it encrypts for itself. The token came
/// straight from the issuer's token endpoint over this exchange's own connection, which section 3.1.3.7 accepts in place
/// of checking its signature, and this client holds no keys, so the signature is not checked. What ties it to this
/// client and exchange is checked, as the .NET client checks it: a compact JWS under an asymmetric algorithm, the
/// discovered issuer exactly, this client in `aud` and as `azp` when present (required with several audiences), a
/// bounded, trimmed `sub`, and, when it carries one, an `at_hash` of the access token beside it. Its times are not
/// compared with this device's clock.
String _identityTokenSubject(String idToken, String? issuer, String clientId, String accessToken) {
  final parts = idToken.length <= _maximumIdentityTokenLength ? idToken.split('.') : const <String>[];
  if (parts.length != 3 || parts.any((part) => part.isEmpty)) throw _idTokenInvalid('is not a signed JWT of a bounded size');
  final header = _jwtSegment(parts[0]), claims = _jwtSegment(parts[1]);
  if (header == null || claims == null) throw _idTokenInvalid('is not readable');
  final hash = header['alg'] is String ? _tokenHashes[header['alg']] : null;
  if (hash == null) throw _idTokenInvalid('is not signed with an asymmetric algorithm');
  if (issuer == null || claims['iss'] != issuer) throw _idTokenInvalid('names another issuer');
  final audience = claims['aud'];
  final audiences = audience is String
      ? [audience]
      : audience is List && audience.every((item) => item is String)
          ? audience.cast<String>()
          : const <String>[];
  final hasAuthorizedParty = claims.containsKey('azp');
  if (!audiences.contains(clientId) || (audiences.length > 1 && !hasAuthorizedParty) || (hasAuthorizedParty && claims['azp'] != clientId)) {
    throw _idTokenInvalid('was not issued to this client');
  }
  final subject = claims['sub'];
  if (subject is! String || subject.trim().isEmpty || subject.length > _maximumSubjectLength || subject != subject.trim() || _hasLoneSurrogate(subject)) {
    throw _idTokenInvalid('names no usable user id');
  }
  if (claims.containsKey('at_hash')) {
    final digest = hash.convert(ascii.encode(accessToken)).bytes;
    if (claims['at_hash'] != base64Url.encode(digest.sublist(0, digest.length ~/ 2)).replaceAll('=', '')) {
      throw _idTokenInvalid('belongs to another access token');
    }
  }
  return subject;
}

// An access or refresh token as RFC 6749 appendix A writes one: printable ASCII, so a header and a form can carry it.
final _token = RegExp(r'^[\x20-\x7e]+$');
bool _isToken(Object? value) => value is String && _token.hasMatch(value);

/// Signs in with no browser: logs in for the identity cookie, then runs the PKCE code flow with that cookie
/// answering the authorize endpoint, whose redirect is read and never followed. [gateway] is the project
/// gateway's https origin. Not for Flutter web: a browser hides the redirect and sets no `Cookie`.
///
/// Every refusal is a [YogabaseAuthException] with the gateway's code: `invalid_credentials` (401: a wrong
/// password and an unknown, unconfirmed or locked account alike), `credentials_required` (400: no address or
/// password), `mfa_enrollment_required` (403), `authentication_rate_limited` (429), and `mfa_required` (202) for an
/// account with MFA when neither [mfaCode] nor [recoveryCode] is given: call again with the authenticator code, or
/// with one unused recovery code for a user who lost the authenticator (`400 recovery_code_invalid`,
/// `401 mfa_challenge_missing`; an account without MFA signs in without spending it). Also `interactive_login_required` (401, no cookie),
/// an OAuth error such as `invalid_grant`, `oidc_discovery_invalid` (an endpoint on another origin, and no
/// password is sent), and `authorization_response_invalid` or `authorization_redirect_mismatch` for a
/// redirect that is not this call's, after which no token is requested.
Future<YogabaseSession> signInWithPassword(
  Uri gateway,
  String publishableKey,
  String email,
  String password, {
  String? mfaCode,
  String? recoveryCode,
  http.Client? httpClient,
}) async {
  _requireOrigin(gateway);
  if (mfaCode != null && recoveryCode != null) throw ArgumentError('pass mfaCode or recoveryCode, not both');
  if (recoveryCode != null && (recoveryCode.isEmpty || recoveryCode.length > 256 || recoveryCode != recoveryCode.trim())) {
    throw ArgumentError.value(recoveryCode, 'recoveryCode', 'must be 1 to 256 characters with no surrounding white space');
  }
  return _signIn(gateway, publishableKey, httpClient, {}, (call) async {
    var login = await call('POST', gateway.replace(path: '/auth/login'), {'email': email, 'password': password});
    if (login.statusCode == 202) {
      login = recoveryCode != null
          ? await call('POST', gateway.replace(path: '/auth/mfa/recovery/use'), {'code': recoveryCode})
          : await _verifyMfa(call, gateway, mfaCode);
    }
    if (login.statusCode != 204) throw _refusal(login);
  });
}

/// A started sign-in with an external provider (Google, Microsoft or Apple): open [authorizationUrl] in the system
/// browser, then give the redirect it ends in to [completeExternalSignIn]. It holds the verifier, the state and the
/// gateway's cookie, so complete it once, with the redirect of its own start. It holds no HTTP client: the one passed to
/// [startExternalSignIn], if any, is the caller's to close; otherwise each call opens one and closes it before it returns.
class YogabaseExternalSignIn {
  YogabaseExternalSignIn._(this.authorizationUrl, this._gateway, this._publishableKey, this._provider, this._redirectUri,
      this._state, this._verifier, this._cookies, this._httpClient);

  /// The provider's address, always https.
  final Uri authorizationUrl;
  final Uri _gateway, _redirectUri;
  final String _publishableKey, _provider, _state, _verifier;
  final Map<String, String> _cookies;
  final http.Client? _httpClient;
  int? _status; // the callback's answer once the gateway accepted it: 204, or 202 while the authenticator code is owed
}

/// Starts a sign-in with [provider], the id the project gave it. [redirectUri] is one of the project's registered
/// redirect URIs, where the browser ends up. Only the S256 challenge of the verifier is sent. Every refusal is a
/// [YogabaseAuthException] with the gateway's code (`external_redirect_uri_invalid`, `external_provider_unknown`,
/// `external_identity_unavailable`, ...), or `external_start_invalid` for an answer that is not an https address and a state.
Future<YogabaseExternalSignIn> startExternalSignIn(
  Uri gateway,
  String publishableKey,
  String provider,
  String redirectUri, {
  http.Client? httpClient,
}) async {
  _requireOrigin(gateway);
  if (!RegExp(r'^(?!\.{1,2}$)[a-z0-9._-]{1,64}$').hasMatch(provider)) {
    throw ArgumentError.value(provider, 'provider', 'must be 1 to 64 lowercase letters, digits, ".", "_" or "-"');
  }
  final registered = Uri.tryParse(redirectUri) ?? (throw ArgumentError.value(redirectUri, 'redirectUri', 'must be a URI'));
  final verifier = _random(48), cookies = <String, String>{};
  final client = httpClient ?? http.Client();
  try {
    final url = gateway.replace(pathSegments: ['auth', 'external', provider, 'start']);
    final answer = await _send(client, cookies, 'POST', url, {'redirectUri': redirectUri, 'codeChallenge': _s256(verifier)});
    if (answer.statusCode != 200) throw _refusal(answer);
    if (_json(answer) case {'authorizationUrl': final String address, 'state': final String state} when state.isNotEmpty) {
      final authorization = Uri.tryParse(address);
      if (authorization != null && authorization.isScheme('https') && authorization.host.isNotEmpty) {
        return YogabaseExternalSignIn._(authorization, gateway, publishableKey, provider, registered, state, verifier, cookies, httpClient);
      }
    }
    throw YogabaseAuthException(502, 'external_start_invalid', 'Yogabase returned an invalid external sign-in start.');
  } finally {
    if (httpClient == null) client.close();
  }
}

/// Completes [pending] with the [redirect] the application received. Nothing is sent for a redirect with another
/// address, another state, a repeated parameter, an `error` (a refusal whose code is its value) or no code. Then the
/// callback and the same code flow as [signInWithPassword], whose session it returns. Refusals are
/// [YogabaseAuthException]s with the gateway's code (`external_identity_invalid`, `external_identity_email_in_use`, ...).
/// An account with MFA is `202 mfa_required`, the code already spent: call again with the same [pending] and the
/// authenticator code as [mfaCode], and the callback is not sent again.
Future<YogabaseSession> completeExternalSignIn(YogabaseExternalSignIn pending, Uri redirect, {String? mfaCode}) async {
  final code = pending._status == null ? _authorizationCode(pending._redirectUri, redirect, pending._state) : '';
  final gateway = pending._gateway;
  return _signIn(gateway, pending._publishableKey, pending._httpClient, pending._cookies, (call) async {
    if (pending._status == null) {
      final url = gateway.replace(pathSegments: ['auth', 'external', pending._provider, 'callback']);
      final answer = await call('POST', url, {'code': code, 'state': pending._state, 'codeVerifier': pending._verifier});
      if (answer.statusCode != 204 && answer.statusCode != 202) throw _refusal(answer);
      pending._status = answer.statusCode;
    }
    if (pending._status == 202) {
      final answer = await _verifyMfa(call, gateway, mfaCode);
      if (answer.statusCode != 204) throw _refusal(answer);
      pending._status = 204;
    }
  });
}

typedef _Call = Future<http.Response> Function(String method, Uri url, [Object? json]);

// What both sign-ins share. Discovery comes first, so a document naming another origin stops the flow before
// [authenticate] sends a password or spends a code; it leaves the identity cookie in [cookies]; then the PKCE code
// flow runs with that cookie answering the authorize endpoint, whose redirect is read and never followed.
Future<YogabaseSession> _signIn(
  Uri gateway,
  String publishableKey,
  http.Client? httpClient,
  Map<String, String> cookies,
  Future<void> Function(_Call call) authenticate,
) async {
  final client = httpClient ?? http.Client();
  try {
    Future<http.Response> call(String method, Uri url, [Object? json]) => _send(client, cookies, method, url, json);

    Future<Object?> read(Uri url) async {
      final response = await call('GET', url);
      if (response.statusCode != 200) throw _refusal(response);
      return _json(response);
    }

    YogabaseAuthException unusable(String what) => YogabaseAuthException(502, 'oidc_discovery_invalid', 'Yogabase returned $what.');
    Uri parse(String url) => Uri.tryParse(url) ?? (throw unusable('$url, which is not a URL'));
    Uri own(String url) {
      final uri = parse(url);
      return _sameOrigin(uri, gateway) ? uri : throw unusable('$url, which is on another origin');
    }

    final (projectId, clientId, redirect, scope, discoveryUrl) = switch (await read(gateway.replace(pathSegments: ['v1', 'client-config', publishableKey]))) {
      {
        'projectId': final String id,
        'oidcPublicClientId': final String client,
        'oidcRedirectUris': [final String uri, ...],
        'oidcScopes': final List<dynamic> scopes,
        'oidcDiscoveryEndpoint': final String endpoint,
      } => (id, client, uri, scopes.join(' '), endpoint),
      _ => throw unusable('a client configuration without the sign-in members'),
    };
    final registered = parse(redirect);
    // The issuer is what an identity token's iss must equal exactly; a gateway from before 2026-11-25 advertises no
    // revocation endpoint. Either, when present, is held like the two endpoints the code flow calls.
    final (authorizeUrl, tokenUrl, issuer, revocationUrl) = switch (await read(own(discoveryUrl))) {
      {'authorization_endpoint': final String authorize, 'token_endpoint': final String token} && final Map<String, dynamic> document => (
          own(authorize),
          own(token),
          switch (document['issuer']) { null => null, final String issuer when issuer.isNotEmpty => issuer, _ => throw unusable('an issuer that is not a string') },
          switch (document['revocation_endpoint']) { null => null, final String revoke => own(revoke), _ => throw unusable('a revocation endpoint that is not a string') },
        ),
      _ => throw unusable('a discovery document without its endpoints'),
    };

    await authenticate(call);

    final verifier = _random(48), state = _random(32);
    final authorize = await call('GET', authorizeUrl.replace(queryParameters: {
      'response_type': 'code', 'client_id': clientId, 'redirect_uri': redirect, 'scope': scope,
      'code_challenge': _s256(verifier), 'code_challenge_method': 'S256', 'state': state,
    }));
    final location = authorize.headers['location'];
    if (authorize.statusCode != 302 || location == null) throw _refusal(authorize); // no cookie: 401 interactive_login_required
    final code = _authorizationCode(registered, registered.resolveUri(parse(location)), state);

    final session = YogabaseSession._(gateway, projectId, clientId, tokenUrl, httpClient, issuer, revocationUrl);
    await session._exchange({'grant_type': 'authorization_code', 'code': code, 'redirect_uri': redirect, 'code_verifier': verifier});
    return session;
  } finally {
    if (httpClient == null) client.close();
  }
}

void _requireOrigin(Uri gateway) {
  if (gateway.scheme != 'https' || gateway.host.isEmpty || gateway.userInfo.isNotEmpty || gateway.hasQuery ||
      gateway.hasFragment || gateway.path.length > 1) {
    throw ArgumentError.value(gateway, 'gateway', 'must be an origin-only https URL');
  }
}

// One request with a JSON body, redirects never followed. The gateway's cookies are kept in [cookies] and go to the
// gateway's origin only (every URL used is checked).
Future<http.Response> _send(http.Client client, Map<String, String> cookies, String method, Uri url, [Object? json]) async {
  final request = http.Request(method, url)..followRedirects = false;
  if (cookies.isNotEmpty) request.headers['cookie'] = cookies.entries.map((e) => '${e.key}=${e.value}').join('; ');
  if (json != null) {
    request.headers['content-type'] = 'application/json';
    request.body = jsonEncode(json);
  }
  final response = await http.Response.fromStream(await client.send(request).timeout(_timeout));
  for (final line in response.headersSplitValues['set-cookie'] ?? const <String>[]) {
    final cookie = RegExp(r'^\s*([^=;\s]+)=([^;]*)').firstMatch(line); // an empty value is a deletion
    if (cookie != null) cookie[2]!.isEmpty ? cookies.remove(cookie[1]) : cookies[cookie[1]!] = cookie[2]!;
  }
  return response;
}

// 202 from a route that sets the identity cookie: the account has MFA, so the authenticator code completes it.
Future<http.Response> _verifyMfa(_Call call, Uri gateway, String? mfaCode) {
  if (mfaCode == null) throw YogabaseAuthException(202, 'mfa_required', 'Complete the second authentication factor: pass mfaCode.');
  return call('POST', gateway.replace(path: '/auth/mfa/verify'), {'code': mfaCode});
}

String _random(int count) {
  final secure = Random.secure();
  return base64Url.encode(List.generate(count, (_) => secure.nextInt(256))).replaceAll('=', '');
}

String _s256(String verifier) => base64Url.encode(sha256.convert(ascii.encode(verifier)).bytes).replaceAll('=', '');

// The code a redirect carries, once it is held to the registered address (no userinfo or fragment), to the state sent
// and to one value per parameter. The `error` is only believed with the right state.
String _authorizationCode(Uri registered, Uri back, String state) {
  if ((back.scheme, back.host, back.port, back.path) != (registered.scheme, registered.host, registered.port, registered.path) ||
      back.userInfo.isNotEmpty || back.hasFragment) {
    throw YogabaseAuthException(400, 'authorization_redirect_mismatch', 'The authorization response used another redirect URI.');
  }
  final query = back.queryParametersAll;
  if (query.values.any((values) => values.length > 1) || query['state']?.first != state) {
    throw YogabaseAuthException(400, 'authorization_response_invalid', 'The authorization response repeats a parameter or came back with another state.');
  }
  if (query['error'] case [final error]) throw YogabaseAuthException(400, error, 'The authorization server rejected sign-in.');
  if (query['code'] case [final code] when code.isNotEmpty) return code;
  throw YogabaseAuthException(400, 'authorization_response_invalid', 'The authorization response lacks a code.');
}

bool _sameOrigin(Uri a, Uri b) => a.scheme == b.scheme && a.host == b.host && a.port == b.port;

// The body as JSON, or null when it is not JSON or not text in its declared encoding (UTF-8 for JSON).
Object? _json(http.Response response) {
  try {
    return jsonDecode(response.body);
  } on FormatException {
    return null;
  }
}

YogabaseAuthException _refusal(http.Response response) {
  final body = _json(response);
  final problem = body is Map<String, dynamic> ? body : const <String, dynamic>{};
  final oauth = problem['error'], code = problem['code'], detail = problem['detail'] ?? problem['title'];
  final correlation = response.headers['x-correlation-id'] ?? problem['correlationId'];
  return YogabaseAuthException(
    response.statusCode,
    oauth is String ? oauth : code is String ? code : YogabaseStatusErrorCodes.forStatus(response.statusCode),
    detail is String ? detail : 'Yogabase returned HTTP ${response.statusCode}.',
    correlation is String ? correlation : null,
  );
}

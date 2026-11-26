import 'dart:convert';

import 'package:crypto/crypto.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:yogabase_client/yogabase_client.dart';

/// The signed-in user's id from the identity token, signing out at the gateway, and the recovery-code sign-in, against a
/// fake gateway; run with `dart run test/yogabase_sign_in_user_and_sign_out_source_test.dart`. Nothing reaches a network.
Future<void> main() async {
  await _theSessionNamesTheUserAndASignInWithoutAnIdentityTokenNamesNobody();
  await _anIdentityTokenHeldToThisClientAsDotNetHoldsItIsAccepted();
  await _anIdentityTokenThatIsNotThisClientsIsRefusedAndNothingIsKept();
  await _aRefreshKeepsTheUserIdAndOneNamingAnotherUserEndsTheSession();
  await _signingOutSendsTheBearerToTheLogoutAndDropsTheTokens();
  await _anExpiringAccessTokenIsNotSentAndTheRefreshTokenIsRevoked();
  await _aRefusedSignOutKeepsTheTokensSoItCanBeRepeated();
  await _aGatewayWithoutARevocationEndpointIsSignedOutOfWithTheLogoutAlone();
  await _aRevocationEndpointOutsideTheGatewayIsRefusedBeforeThePasswordIsSent();
  await _aRecoveryCodeCompletesTheSignInThePasswordStarted();
  await _aRefusedOrMalformedRecoveryCodeRequestsNoToken();
  print('dart sign-in user and sign-out source checks: PASS');
}

final _gateway = Uri.parse('https://apps.example.test');
const _redirect = 'https://app.example.test/callback';
const _project = '11111111-1111-4111-8111-111111111111';
const _issuer = 'https://apps.example.test/p/$_project';
const _client = 'client-1';
const _userA = '0b6f3c1e-7a42-4d4e-9f1a-2c3b4d5e6f70';
const _userB = '9c8d7e6f-5a4b-4c3d-8e2f-1a0b9c8d7e6f';
const _cookie = 'yogabase.project.identity=cookie-1';

String _b64(List<int> bytes) => base64Url.encode(bytes).replaceAll('=', '');
String _atHash(String accessToken, [Hash hash = sha256]) {
  final digest = hash.convert(ascii.encode(accessToken)).bytes;
  return _b64(digest.sublist(0, digest.length ~/ 2));
}

Map<String, Object?> _claims({String sub = _userA, String accessToken = 'access-1'}) =>
    {'iss': _issuer, 'aud': _client, 'azp': _client, 'sub': sub, 'at_hash': _atHash(accessToken), 'iat': 1, 'exp': 2};

Map<String, Object?> _without(Map<String, Object?> claims, String name) => {...claims}..remove(name);

// The client does not verify the signature (it holds no keys), so these bytes stand in for one.
String _idToken(Map<String, Object?> claims, {String alg = 'RS256', String? rawPayload}) =>
    '${_b64(utf8.encode(jsonEncode({'alg': alg, 'kid': 'k1'})))}.${rawPayload ?? _b64(utf8.encode(jsonEncode(claims)))}.c2lnbmF0dXJl';

Map<String, Object?> _tokens({String access = 'access-1', String refresh = 'refresh-1', Object? idToken, int expiresIn = 3600}) => {
      'access_token': access,
      'token_type': 'Bearer',
      'expires_in': expiresIn,
      'refresh_token': refresh,
      if (idToken != null) 'id_token': idToken,
    };

http.Response _reply(int status, [Object? body, Map<String, String> headers = const {}]) =>
    http.Response(body == null ? '' : jsonEncode(body), status, headers: {'content-type': 'application/json', ...headers});

const _discovery = <String, Object?>{
  'issuer': _issuer,
  'authorization_endpoint': 'https://apps.example.test/connect/authorize',
  'token_endpoint': 'https://apps.example.test/connect/token',
  'revocation_endpoint': 'https://apps.example.test/connect/revoke',
};

class _Gateway {
  _Gateway({List<Object>? tokens, this.discovery = _discovery, this.login = 204, this.recovery, this.logout, this.revoke})
      : tokens = tokens ?? [_tokens(idToken: _idToken(_claims()))];

  final List<Object> tokens; // each token request's answer in turn, the last one repeating: a body, or an http.Response
  final Map<String, Object?> discovery;
  final int login;
  http.Response? recovery, logout, revoke;
  final requests = <http.Request>[];
  List<String> get paths => [for (final request in requests) request.url.path];

  Future<http.Response> handle(http.Request request) async {
    requests.add(request);
    switch (request.url.path) {
      case '/v1/client-config/sy_pub_key':
        return _reply(200, {'projectId': _project, 'oidcPublicClientId': _client, 'oidcRedirectUris': [_redirect], 'oidcScopes': ['openid'], 'oidcDiscoveryEndpoint': '$_gateway/.well-known/openid-configuration'});
      case '/.well-known/openid-configuration':
        return _reply(200, discovery);
      case '/auth/login':
        return login == 202
            ? _reply(202, {'status': 202, 'code': 'mfa_required'}, {'set-cookie': 'yogabase.project.identity.2fa=tfa-1; path=/'})
            : _reply(204, null, {'set-cookie': '$_cookie; path=/'});
      case '/auth/mfa/recovery/use':
        return recovery ?? _reply(204, null, {'set-cookie': '$_cookie; path=/'});
      case '/connect/authorize':
        if (!(request.headers['cookie'] ?? '').contains(_cookie)) return _reply(401, {'code': 'interactive_login_required'});
        return _reply(302, null, {'location': '$_redirect?code=code-1&state=${request.url.queryParameters['state']}'});
      case '/connect/token':
        final answer = tokens.length > 1 ? tokens.removeAt(0) : tokens.first;
        return answer is http.Response ? answer : _reply(200, answer);
      case '/auth/logout':
        return logout ?? _reply(204);
      case '/connect/revoke':
        return revoke ?? _reply(200);
    }
    throw StateError('unexpected request to ${request.url.path}');
  }
}

Future<(YogabaseSession, _Gateway)> _signIn(_Gateway gateway, {String? recoveryCode}) async =>
    (await signInWithPassword(_gateway, 'sy_pub_key', 'user@example.com', 'pw', recoveryCode: recoveryCode, httpClient: MockClient(gateway.handle)), gateway);

Future<YogabaseAuthException> _refused(Future<Object?> Function() call) async {
  try {
    await call();
  } on YogabaseAuthException catch (exception) {
    return exception;
  }
  throw StateError('expected a refusal');
}

Future<void> _theSessionNamesTheUserAndASignInWithoutAnIdentityTokenNamesNobody() async {
  final (session, _) = await _signIn(_Gateway());
  _expect(session.userId == _userA, 'the session names the identity token user');
  final (bare, _) = await _signIn(_Gateway(tokens: [_tokens()]));
  _expect(bare.userId == null && await bare.getAccessToken() == 'access-1', 'a sign-in without an identity token names nobody');
}

Future<void> _anIdentityTokenHeldToThisClientAsDotNetHoldsItIsAccepted() async {
  final accepted = {
    'an audience list with this client as authorized party': _idToken({..._claims(), 'aud': [_client, 'yogabase:project:$_project']}),
    'one audience and no authorized party': _idToken(_without(_claims(), 'azp')),
    'no access-token hash': _idToken(_without(_claims(), 'at_hash')),
    'RS512 with its own hash': _idToken({..._claims(), 'at_hash': _atHash('access-1', sha512)}, alg: 'RS512'),
  };
  for (final MapEntry(key: name, value: idToken) in accepted.entries) {
    final (session, _) = await _signIn(_Gateway(tokens: [_tokens(idToken: idToken)]));
    _expect(session.userId == _userA, name);
  }
}

Future<void> _anIdentityTokenThatIsNotThisClientsIsRefusedAndNothingIsKept() async {
  String header(String alg) => _b64(utf8.encode(jsonEncode({'alg': alg})));
  final body = _b64(utf8.encode(jsonEncode(_claims())));
  final refused = {
    'another issuer': _idToken({..._claims(), 'iss': 'https://apps.example.test/p/33333333-3333-4333-8333-333333333333'}),
    'an issuer with a trailing slash': _idToken({..._claims(), 'iss': '$_issuer/'}),
    'no issuer': _idToken(_without(_claims(), 'iss')),
    'another audience': _idToken({..._without(_claims(), 'azp'), 'aud': 'another-client'}),
    'no audience': _idToken(_without(_claims(), 'aud')),
    'an audience that is a number': _idToken({..._claims(), 'aud': 7}),
    'two audiences without an authorized party': _idToken({..._without(_claims(), 'azp'), 'aud': [_client, 'another-client']}),
    'another authorized party': _idToken({..._claims(), 'azp': 'another-client'}),
    "another access token's hash": _idToken({..._claims(), 'at_hash': _atHash('access-2')}),
    'no subject': _idToken(_without(_claims(), 'sub')),
    'a blank subject': _idToken({..._claims(), 'sub': '  '}),
    'a subject with white space around it': _idToken({..._claims(), 'sub': ' $_userA'}),
    'a subject over 256 characters': _idToken({..._claims(), 'sub': 's' * 257}),
    'a subject holding a lone surrogate': _idToken(const {}, rawPayload: _b64(utf8.encode(jsonEncode(_claims()).replaceAll(_userA, r'\ud800')))),
    'an unsigned token': '${header('none')}.$body.',
    'an HMAC token': '${header('HS256')}.$body.c2ln',
    'an encrypted token': '${header('RSA-OAEP')}.a.b.c.d',
    'a payload that is not JSON': '${header('RS256')}.${_b64(utf8.encode('not json'))}.c2ln',
    'a payload that is not UTF-8': '${header('RS256')}.${_b64([0x7B, 0xFF, 0x7D])}.c2ln',
    'a payload that is an array': '${header('RS256')}.${_b64(utf8.encode('[]'))}.c2ln',
    'a segment that is not base64url': '${header('RS256')}.e30+.c2ln',
    'a token over 64 KiB': _idToken({..._claims(), 'pad': 'p' * 70000}),
  };
  for (final MapEntry(key: name, value: idToken) in refused.entries) {
    final gateway = _Gateway(tokens: [_tokens(idToken: idToken)]);
    final refusal = await _refused(() => _signIn(gateway));
    _expect(refusal.status == 502 && refusal.code == 'id_token_invalid', '$name: ${refusal.code}');
  }
  final noIssuer = await _refused(() => _signIn(_Gateway(discovery: {..._discovery}..remove('issuer'))));
  _expect(noIssuer.code == 'id_token_invalid', 'a discovery document with no issuer accepts no identity token');
  for (final idToken in <Object>[42, '']) {
    final refusal = await _refused(() => _signIn(_Gateway(tokens: [_tokens(idToken: idToken)])));
    _expect(refusal.code == 'token_response_invalid', 'id_token $idToken');
  }
}

Future<void> _aRefreshKeepsTheUserIdAndOneNamingAnotherUserEndsTheSession() async {
  final first = _tokens(idToken: _idToken(_claims()), expiresIn: 30);
  final (kept, _) = await _signIn(_Gateway(tokens: [first, _tokens(access: 'access-2', refresh: 'refresh-2', idToken: _idToken(_claims(accessToken: 'access-2')))]));
  _expect(await kept.getAccessToken() == 'access-2' && kept.userId == _userA, 'a refresh naming the same user keeps it');
  final (bare, _) = await _signIn(_Gateway(tokens: [first, _tokens(access: 'access-2', refresh: 'refresh-2')]));
  _expect(await bare.getAccessToken() == 'access-2' && bare.userId == _userA, 'a refresh without an identity token keeps the user');
  final gateway = _Gateway(tokens: [first, _tokens(access: 'access-2', refresh: 'refresh-2', idToken: _idToken(_claims(sub: _userB, accessToken: 'access-2')))]);
  final (other, _) = await _signIn(gateway);
  final refusal = await _refused(other.getAccessToken);
  final ended = await _refused(other.getAccessToken);
  _expect(refusal.code == 'id_token_invalid' && ended.code == 'authentication_required' && other.userId == null, 'a refresh naming another user ends the session');
  _expect(gateway.paths.where((path) => path == '/connect/token').length == 2, 'the spent refresh token is not sent again');
}

Future<void> _signingOutSendsTheBearerToTheLogoutAndDropsTheTokens() async {
  final (session, gateway) = await _signIn(_Gateway());
  await session.signOut();
  _expect(gateway.paths.last == '/auth/logout' && gateway.requests.last.headers['authorization'] == 'Bearer access-1', 'the logout carries the bearer');
  _expect(session.userId == null && (await _refused(session.getAccessToken)).code == 'authentication_required', 'the tokens are dropped');
  await session.signOut();
  _expect(gateway.paths.where((path) => path == '/auth/logout').length == 1, 'a session holding nothing sends nothing');
}

Future<void> _anExpiringAccessTokenIsNotSentAndTheRefreshTokenIsRevoked() async {
  final (session, gateway) = await _signIn(_Gateway(tokens: [_tokens(expiresIn: 30), _reply(500, {'error': 'must_not_refresh'})]));
  await session.signOut();
  final [logout, revoke] = gateway.requests.sublist(gateway.requests.length - 2);
  _expect(logout.url.path == '/auth/logout' && logout.headers['authorization'] == null, 'no bearer about to expire is sent');
  final form = Uri.splitQueryString(revoke.body);
  _expect(revoke.url.path == '/connect/revoke' && form['token'] == 'refresh-1' && form['token_type_hint'] == 'refresh_token' && form['client_id'] == _client && form.length == 3,
      'the refresh token is revoked');
  _expect(gateway.paths.where((path) => path == '/connect/token').length == 1, 'nothing is refreshed to sign out');
}

Future<void> _aRefusedSignOutKeepsTheTokensSoItCanBeRepeated() async {
  final (refusedLogout, _) = await _signIn(_Gateway(logout: _reply(503, {'code': 'unavailable'})));
  final logout = await _refused(refusedLogout.signOut);
  _expect(logout.status == 503 && logout.code == 'unavailable' && await refusedLogout.getAccessToken() == 'access-1', 'a refused logout keeps the tokens');
  for (final (answer, status, code) in [(_reply(400, {'error': 'invalid_client'}), 400, 'invalid_client'), (_reply(503), 503, 'token_revocation_failed')]) {
    final gateway = _Gateway(tokens: [_tokens(expiresIn: 30)], revoke: answer);
    final (session, _) = await _signIn(gateway);
    final refusal = await _refused(session.signOut);
    _expect(refusal.status == status && refusal.code == code, 'a refused revocation is named: ${refusal.code}');
    gateway.revoke = null;
    await session.signOut();
    _expect(gateway.paths.where((path) => path == '/connect/revoke').length == 2, 'the sign-out can be repeated');
  }
}

Future<void> _aGatewayWithoutARevocationEndpointIsSignedOutOfWithTheLogoutAlone() async {
  final (session, gateway) = await _signIn(_Gateway(tokens: [_tokens(idToken: _idToken(_claims()), expiresIn: 30)], discovery: {..._discovery}..remove('revocation_endpoint')));
  await session.signOut();
  _expect(gateway.paths.last == '/auth/logout' && !gateway.paths.contains('/connect/revoke'), 'no revocation endpoint, no revocation');
}

Future<void> _aRevocationEndpointOutsideTheGatewayIsRefusedBeforeThePasswordIsSent() async {
  final gateway = _Gateway(discovery: {..._discovery, 'revocation_endpoint': 'https://elsewhere.example.test/connect/revoke'});
  final refusal = await _refused(() => _signIn(gateway));
  _expect(refusal.code == 'oidc_discovery_invalid' && !gateway.paths.contains('/auth/login'), 'a revocation endpoint elsewhere is refused');
}

Future<void> _aRecoveryCodeCompletesTheSignInThePasswordStarted() async {
  final (session, gateway) = await _signIn(_Gateway(login: 202), recoveryCode: 'recovery-1');
  _expect(gateway.paths.skip(2).join(',') == '/auth/login,/auth/mfa/recovery/use,/connect/authorize,/connect/token', gateway.paths.join(','));
  final used = gateway.requests[3];
  _expect(used.body == '{"code":"recovery-1"}' && (used.headers['cookie'] ?? '').contains('tfa-1'), 'the code goes with the challenge cookie');
  _expect(session.userId == _userA, 'the recovery-code sign-in names the user');
  final (_, plain) = await _signIn(_Gateway(), recoveryCode: 'recovery-1');
  _expect(!plain.paths.contains('/auth/mfa/recovery/use'), 'an account without MFA does not spend the code');
}

Future<void> _aRefusedOrMalformedRecoveryCodeRequestsNoToken() async {
  for (final (status, code) in [(400, 'recovery_code_invalid'), (401, 'mfa_challenge_missing'), (429, 'authentication_rate_limited')]) {
    final gateway = _Gateway(login: 202, recovery: _reply(status, {'code': code}));
    final refusal = await _refused(() => _signIn(gateway, recoveryCode: 'recovery-1'));
    _expect(refusal.status == status && refusal.code == code && !gateway.paths.contains('/connect/token'), code);
  }
  for (final code in ['', ' code', 'x' * 257]) {
    final gateway = _Gateway(login: 202);
    var threw = false;
    try {
      await _signIn(gateway, recoveryCode: code);
    } on ArgumentError {
      threw = true;
    }
    _expect(threw && gateway.requests.isEmpty, 'malformed recovery code "$code"');
  }
  var both = false;
  try {
    await signInWithPassword(_gateway, 'sy_pub_key', 'u', 'p', mfaCode: '1', recoveryCode: 'r', httpClient: MockClient(_Gateway().handle));
  } on ArgumentError {
    both = true;
  }
  _expect(both, 'mfaCode and recoveryCode together are refused');
}

void _expect(bool condition, String message) {
  if (!condition) throw StateError('FAILED: $message');
}

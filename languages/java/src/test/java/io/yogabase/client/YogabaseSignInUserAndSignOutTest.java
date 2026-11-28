package io.yogabase.client;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import java.io.IOException;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.URI;
import java.net.URLDecoder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Base64;
import java.util.Collections;
import java.util.Deque;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.function.Consumer;

/**
 * Executable checks for what the gateway changed on 2026-11-25, against a fake gateway on a loopback port: the session's
 * user id from the identity token, signing out with the bearer or at the revocation endpoint, and the recovery-code
 * sign-in. Run it from {@code languages/java} like the other check programs.
 */
public final class YogabaseSignInUserAndSignOutTest {
    private static final String KEY = "sy_pub_0123456789abcdef";
    private static final String PROJECT = "11111111-1111-4111-8111-111111111111";
    private static final String CLIENT = "yogabase-native-preview";
    private static final String REDIRECT = "io.yogabase.app:/oauth/callback";
    private static final String USER_A = "0b6f3c1e-7a42-4d4e-9f1a-2c3b4d5e6f70";
    private static final String USER_B = "9c8d7e6f-5a4b-4c3d-8e2f-1a0b9c8d7e6f";
    private static int checks;

    private YogabaseSignInUserAndSignOutTest() {
    }

    public static void main(String[] args) throws Exception {
        theSessionNamesTheUserAndASignInWithoutAnIdentityTokenNamesNobody();
        anIdentityTokenHeldToThisClientAsDotNetHoldsItIsAccepted();
        anIdentityTokenThatIsNotThisClientsIsRefusedAndNothingIsKept();
        aRefreshKeepsTheUserIdAndOneNamingAnotherUserEndsTheSession();
        signingOutSendsTheBearerToTheLogoutAndDropsTheTokens();
        anExpiringAccessTokenIsNotSentAndTheRefreshTokenIsRevoked();
        aRefusedSignOutKeepsTheTokensSoItCanBeRepeated();
        aGatewayWithoutARevocationEndpointIsSignedOutOfWithTheLogoutAlone();
        aRevocationEndpointOnAnotherOriginIsRefusedBeforeThePasswordIsSent();
        aRecoveryCodeCompletesTheSignInThePasswordStarted();
        aRefusedOrMalformedRecoveryCodeRequestsNoToken();
        System.out.println("java sign-in user and sign-out tests: PASS (" + checks + " checks)");
    }

    // ----------------------------------------------------------------------------------------------- user id

    private static void theSessionNamesTheUserAndASignInWithoutAnIdentityTokenNamesNobody() throws Exception {
        try (Gateway gateway = Gateway.start()) {
            check(signIn(gateway).userId().equals(USER_A), "the session names the identity token's user");
        }
        try (Gateway gateway = Gateway.start()) {
            gateway.tokens.add(tokens("access-1", "refresh-1", null, 3600));
            final YogabaseSession session = signIn(gateway);
            check(session.userId() == null && session.accessToken().equals("access-1"), "a sign-in without an identity token names nobody");
        }
    }

    private static void anIdentityTokenHeldToThisClientAsDotNetHoldsItIsAccepted() throws Exception {
        final Map<String, Consumer<JsonObject>> accepted = new LinkedHashMap<>();
        accepted.put("an audience list with this client as authorized party", claims -> claims.add("aud", array(CLIENT, "yogabase:project:" + PROJECT)));
        accepted.put("one audience and no authorized party", claims -> claims.remove("azp"));
        accepted.put("no access-token hash", claims -> claims.remove("at_hash"));
        accepted.put("times long past on this machine's clock", claims -> claims.addProperty("exp", 3));
        for (final Map.Entry<String, Consumer<JsonObject>> variant : accepted.entrySet()) {
            try (Gateway gateway = Gateway.start()) {
                final JsonObject claims = claims(gateway, USER_A, "access-1");
                variant.getValue().accept(claims);
                gateway.tokens.add(tokens("access-1", "refresh-1", idToken("RS256", claims), 3600));
                check(USER_A.equals(signIn(gateway).userId()), variant.getKey());
            }
        }
        try (Gateway gateway = Gateway.start()) {
            final JsonObject claims = claims(gateway, USER_A, "access-1");
            claims.addProperty("at_hash", atHash("access-1", "SHA-512"));
            gateway.tokens.add(tokens("access-1", "refresh-1", idToken("RS512", claims), 3600));
            check(USER_A.equals(signIn(gateway).userId()), "RS512 with its own hash");
        }
    }

    private static void anIdentityTokenThatIsNotThisClientsIsRefusedAndNothingIsKept() throws Exception {
        final Map<String, Consumer<JsonObject>> refused = new LinkedHashMap<>();
        refused.put("another issuer", claims -> claims.addProperty("iss", "http://127.0.0.1:1/p/" + PROJECT));
        refused.put("an issuer with a trailing slash", claims -> claims.addProperty("iss", claims.get("iss").getAsString() + "/"));
        refused.put("no issuer", claims -> claims.remove("iss"));
        refused.put("another audience", claims -> {
            claims.addProperty("aud", "another-client");
            claims.remove("azp");
        });
        refused.put("no audience", claims -> claims.remove("aud"));
        refused.put("an audience that is a number", claims -> claims.addProperty("aud", 7));
        refused.put("two audiences without an authorized party", claims -> {
            claims.add("aud", array(CLIENT, "another-client"));
            claims.remove("azp");
        });
        refused.put("another authorized party", claims -> claims.addProperty("azp", "another-client"));
        refused.put("another access token's hash", claims -> claims.addProperty("at_hash", atHash("access-2", "SHA-256")));
        refused.put("no subject", claims -> claims.remove("sub"));
        refused.put("a blank subject", claims -> claims.addProperty("sub", "  "));
        refused.put("a subject with white space around it", claims -> claims.addProperty("sub", " " + USER_A));
        refused.put("a subject over 256 characters", claims -> claims.addProperty("sub", "s".repeat(257)));
        refused.put("a token over 64 KiB", claims -> claims.addProperty("pad", "p".repeat(70_000)));
        for (final Map.Entry<String, Consumer<JsonObject>> variant : refused.entrySet()) {
            try (Gateway gateway = Gateway.start()) {
                final JsonObject claims = claims(gateway, USER_A, "access-1");
                variant.getValue().accept(claims);
                gateway.tokens.add(tokens("access-1", "refresh-1", idToken("RS256", claims), 3600));
                expectRefused(() -> signIn(gateway), 502, "id_token_invalid", variant.getKey());
            }
        }
        final String body = b64(claimsText(USER_A));
        final Map<String, String> malformed = new LinkedHashMap<>();
        malformed.put("an unsigned token", header("none") + "." + body + ".");
        malformed.put("an HMAC token", header("HS256") + "." + body + ".c2ln");
        malformed.put("an encrypted token", header("RSA-OAEP") + ".a.b.c.d");
        malformed.put("a payload that is not JSON", header("RS256") + "." + b64("not json") + ".c2ln");
        malformed.put("a payload that is not UTF-8", header("RS256") + "." + Base64.getUrlEncoder().withoutPadding().encodeToString(new byte[] {0x7b, (byte) 0xff, 0x7d}) + ".c2ln");
        malformed.put("a payload that is an array", header("RS256") + "." + b64("[]") + ".c2ln");
        malformed.put("a segment that is not base64url", header("RS256") + ".e30+.c2ln");
        for (final Map.Entry<String, String> variant : malformed.entrySet()) {
            try (Gateway gateway = Gateway.start()) {
                gateway.tokens.add(tokens("access-1", "refresh-1", variant.getValue(), 3600));
                expectRefused(() -> signIn(gateway), 502, "id_token_invalid", variant.getKey());
            }
        }
        try (Gateway gateway = Gateway.start()) {
            // JSON's \\u escape carries a lone surrogate, which no UTF-8 text can; the gateway never writes one.
            final String payload = claims(gateway, USER_A, "access-1").toString().replace(USER_A, "\\ud800");
            gateway.tokens.add(tokens("access-1", "refresh-1", header("RS256") + "." + b64(payload) + ".c2ln", 3600));
            expectRefused(() -> signIn(gateway), 502, "id_token_invalid", "a subject holding a lone surrogate");
        }
        try (Gateway gateway = Gateway.start()) {
            gateway.issuer = false;
            expectRefused(() -> signIn(gateway), 502, "id_token_invalid", "a discovery document with no issuer");
        }
        for (final String idToken : new String[] {"42", "\"\""}) {
            try (Gateway gateway = Gateway.start()) {
                gateway.tokens.add("{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600,\"id_token\":" + idToken + "}");
                expectRefused(() -> signIn(gateway), 502, "token_response_invalid", "id_token " + idToken);
            }
        }
    }

    private static void aRefreshKeepsTheUserIdAndOneNamingAnotherUserEndsTheSession() throws Exception {
        try (Gateway gateway = Gateway.start()) {
            gateway.tokens.add(tokens("access-1", "refresh-1", idToken("RS256", claims(gateway, USER_A, "access-1")), 30));
            gateway.tokens.add(tokens("access-2", "refresh-2", idToken("RS256", claims(gateway, USER_A, "access-2")), 3600));
            final YogabaseSession session = signIn(gateway);
            check(session.accessToken().equals("access-2") && USER_A.equals(session.userId()), "a refresh naming the same user keeps it");
        }
        try (Gateway gateway = Gateway.start()) {
            gateway.tokens.add(tokens("access-1", "refresh-1", idToken("RS256", claims(gateway, USER_A, "access-1")), 30));
            gateway.tokens.add(tokens("access-2", "refresh-2", null, 3600));
            final YogabaseSession session = signIn(gateway);
            check(session.accessToken().equals("access-2") && USER_A.equals(session.userId()), "a refresh without an identity token keeps the user");
        }
        try (Gateway gateway = Gateway.start()) {
            gateway.tokens.add(tokens("access-1", "refresh-1", idToken("RS256", claims(gateway, USER_A, "access-1")), 30));
            gateway.tokens.add(tokens("access-2", "refresh-2", idToken("RS256", claims(gateway, USER_B, "access-2")), 3600));
            final YogabaseSession session = signIn(gateway);
            expectRefused(session::accessToken, 502, "id_token_invalid", "a refresh naming another user");
            expectRefused(session::accessToken, 401, "authentication_required", "the session it refused has ended");
            check(session.userId() == null && !session.canRefresh(), "the ended session names nobody and holds no refresh token");
            check(gateway.count("POST /connect/token") == 2, "the spent refresh token is not sent again");
        }
    }

    // ----------------------------------------------------------------------------------------------- sign-out

    private static void signingOutSendsTheBearerToTheLogoutAndDropsTheTokens() throws Exception {
        try (Gateway gateway = Gateway.start()) {
            final YogabaseSession session = signIn(gateway);
            session.signOut();
            check(gateway.lastPath().equals("POST /auth/logout"), "the sign-out posts the logout");
            check("Bearer access-1".equals(gateway.authorization("POST /auth/logout")), "the logout carries the session's bearer");
            check(!gateway.paths().contains("POST /connect/revoke"), "a usable bearer needs no revocation");
            expectRefused(session::accessToken, 401, "authentication_required", "the tokens are dropped");
            check(session.userId() == null, "the user id is dropped");
            session.signOut();
            check(gateway.count("POST /auth/logout") == 1, "a session holding nothing sends nothing");
        }
    }

    private static void anExpiringAccessTokenIsNotSentAndTheRefreshTokenIsRevoked() throws Exception {
        try (Gateway gateway = Gateway.start()) {
            gateway.tokens.add(tokens("access-1", "refresh-1", null, 30));
            gateway.tokens.add("{\"error\":\"must_not_refresh\"}");
            final YogabaseSession session = signIn(gateway);
            session.signOut();
            final List<String> paths = gateway.paths();
            check(paths.subList(paths.size() - 2, paths.size()).equals(List.of("POST /auth/logout", "POST /connect/revoke")), "logout, then revocation: " + paths);
            check(gateway.authorization("POST /auth/logout") == null, "an access token about to expire is not sent");
            final Map<String, String> form = parseQuery(gateway.body("POST /connect/revoke"));
            check(form.equals(Map.of("token", "refresh-1", "token_type_hint", "refresh_token", "client_id", CLIENT)), "the revocation names the refresh token: " + form);
            check(gateway.count("POST /connect/token") == 1, "nothing is refreshed to sign out");
            expectRefused(session::accessToken, 401, "authentication_required", "the tokens are dropped after the revocation");
        }
    }

    private static void aRefusedSignOutKeepsTheTokensSoItCanBeRepeated() throws Exception {
        try (Gateway gateway = Gateway.start()) {
            gateway.logoutStatus = 503;
            final YogabaseSession session = signIn(gateway);
            expectRefusedRun(session::signOut, 503, "unavailable", "a refused logout");
            check(session.accessToken().equals("access-1"), "a refused logout keeps the tokens");
        }
        final Object[][] refusals = {{400, "{\"error\":\"invalid_client\"}", "invalid_client"}, {503, "", "token_revocation_failed"}};
        for (final Object[] refusal : refusals) {
            try (Gateway gateway = Gateway.start()) {
                gateway.tokens.add(tokens("access-1", "refresh-1", null, 30));
                gateway.revokeStatus = (Integer) refusal[0];
                gateway.revokeBody = (String) refusal[1];
                final YogabaseSession session = signIn(gateway);
                expectRefusedRun(session::signOut, (Integer) refusal[0], (String) refusal[2], "a refused revocation");
                check(session.canRefresh(), "a refused revocation keeps the refresh token");
                gateway.revokeStatus = 200;
                session.signOut();
                check(gateway.count("POST /connect/revoke") == 2 && !session.canRefresh(), "the sign-out can be repeated");
            }
        }
    }

    private static void aGatewayWithoutARevocationEndpointIsSignedOutOfWithTheLogoutAlone() throws Exception {
        try (Gateway gateway = Gateway.start()) {
            gateway.revocation = "";
            gateway.tokens.add(tokens("access-1", "refresh-1", null, 30));
            final YogabaseSession session = signIn(gateway);
            session.signOut();
            check(gateway.lastPath().equals("POST /auth/logout") && !gateway.paths().contains("POST /connect/revoke"), "no revocation endpoint, no revocation");
            check(!session.canRefresh(), "the session no longer holds the refresh token");
        }
    }

    private static void aRevocationEndpointOnAnotherOriginIsRefusedBeforeThePasswordIsSent() throws Exception {
        try (Gateway gateway = Gateway.start()) {
            gateway.revocation = "http://127.0.0.1:1/connect/revoke";
            expectRefused(() -> signIn(gateway), 502, "oidc_discovery_invalid", "a revocation endpoint on another origin");
            check(!gateway.paths().contains("POST /auth/login"), "no password is sent after such a discovery document");
        }
    }

    // ----------------------------------------------------------------------------------------------- recovery code

    private static void aRecoveryCodeCompletesTheSignInThePasswordStarted() throws Exception {
        try (Gateway gateway = Gateway.start()) {
            gateway.mfa = true;
            final YogabaseSession session = YogabaseSignIn.signInWithPassword(
                gateway.origin, KEY, "user@example.test", "pw", loopback().recoveryCode("recovery-1"));
            check(gateway.paths().subList(2, 6).equals(List.of("POST /auth/login", "POST /auth/mfa/recovery/use", "GET /connect/authorize", "POST /connect/token")),
                "login, recovery code, authorize, token: " + gateway.paths());
            check(gateway.body("POST /auth/mfa/recovery/use").equals("{\"code\":\"recovery-1\"}"), "the recovery code is the body");
            check(gateway.cookie("POST /auth/mfa/recovery/use").contains("yb_two_factor=pending"), "the code goes with the challenge cookie");
            check(USER_A.equals(session.userId()), "the recovery-code sign-in names the user");
        }
        try (Gateway gateway = Gateway.start()) {
            YogabaseSignIn.signInWithPassword(gateway.origin, KEY, "user@example.test", "pw", loopback().recoveryCode("recovery-1"));
            check(!gateway.paths().contains("POST /auth/mfa/recovery/use"), "an account without MFA does not spend the code");
        }
    }

    private static void aRefusedOrMalformedRecoveryCodeRequestsNoToken() throws Exception {
        final Object[][] refusals = {{400, "recovery_code_invalid"}, {401, "mfa_challenge_missing"}, {429, "authentication_rate_limited"}};
        for (final Object[] refusal : refusals) {
            try (Gateway gateway = Gateway.start()) {
                gateway.mfa = true;
                gateway.recoveryStatus = (Integer) refusal[0];
                gateway.recoveryCode = (String) refusal[1];
                expectRefused(() -> YogabaseSignIn.signInWithPassword(gateway.origin, KEY, "user@example.test", "pw", loopback().recoveryCode("recovery-1")),
                    (Integer) refusal[0], (String) refusal[1], "a refused recovery code");
                check(!gateway.paths().contains("POST /connect/token"), "no token is requested after " + refusal[1]);
            }
        }
        for (final String code : new String[] {"", " code", "x".repeat(257)}) {
            try {
                loopback().recoveryCode(code);
                throw new AssertionError("a malformed recovery code was accepted: '" + code + "'");
            } catch (IllegalArgumentException expected) {
                checks++;
            }
        }
        try (Gateway gateway = Gateway.start()) {
            try {
                YogabaseSignIn.signInWithPassword(gateway.origin, KEY, "u", "p", loopback().mfaCode("1").recoveryCode("r"));
                throw new AssertionError("mfaCode and recoveryCode together were accepted");
            } catch (IllegalArgumentException expected) {
                check(gateway.paths().isEmpty(), "nothing is sent for both factors at once");
            }
        }
    }

    // ----------------------------------------------------------------------------------------------- helpers

    private static YogabaseSession signIn(Gateway gateway) {
        return YogabaseSignIn.signInWithPassword(gateway.origin, KEY, "user@example.test", "pw", loopback());
    }

    private static YogabaseSignIn.Options loopback() {
        return new YogabaseSignIn.Options().allowInsecureLoopback(true);
    }

    private static JsonObject claims(Gateway gateway, String subject, String accessToken) {
        final JsonObject claims = new JsonObject();
        claims.addProperty("iss", gateway.origin + "/p/" + PROJECT);
        claims.addProperty("aud", CLIENT);
        claims.addProperty("azp", CLIENT);
        claims.addProperty("sub", subject);
        claims.addProperty("at_hash", atHash(accessToken, "SHA-256"));
        claims.addProperty("iat", 1);
        claims.addProperty("exp", 2);
        return claims;
    }

    private static String claimsText(String subject) {
        return "{\"iss\":\"x\",\"aud\":\"" + CLIENT + "\",\"sub\":\"" + subject + "\"}";
    }

    private static JsonArray array(String... values) {
        final JsonArray array = new JsonArray();
        for (final String value : values) {
            array.add(value);
        }
        return array;
    }

    private static String header(String alg) {
        return b64("{\"alg\":\"" + alg + "\"}");
    }

    private static String b64(String text) {
        return Base64.getUrlEncoder().withoutPadding().encodeToString(text.getBytes(StandardCharsets.UTF_8));
    }

    // The client does not verify the signature (it holds no keys), so these bytes stand in for one.
    private static String idToken(String alg, JsonObject claims) {
        return b64("{\"alg\":\"" + alg + "\",\"kid\":\"k1\"}") + "." + b64(claims.toString()) + ".c2lnbmF0dXJl";
    }

    private static String atHash(String accessToken, String algorithm) {
        try {
            final byte[] digest = MessageDigest.getInstance(algorithm).digest(accessToken.getBytes(StandardCharsets.US_ASCII));
            return Base64.getUrlEncoder().withoutPadding().encodeToString(Arrays.copyOf(digest, digest.length / 2));
        } catch (java.security.NoSuchAlgorithmException exception) {
            throw new IllegalStateException(exception);
        }
    }

    private static String tokens(String access, String refresh, String idToken, int expiresIn) {
        final JsonObject body = new JsonObject();
        body.addProperty("access_token", access);
        body.addProperty("token_type", "Bearer");
        body.addProperty("expires_in", expiresIn);
        body.addProperty("refresh_token", refresh);
        if (idToken != null) {
            body.addProperty("id_token", idToken);
        }
        return body.toString();
    }

    private static Map<String, String> parseQuery(String query) {
        final Map<String, String> values = new HashMap<>();
        for (final String pair : query.split("&")) {
            final int equals = pair.indexOf('=');
            values.put(URLDecoder.decode(pair.substring(0, equals), StandardCharsets.UTF_8), URLDecoder.decode(pair.substring(equals + 1), StandardCharsets.UTF_8));
        }
        return values;
    }

    @FunctionalInterface
    private interface Call {
        Object run() throws Exception;
    }

    private static void expectRefused(Call call, int status, String code, String name) throws Exception {
        try {
            call.run();
        } catch (YogabaseAuthException refusal) {
            check(refusal.status() == status && code.equals(refusal.code()), name + ": " + refusal.status() + " " + refusal.code());
            return;
        }
        throw new AssertionError(name + ": no refusal");
    }

    private interface VoidCall {
        void run() throws Exception;
    }

    private static void expectRefusedRun(VoidCall call, int status, String code, String name) throws Exception {
        expectRefused(() -> {
            call.run();
            return null;
        }, status, code, name);
    }

    private static void check(boolean condition, String name) {
        if (!condition) {
            throw new AssertionError(name);
        }
        checks++;
    }

    /** The routes the sign-in, the refresh, the logout and the revocation call. Token answers are taken in turn. */
    private static final class Gateway implements AutoCloseable {
        private final HttpServer server;
        final URI origin;
        private final List<String[]> calls = Collections.synchronizedList(new ArrayList<>());
        final Deque<String> tokens = new ArrayDeque<>();
        boolean issuer = true;
        String revocation;        // null: on this origin; "": none advertised; else that address
        boolean mfa;
        int logoutStatus = 204;
        int revokeStatus = 200;
        String revokeBody = "";
        int recoveryStatus = 204;
        String recoveryCode = "";

        private Gateway(HttpServer server) {
            this.server = server;
            this.origin = URI.create("http://127.0.0.1:" + server.getAddress().getPort());
        }

        static Gateway start() throws IOException {
            final HttpServer server = HttpServer.create(new InetSocketAddress(InetAddress.getLoopbackAddress(), 0), 0);
            final Gateway gateway = new Gateway(server);
            server.createContext("/", gateway::handle);
            server.start();
            return gateway;
        }

        List<String> paths() {
            synchronized (calls) {
                return calls.stream().map(call -> call[0]).toList();
            }
        }

        String lastPath() {
            final List<String> paths = paths();
            return paths.get(paths.size() - 1);
        }

        int count(String path) {
            return (int) paths().stream().filter(path::equals).count();
        }

        private String[] last(String path) {
            synchronized (calls) {
                for (int i = calls.size() - 1; i >= 0; i--) {
                    if (calls.get(i)[0].equals(path)) {
                        return calls.get(i);
                    }
                }
            }
            throw new AssertionError("no call to " + path + " in " + paths());
        }

        String body(String path) {
            return last(path)[1];
        }

        String cookie(String path) {
            return last(path)[2];
        }

        String authorization(String path) {
            return last(path)[3];
        }

        private void handle(HttpExchange exchange) throws IOException {
            final String call = exchange.getRequestMethod() + " " + exchange.getRequestURI().getRawPath();
            final String body = new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8);
            final String cookie = String.join("; ", exchange.getRequestHeaders().getOrDefault("Cookie", List.of()));
            calls.add(new String[] {call, body, cookie, exchange.getRequestHeaders().getFirst("Authorization")});
            try {
                route(exchange, call, body, cookie);
            } finally {
                exchange.close();
            }
        }

        private void route(HttpExchange exchange, String call, String body, String cookie) throws IOException {
            final String self = origin.toString();
            switch (call) {
                case "GET /v1/client-config/" + KEY -> json(exchange, 200, "{\"projectId\":\"" + PROJECT + "\",\"oidcDiscoveryEndpoint\":\"" + self
                    + "/.well-known/openid-configuration\",\"oidcPublicClientId\":\"" + CLIENT + "\",\"oidcScopes\":[\"openid\",\"offline_access\"],"
                    + "\"oidcRedirectUris\":[\"" + REDIRECT + "\"]}");
                case "GET /.well-known/openid-configuration" -> json(exchange, 200, "{" + (issuer ? "\"issuer\":\"" + self + "/p/" + PROJECT + "\"," : "")
                    + "\"authorization_endpoint\":\"" + self + "/connect/authorize\",\"token_endpoint\":\"" + self + "/connect/token\""
                    + ("".equals(revocation) ? "" : ",\"revocation_endpoint\":\"" + (revocation == null ? self + "/connect/revoke" : revocation) + "\"") + "}");
                case "POST /auth/login" -> {
                    if (mfa) {
                        exchange.getResponseHeaders().add("Set-Cookie", "yb_two_factor=pending; path=/; httponly");
                        json(exchange, 202, "{\"status\":202,\"code\":\"mfa_required\"}");
                    } else {
                        identify(exchange);
                    }
                }
                case "POST /auth/mfa/recovery/use" -> {
                    if (recoveryStatus == 204) {
                        identify(exchange);
                    } else {
                        json(exchange, recoveryStatus, "{\"status\":" + recoveryStatus + ",\"code\":\"" + recoveryCode + "\"}");
                    }
                }
                case "GET /connect/authorize" -> {
                    if (!cookie.contains("yb_identity=signed-in")) {
                        json(exchange, 401, "{\"code\":\"interactive_login_required\"}");
                        return;
                    }
                    final Map<String, String> query = parseQuery(exchange.getRequestURI().getRawQuery());
                    exchange.getResponseHeaders().add("Location", REDIRECT + "?code=code-1&state=" + query.get("state"));
                    exchange.sendResponseHeaders(302, -1);
                }
                case "POST /connect/token" -> {
                    final String answer = tokens.size() > 1 ? tokens.poll() : tokens.isEmpty()
                        ? tokens("access-1", "refresh-1", idToken("RS256", claims(this, USER_A, "access-1")), 3600) : tokens.peek();
                    json(exchange, answer.startsWith("{\"error\"") ? 400 : 200, answer);
                }
                case "POST /auth/logout" -> {
                    if (logoutStatus == 204) {
                        exchange.sendResponseHeaders(204, -1);
                    } else {
                        json(exchange, logoutStatus, "{\"status\":" + logoutStatus + ",\"code\":\"unavailable\"}");
                    }
                }
                case "POST /connect/revoke" -> {
                    if (revokeBody.isEmpty()) {
                        exchange.sendResponseHeaders(revokeStatus, -1);
                    } else {
                        json(exchange, revokeStatus, revokeBody);
                    }
                }
                default -> json(exchange, 404, "{}");
            }
        }

        private static void identify(HttpExchange exchange) throws IOException {
            exchange.getResponseHeaders().add("Set-Cookie", "yb_identity=signed-in; path=/; httponly");
            exchange.sendResponseHeaders(204, -1);
        }

        private static void json(HttpExchange exchange, int status, String body) throws IOException {
            final byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
            exchange.getResponseHeaders().add("Content-Type", "application/json");
            exchange.sendResponseHeaders(status, bytes.length);
            exchange.getResponseBody().write(bytes);
        }

        @Override
        public void close() {
            server.stop(0);
        }
    }
}

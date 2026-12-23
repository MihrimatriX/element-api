package com.elementmarket.wallet.web;

import org.springframework.http.HttpStatus;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.UUID;
import java.util.regex.Pattern;

/**
 * Trust in the gateway: it has checked the user's API key and forwards the shared INTERNAL_API_KEY together with
 * the caller's X-User-Id. Without both, nobody is identified.
 */
final class GatewayAuth {

    private static final Pattern USER_ID_PATTERN =
            Pattern.compile("(?i)^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$");

    private final byte[] internalApiKey;

    GatewayAuth(String internalApiKey) {
        this.internalApiKey = internalApiKey.getBytes(StandardCharsets.UTF_8);
    }

    /** The user the gateway vouches for, or a 401 {@link Problem}. */
    UUID callerOf(String key, String userId) {
        // MessageDigest.isEqual takes the same time wherever the first difference is, so timing leaks no key.
        boolean trusted = key != null && MessageDigest.isEqual(internalApiKey, key.getBytes(StandardCharsets.UTF_8));
        if (!trusted || userId == null || !USER_ID_PATTERN.matcher(userId).matches()) {
            throw new Problem(HttpStatus.UNAUTHORIZED, "Unauthorized");
        }
        return UUID.fromString(userId);
    }
}

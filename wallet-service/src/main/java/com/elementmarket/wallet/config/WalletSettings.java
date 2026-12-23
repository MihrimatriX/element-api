package com.elementmarket.wallet.config;

import java.math.BigDecimal;

/**
 * Wallet configuration: purchase cap, signup grant, neighbour URLs, desk sell spread (0.008 is 0.8%) and the
 * internal API key. Amounts are decimals from the environment to the database, never double. order-service reads
 * the same CREDIT_LIMIT, so a value means the same there: unset or empty is the default, and it must be positive.
 */
public record WalletSettings(
        BigDecimal creditLimit,
        BigDecimal welcomeGrant,
        String catalogUrl,
        String compoundUrl,
        BigDecimal spreadPct,
        String internalApiKey) {

    private static final BigDecimal DEFAULT_CREDIT_LIMIT = new BigDecimal("50000");

    public WalletSettings {
        if (creditLimit == null) {
            // How Spring reads a variable that is there but empty, which is what compose makes of an unset one.
            creditLimit = DEFAULT_CREDIT_LIMIT;
        }
        if (creditLimit.signum() <= 0) {
            throw new IllegalArgumentException("CREDIT_LIMIT must be a positive amount: " + creditLimit);
        }
        if (spreadPct.signum() < 0 || spreadPct.compareTo(BigDecimal.ONE) >= 0) {
            throw new IllegalArgumentException("MARKET_SPREAD_PCT must be from 0 up to, not including, 1: " + spreadPct);
        }
    }
}

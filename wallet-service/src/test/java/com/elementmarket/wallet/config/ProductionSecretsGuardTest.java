package com.elementmarket.wallet.config;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.NullSource;
import org.junit.jupiter.params.provider.ValueSource;
import org.springframework.mock.env.MockEnvironment;

import static org.junit.jupiter.api.Assertions.assertDoesNotThrow;
import static org.junit.jupiter.api.Assertions.assertThrows;

/** A public deployment with a guessable service key must not start. */
class ProductionSecretsGuardTest {

    private static final String STRONG_KEY = "4f9c1d7e2b8a46d0935ce1f7a8b2d6c3";

    @ParameterizedTest
    @NullSource
    @ValueSource(strings = {
        "", "short", "element-internal-dev-key",
        "replace-with-a-long-random-value-of-32-chars", "CHANGEME-changeme-changeme-changeme"
    })
    void aWeakKeyStopsAProductionStart(String key) {
        MockEnvironment byVariable = new MockEnvironment().withProperty("ELEMENT_ENV", "Prod");
        MockEnvironment byProfile = new MockEnvironment();
        byProfile.setActiveProfiles("production");
        assertThrows(IllegalStateException.class, () -> new ProductionSecretsGuard(byVariable, key).run(null));
        assertThrows(IllegalStateException.class, () -> new ProductionSecretsGuard(byProfile, key).run(null));
    }

    @Test
    void aStrongKeyStartsEverywhereAndADevKeyOnlyOutsideProduction() {
        MockEnvironment production = new MockEnvironment().withProperty("ELEMENT_ENV", "prod");
        assertDoesNotThrow(() -> new ProductionSecretsGuard(production, STRONG_KEY).run(null));
        assertDoesNotThrow(() -> new ProductionSecretsGuard(new MockEnvironment(), "element-internal-dev-key").run(null));
    }
}

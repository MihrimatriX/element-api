package com.elementmarket.wallet.config;

import com.elementmarket.wallet.application.Market;
import com.elementmarket.wallet.application.Outbox;
import com.elementmarket.wallet.application.WalletRepository;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.springframework.boot.test.context.ConfigDataApplicationContextInitializer;
import org.springframework.boot.test.context.runner.ApplicationContextRunner;
import org.springframework.core.env.SystemEnvironmentPropertySource;
import org.springframework.transaction.PlatformTransactionManager;

import java.math.BigDecimal;
import java.util.Map;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.mockito.Mockito.mock;

/**
 * What the service makes of its environment. order-service reads the same CREDIT_LIMIT and answers with it before
 * the wallet does, so both must agree on what a value means; its config.test.ts has the same cases.
 */
class WalletSettingsTest {

    private final ApplicationContextRunner service = new ApplicationContextRunner()
            .withInitializer(new ConfigDataApplicationContextInitializer())
            .withUserConfiguration(WalletWiring.class)
            .withBean(WalletRepository.class, () -> mock(WalletRepository.class))
            .withBean(Outbox.class, () -> mock(Outbox.class))
            .withBean(Market.class, () -> mock(Market.class))
            .withBean(PlatformTransactionManager.class, () -> mock(PlatformTransactionManager.class));

    @Test
    void theCreditLimitIs50000WhenNobodySetsIt() {
        service.run(context -> assertEquals(new BigDecimal("50000"), context.getBean(WalletSettings.class).creditLimit()));
    }

    @ParameterizedTest
    @CsvSource({"'', 50000", "250.5, 250.5"})
    void anEmptyCreditLimitCountsAsUnset(String value, BigDecimal limit) {
        withEnvironment("CREDIT_LIMIT", value)
                .run(context -> assertEquals(limit, context.getBean(WalletSettings.class).creditLimit()));
    }

    @ParameterizedTest
    @CsvSource({"CREDIT_LIMIT, '50.000,00'", "CREDIT_LIMIT, -1", "CREDIT_LIMIT, 0", "CREDIT_LIMIT, many", "MARKET_SPREAD_PCT, 1"})
    void aValueNobodyCouldTradeWithStopsTheStart(String variable, String value) {
        withEnvironment(variable, value).run(context -> assertNotNull(context.getStartupFailure()));
    }

    private ApplicationContextRunner withEnvironment(String variable, String value) {
        return service.withInitializer(context -> context.getEnvironment().getPropertySources()
                .addFirst(new SystemEnvironmentPropertySource("the container's environment", Map.of(variable, value))));
    }
}

package com.elementmarket.wallet.config;

import com.elementmarket.wallet.application.DeskService;
import com.elementmarket.wallet.application.Market;
import com.elementmarket.wallet.application.Outbox;
import com.elementmarket.wallet.application.WalletRepository;
import com.elementmarket.wallet.application.WalletService;
import com.elementmarket.wallet.domain.Money;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.scheduling.annotation.EnableScheduling;
import org.springframework.transaction.PlatformTransactionManager;
import org.springframework.transaction.TransactionDefinition;
import org.springframework.transaction.support.TransactionOperations;
import org.springframework.transaction.support.TransactionTemplate;

import java.math.BigDecimal;

/** Builds the use cases from their ports and turns on the outbox relay schedule. */
@Configuration
@EnableScheduling
public class WalletWiring {

    /** Collects the wallet.* and internal.api-key properties into one immutable settings object. */
    @Bean
    public WalletSettings walletSettings(
            @Value("${wallet.credit-limit:50000}") BigDecimal creditLimit,
            @Value("${wallet.welcome-grant:10000}") BigDecimal welcomeGrant,
            @Value("${wallet.catalog-url:http://localhost:5002}") String catalogUrl,
            @Value("${wallet.compound-url:http://localhost:5007}") String compoundUrl,
            @Value("${wallet.market-spread-pct:0.008}") BigDecimal spreadPct,
            @Value("${internal.api-key:element-internal-dev-key}") String internalApiKey) {
        return new WalletSettings(creditLimit, welcomeGrant, catalogUrl, compoundUrl, spreadPct, internalApiKey);
    }

    /**
     * READ COMMITTED on purpose, whatever the database defaults to. Every use case first waits for the wallet's
     * row lock and then has to see what the previous holder committed; under REPEATABLE READ or stricter that
     * wait ends in "could not serialize access" instead.
     */
    @Bean
    public TransactionOperations transactions(PlatformTransactionManager transactionManager) {
        TransactionTemplate template = new TransactionTemplate(transactionManager);
        template.setIsolationLevel(TransactionDefinition.ISOLATION_READ_COMMITTED);
        return template;
    }

    @Bean
    public WalletService walletService(
            WalletRepository wallets, Outbox outbox, TransactionOperations tx, WalletSettings settings) {
        return new WalletService(
                wallets, outbox, tx, Money.of(settings.creditLimit()), Money.of(settings.welcomeGrant()));
    }

    @Bean
    public DeskService deskService(
            WalletRepository wallets, Outbox outbox, Market market, TransactionOperations tx, WalletSettings settings) {
        return new DeskService(wallets, outbox, market, tx, Money.of(settings.welcomeGrant()));
    }
}

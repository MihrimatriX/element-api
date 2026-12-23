package com.elementmarket.inventory.config;

import com.elementmarket.inventory.application.InventoryService;
import com.elementmarket.inventory.application.Outbox;
import com.elementmarket.inventory.application.StockRepository;
import com.elementmarket.inventory.domain.Grams;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.scheduling.annotation.EnableScheduling;
import org.springframework.transaction.PlatformTransactionManager;
import org.springframework.transaction.TransactionDefinition;
import org.springframework.transaction.support.TransactionOperations;
import org.springframework.transaction.support.TransactionTemplate;

import java.math.BigDecimal;

/** Builds the {@link InventoryService} from its ports and turns on the outbox relay schedule. */
@Configuration
@EnableScheduling
public class InventoryWiring {

    /**
     * READ COMMITTED on purpose, whatever the database defaults to. Every use case first waits for a row lock and
     * then has to see what the previous holder committed; under REPEATABLE READ or stricter that wait ends in
     * "could not serialize access" instead.
     */
    @Bean
    public TransactionOperations transactions(PlatformTransactionManager transactionManager) {
        TransactionTemplate template = new TransactionTemplate(transactionManager);
        template.setIsolationLevel(TransactionDefinition.ISOLATION_READ_COMMITTED);
        return template;
    }

    /** {@code defaultStockGrams}: seeded for a symbol on its first write, and reported for symbols never seen. */
    @Bean
    public InventoryService inventoryService(
            StockRepository stock,
            Outbox outbox,
            TransactionOperations tx,
            @Value("${inventory.default-stock-grams:100000}") BigDecimal defaultStockGrams) {
        return new InventoryService(stock, outbox, tx, Grams.of(defaultStockGrams));
    }
}

package com.elementmarket.inventory.config;

import org.junit.jupiter.api.Test;
import org.springframework.boot.amqp.autoconfigure.RabbitProperties;
import org.springframework.boot.context.properties.bind.Bindable;
import org.springframework.boot.context.properties.bind.Binder;
import org.springframework.boot.env.YamlPropertySourceLoader;
import org.springframework.core.env.StandardEnvironment;
import org.springframework.core.io.ClassPathResource;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.time.Duration;

import static org.junit.jupiter.api.Assertions.assertEquals;

/**
 * A database or a broker that freezes, or sits behind a broken network, keeps its connections open and says
 * nothing. By default the database driver listens to it for ever and the broker's client for two minutes.
 */
class SilentNeighbourSettingsTest {

    private final Binder settings = settings();

    @Test
    void aStatementIsGivenUpAfterTenSeconds() {
        var driver = settings.bind("spring.datasource.hikari.data-source-properties", Bindable.mapOf(String.class, String.class));
        assertEquals("10", driver.get().get("socketTimeout"), "seconds");
    }

    @Test
    void theBrokerHasToShowASignOfLifeEveryTenSeconds() {
        var rabbit = settings.bind("spring.rabbitmq", RabbitProperties.class).get();
        assertEquals(Duration.ofSeconds(10), rabbit.getRequestedHeartbeat());
    }

    private static Binder settings() {
        var environment = new StandardEnvironment();
        try {
            new YamlPropertySourceLoader().load("application", new ClassPathResource("application.yml"))
                    .forEach(environment.getPropertySources()::addLast);
        } catch (IOException e) {
            throw new UncheckedIOException(e);
        }
        return Binder.get(environment);
    }
}

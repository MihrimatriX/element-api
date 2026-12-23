package com.elementmarket.inventory;

import org.junit.jupiter.api.Assumptions;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;

import static org.junit.jupiter.api.Assertions.assertEquals;

/**
 * wallet-service and inventory-service keep their own copy of the outbox, the MassTransit envelope and the rule
 * for a database that is away: they are built and released apart, and a shared library would tie them together
 * for a few small files. The copies may only differ in the service's name, so a fix in one is not forgotten in
 * the other. This test is in both services, because a change runs only the tests of the service it touches.
 */
class MessagingCopiesInStepTest {

    @ParameterizedTest
    @ValueSource(strings = {
        "application/Delivery", "application/Outbox", "config/DatabaseOutage", "domain/PermanentRefusalException",
        "infrastructure/JdbcOutbox", "infrastructure/OutboxRelay", "infrastructure/RabbitOutboxPublisher",
        "messaging/MalformedMessageException", "messaging/MassTransitMessage"
    })
    void theCopyInTheOtherServiceIsTheSame(String file) throws IOException {
        // A build that sees one service only, such as the Docker image, has nothing to compare.
        Assumptions.assumeTrue(Files.isDirectory(sources("wallet")) && Files.isDirectory(sources("inventory")));
        assertEquals(withoutServiceName("wallet", file), withoutServiceName("inventory", file));
    }

    private static Path sources(String service) {
        return Path.of("..", service + "-service", "src/main/java/com/elementmarket", service);
    }

    private static String withoutServiceName(String service, String file) throws IOException {
        String source = Files.readString(sources(service).resolve(file + ".java"));
        return source.replace("\r\n", "\n").replace(service, "SERVICE");
    }
}

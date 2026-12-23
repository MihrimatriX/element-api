package com.elementmarket.inventory.messaging;

import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.amqp.core.BindingBuilder;
import org.springframework.amqp.core.FanoutExchange;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageBuilder;
import org.springframework.amqp.core.Queue;
import org.springframework.amqp.rabbit.core.RabbitAdmin;
import org.springframework.amqp.rabbit.core.RabbitTemplate;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.test.annotation.DirtiesContext;
import org.springframework.test.context.DynamicPropertyRegistry;
import org.springframework.test.context.DynamicPropertySource;
import org.testcontainers.containers.GenericContainer;
import org.testcontainers.containers.wait.strategy.Wait;
import org.testcontainers.junit.jupiter.Container;
import org.testcontainers.junit.jupiter.Testcontainers;
import org.testcontainers.postgresql.PostgreSQLContainer;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.ObjectMapper;

import java.time.Duration;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;

/**
 * The whole service (real wiring, listener, use case, outbox relay) between a real RabbitMQ and PostgreSQL:
 * what goes in as a MassTransit envelope comes out as one, and what cannot be read is parked instead of lost.
 */
@Testcontainers(disabledWithoutDocker = true)
@SpringBootTest(properties = "inventory.outbox.poll-ms=100")
@DirtiesContext // its broker is gone after this class; a cached context would keep reconnecting
class InventoryMessagingIntegrationTest {

    private static final int AMQP_PORT = 5672;
    /** Below the 15 s a delivery spends in the listener's retries, so parking without them can be told apart. */
    private static final Duration PATIENCE = Duration.ofSeconds(8);
    private static final String FAILED_QUEUE = "inventory-service_failed";

    @Container
    static final PostgreSQLContainer POSTGRES = new PostgreSQLContainer("postgres:16-alpine");

    @Container
    static final GenericContainer<?> RABBIT = new GenericContainer<>("rabbitmq:4.4-management-alpine")
            .withExposedPorts(AMQP_PORT)
            .waitingFor(Wait.forLogMessage(".*Server startup complete.*", 1));

    @DynamicPropertySource
    static void useTheContainers(DynamicPropertyRegistry registry) {
        registry.add("spring.datasource.url", POSTGRES::getJdbcUrl);
        registry.add("spring.datasource.username", POSTGRES::getUsername);
        registry.add("spring.datasource.password", POSTGRES::getPassword);
        registry.add("spring.rabbitmq.host", RABBIT::getHost);
        registry.add("spring.rabbitmq.port", () -> RABBIT.getMappedPort(AMQP_PORT));
    }

    @Autowired
    private RabbitTemplate rabbit;

    @Autowired
    private ObjectMapper mapper;

    @Autowired
    private JdbcTemplate jdbc;

    private RabbitAdmin admin;

    @BeforeEach
    void setUp() {
        admin = new RabbitAdmin(rabbit);
        admin.purgeQueue(FAILED_QUEUE);
    }

    @Test
    void anOrderIsAnsweredAndItsNewStockLevelAnnouncedInTheEnvelopeTheOtherServicesRead() throws Exception {
        String replies = queueBoundTo("StockReservedEvent");
        String levels = queueBoundTo("StockLevelsChangedEvent");
        UUID order = UUID.randomUUID();

        publish("OrderSubmittedEvent", order(order, "Fe", "12.5"));

        JsonNode reply = mapper.readTree(receive(replies).getBody());
        assertEquals("urn:message:Element.Shared.Events:StockReservedEvent", reply.get("messageType").get(0).asString());
        assertEquals(order.toString(), reply.get("message").get("orderId").asString());
        // Consumers dedupe on this id, so it has to be the outbox row's.
        assertEquals(1, jdbc.queryForObject("SELECT count(*) FROM outbox WHERE id = ?::uuid", Integer.class,
                reply.get("messageId").asString()));
        JsonNode level = mapper.readTree(receive(levels).getBody()).get("message").get("items").get(0);
        assertEquals("FE", level.get("symbol").asString());
        assertEquals("100000.0000", level.get("stockGrams").asString());
        assertEquals("12.5000", level.get("reservedGrams").asString());
        assertEquals(1, level.get("version").asLong());
    }

    @Test
    void anEventThatCannotBeReadIsParkedAtOnceAndDoesNotHoldUpTheNextOne() throws Exception {
        String replies = queueBoundTo("StockReservedEvent");
        UUID order = UUID.randomUUID();

        publish("OrderSubmittedEvent", "{\"orderId\":\"not-an-id\",\"elementSymbol\":\"AU\",\"quantity\":1}");
        publish("OrderSubmittedEvent", order(order, "AU", "1"));

        assertEquals(order.toString(), mapper.readTree(receive(replies).getBody()).get("message").get("orderId").asString());
        assertNotNull(rabbit.receive(FAILED_QUEUE, 1_000), "the unreadable event is kept for a person to see");
    }

    /** Everybody who orders that element would otherwise hold up all other orders for 15 s each. */
    @Test
    void anOrderForABrokenShelfIsParkedAtOnceAndDoesNotHoldUpTheNextOne() throws Exception {
        String replies = queueBoundTo("StockReservedEvent");
        jdbc.execute("ALTER TABLE stock_items DROP CONSTRAINT stock_items_never_oversold");
        jdbc.update("INSERT INTO stock_items (symbol, stock_grams, reserved_grams) VALUES ('PB', 1, 2)");
        UUID order = UUID.randomUUID();

        publish("OrderSubmittedEvent", order(UUID.randomUUID(), "PB", "1"));
        publish("OrderSubmittedEvent", order(order, "AG", "1"));

        assertEquals(order.toString(), mapper.readTree(receive(replies).getBody()).get("message").get("orderId").asString());
        assertNotNull(rabbit.receive(FAILED_QUEUE, 1_000), "the order is kept for a person to see");
    }

    private static String order(UUID id, String symbol, String quantity) {
        return """
                {"orderId":"%s","customerId":"%s","elementSymbol":"%s","quantity":%s,"totalPrice":10}
                """.formatted(id, UUID.randomUUID(), symbol, quantity);
    }

    /** Declares the exchange as its consumer would, with a queue that sees everything published from now on. */
    private String queueBoundTo(String eventType) {
        FanoutExchange exchange = new FanoutExchange("Element.Shared.Events:" + eventType, true, false);
        Queue queue = new Queue("test-" + UUID.randomUUID());
        admin.declareExchange(exchange);
        admin.declareQueue(queue);
        admin.declareBinding(BindingBuilder.bind(queue).to(exchange));
        return queue.getName();
    }

    private void publish(String eventType, String payloadJson) {
        String envelope = """
                {"messageId":"%s","messageType":["urn:message:Element.Shared.Events:%s"],"message":%s}
                """.formatted(UUID.randomUUID(), eventType, payloadJson);
        rabbit.send("Element.Shared.Events:" + eventType, "", MessageBuilder.withBody(envelope.getBytes()).build());
    }

    private Message receive(String queue) {
        Message message = rabbit.receive(queue, PATIENCE.toMillis());
        assertNotNull(message, "no message on " + queue + " in time");
        return message;
    }
}

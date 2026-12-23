package com.elementmarket.wallet.messaging;

import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.application.WalletService;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageBuilder;
import org.springframework.amqp.core.Queue;
import org.springframework.amqp.core.BindingBuilder;
import org.springframework.amqp.core.FanoutExchange;
import org.springframework.amqp.rabbit.core.RabbitAdmin;
import org.springframework.amqp.rabbit.core.RabbitTemplate;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.test.annotation.DirtiesContext;
import org.springframework.test.context.DynamicPropertyRegistry;
import org.springframework.test.context.DynamicPropertySource;
import org.springframework.transaction.support.TransactionOperations;
import org.testcontainers.containers.GenericContainer;
import org.testcontainers.containers.wait.strategy.Wait;
import org.testcontainers.junit.jupiter.Container;
import org.testcontainers.junit.jupiter.Testcontainers;
import org.testcontainers.postgresql.PostgreSQLContainer;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.ObjectMapper;

import java.time.Duration;
import java.time.Instant;
import java.util.List;
import java.util.UUID;
import java.util.function.BooleanSupplier;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.junit.jupiter.api.Assertions.fail;

/**
 * The whole service (real wiring, listener, use case, outbox relay) between a real RabbitMQ and PostgreSQL:
 * what goes in as a MassTransit envelope comes out as one, what cannot be read is parked, and a reply waits in
 * the outbox until somebody has declared its exchange.
 */
@Testcontainers(disabledWithoutDocker = true)
@SpringBootTest(properties = "wallet.outbox.poll-ms=100")
@DirtiesContext // its broker is gone after this class; a cached context would keep reconnecting
class WalletMessagingIntegrationTest {

    private static final int AMQP_PORT = 5672;
    /** Below the 15 s a delivery spends in the listener's retries, so parking without them can be told apart. */
    private static final Duration PATIENCE = Duration.ofSeconds(8);
    private static final String FAILED_QUEUE = "wallet-service_failed";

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

    @Autowired
    private WalletService wallets;

    @Autowired
    private TransactionOperations tx;

    private RabbitAdmin admin;

    @BeforeEach
    void setUp() {
        admin = new RabbitAdmin(rabbit);
        admin.purgeQueue(FAILED_QUEUE);
    }

    @Test
    void aPaymentRequestIsAnsweredInTheEnvelopeTheOtherServicesRead() throws Exception {
        String replies = queueBoundTo("PaymentProcessedEvent");
        UUID order = UUID.randomUUID();

        publish("PaymentRequestedEvent", paymentRequest(order, customerWithAWallet(), "12.5"));

        Message reply = receive(replies);
        assertEquals("application/vnd.masstransit+json", reply.getMessageProperties().getContentType());
        assertEquals("urn:message:Element.Shared.Events:PaymentProcessedEvent",
                reply.getMessageProperties().getHeader("MT-Message-Type").toString());
        JsonNode envelope = mapper.readTree(reply.getBody());
        assertEquals("urn:message:Element.Shared.Events:PaymentProcessedEvent", envelope.get("messageType").get(0).asString());
        assertEquals(order.toString(), envelope.get("message").get("orderId").asString());
        // Consumers dedupe on this id, so it has to be the outbox row's.
        assertEquals(1, jdbc.queryForObject("SELECT count(*) FROM outbox WHERE id = ?::uuid", Integer.class,
                envelope.get("messageId").asString()));
    }

    @Test
    void anEventThatCannotBeReadIsParkedAtOnceAndDoesNotHoldUpTheNextOne() throws Exception {
        String replies = queueBoundTo("PaymentProcessedEvent");
        UUID order = UUID.randomUUID();

        publish("PaymentRequestedEvent", "{\"orderId\":\"%s\",\"amount\":5}".formatted(UUID.randomUUID()));
        publish("PaymentRequestedEvent", paymentRequest(order, customerWithAWallet(), "5"));

        assertEquals(order.toString(), orderIn(receive(replies)));
        assertNotNull(rabbit.receive(FAILED_QUEUE, 1_000), "the unreadable event is kept for a person to see");
    }

    /** One deleted account with ten orders on their way once held up every other customer for two minutes. */
    @Test
    void anEventThatIsRefusedForGoodIsParkedAtOnceAndDoesNotHoldUpTheNextCustomer() throws Exception {
        String replies = queueBoundTo("PaymentProcessedEvent");
        UUID customer = customerWithAWallet();
        UUID delivered = UUID.randomUUID();
        publish("PaymentRequestedEvent", paymentRequest(delivered, customer, "5"));
        assertEquals(delivered.toString(), orderIn(receive(replies)));
        publish("AssetsCreditedEvent", delivery(delivered, customer));

        publish("PaymentRefundRequestedEvent", delivery(delivered, customer));
        publish("AssetsCreditedEvent", delivery(UUID.randomUUID(), customer));
        UUID next = UUID.randomUUID();
        publish("PaymentRequestedEvent", paymentRequest(next, customerWithAWallet(), "5"));

        assertEquals(next.toString(), orderIn(receive(replies)));
        for (String refused : List.of("a refund of a delivered order", "grams nobody paid for")) {
            assertNotNull(rabbit.receive(FAILED_QUEUE, 1_000), refused + " is kept for a person to see");
        }
    }

    /** A parked message would keep the customer id of somebody who asked to be forgotten. */
    @Test
    void theGramsOfAnAccountDeletedMeanwhileAreDroppedAndLeaveNoTrace() throws Exception {
        String replies = queueBoundTo("PaymentProcessedEvent");
        UUID customer = customerWithAWallet();
        UUID paid = UUID.randomUUID();
        publish("PaymentRequestedEvent", paymentRequest(paid, customer, "5"));
        assertEquals(paid.toString(), orderIn(receive(replies)));
        wallets.eraseAccount(new EraseAccount(customer));

        publish("AssetsCreditedEvent", delivery(paid, customer));
        UUID next = UUID.randomUUID();
        publish("PaymentRequestedEvent", paymentRequest(next, customerWithAWallet(), "5"));

        assertEquals(next.toString(), orderIn(receive(replies)));
        assertNull(rabbit.receive(FAILED_QUEUE), "no message with the deleted customer's id is kept");
        assertEquals(0, jdbc.queryForObject("SELECT count(*) FROM wallets WHERE user_id = ?", Integer.class, customer));
    }

    @Test
    void aReplyWaitsInTheOutboxUntilItsExchangeExists() throws Exception {
        // Nobody has declared PaymentFailedEvent on this fresh broker, as when order-service never connected yet.
        UUID order = UUID.randomUUID();
        publish("PaymentRequestedEvent", paymentRequest(order, customerWithAWallet(), "60000"));
        await("the refusal in the outbox", () -> pendingRepliesOf(order) == 1);
        Thread.sleep(500); // several relay ticks
        assertEquals(1, pendingRepliesOf(order), "a reply the broker did not take is not marked as sent");

        // An exchange without its queue drops what it gets, and the relay is quick enough to hit that moment. It
        // skips a row somebody has locked.
        String refusals = tx.execute(status -> {
            jdbc.queryForList("SELECT id FROM outbox WHERE published_at IS NULL FOR UPDATE");
            return queueBoundTo("PaymentFailedEvent");
        });

        JsonNode message = mapper.readTree(receive(refusals).getBody()).get("message");
        assertEquals(order.toString(), message.get("orderId").asString());
        assertEquals("Credit limit exceeded (50000 KREDI limit).", message.get("reason").asString());
        await("the refusal marked as sent", () -> pendingRepliesOf(order) == 0);
    }

    @Test
    void anEventOfAnotherServiceIsIgnored() throws Exception {
        publish("PaymentRequestedEvent", "SomethingElseEvent", "{\"orderId\":\"%s\"}".formatted(UUID.randomUUID()));
        String replies = queueBoundTo("PaymentProcessedEvent");
        publish("PaymentRequestedEvent", paymentRequest(UUID.randomUUID(), customerWithAWallet(), "5"));

        receive(replies);
        assertNull(rabbit.receive(FAILED_QUEUE), "not ours is not an error");
    }

    private int pendingRepliesOf(UUID order) {
        return jdbc.queryForObject(
                "SELECT count(*) FROM outbox WHERE published_at IS NULL AND payload ->> 'orderId' = ?",
                Integer.class, order.toString());
    }

    /** As order-service leaves a customer it accepted an order of: it has asked for the balance. */
    private UUID customerWithAWallet() {
        UUID customer = UUID.randomUUID();
        wallets.walletOf(customer);
        return customer;
    }

    private String orderIn(Message message) throws Exception {
        return mapper.readTree(message.getBody()).get("message").get("orderId").asString();
    }

    /** The fields AssetsCredited and PaymentRefundRequested have in common, and the price only the first one has. */
    private static String delivery(UUID order, UUID customer) {
        return """
                {"orderId":"%s","customerId":"%s","elementSymbol":"AU","quantity":2,"totalPrice":5}
                """.formatted(order, customer);
    }

    private static String paymentRequest(UUID order, UUID customer, String amount) {
        return """
                {"orderId":"%s","customerId":"%s","amount":%s,"elementSymbol":"AU","quantity":2}
                """.formatted(order, customer, amount);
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
        publish(eventType, eventType, payloadJson);
    }

    private void publish(String exchangeOf, String eventType, String payloadJson) {
        String envelope = """
                {"messageId":"%s","messageType":["urn:message:Element.Shared.Events:%s"],"message":%s}
                """.formatted(UUID.randomUUID(), eventType, payloadJson);
        rabbit.send("Element.Shared.Events:" + exchangeOf, "", MessageBuilder.withBody(envelope.getBytes()).build());
    }

    private Message receive(String queue) {
        Message message = rabbit.receive(queue, PATIENCE.toMillis());
        assertNotNull(message, "no message on " + queue + " in time");
        return message;
    }

    private static void await(String what, BooleanSupplier condition) throws InterruptedException {
        Instant deadline = Instant.now().plus(PATIENCE);
        while (!condition.getAsBoolean()) {
            if (Instant.now().isAfter(deadline)) {
                fail("not in time: " + what);
            }
            Thread.sleep(50);
        }
        assertTrue(condition.getAsBoolean());
    }
}

package com.elementmarket.inventory.config;

import com.elementmarket.inventory.messaging.MassTransitMessage;
import org.springframework.amqp.core.Binding;
import org.springframework.amqp.core.BindingBuilder;
import org.springframework.amqp.core.FanoutExchange;
import org.springframework.amqp.core.Queue;
import org.springframework.amqp.rabbit.config.ContainerCustomizer;
import org.springframework.amqp.rabbit.core.RabbitTemplate;
import org.springframework.amqp.rabbit.listener.SimpleMessageListenerContainer;
import org.springframework.amqp.rabbit.retry.ImmediateRequeueMessageRecoverer;
import org.springframework.amqp.rabbit.retry.MessageRecoverer;
import org.springframework.amqp.rabbit.retry.RepublishMessageRecoverer;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.dao.DataAccessResourceFailureException;
import org.springframework.dao.TransientDataAccessException;
import org.springframework.transaction.CannotCreateTransactionException;

import java.sql.SQLTransientException;

/**
 * Declares the inventory queue and binds it to the MassTransit exchanges it consumes.
 * Exchange names follow MassTransit's "Element.Shared.Events:TypeName" convention so .NET and Node publishers reach us.
 */
@Configuration
public class RabbitConfig {

    /** Durable queue that receives every event inventory listens to. */
    public static final String INVENTORY_QUEUE = "inventory-service";
    /** Parking queue for deliveries that still fail after the listener retry budget. */
    public static final String INVENTORY_FAILED_QUEUE = INVENTORY_QUEUE + "_failed";

    @Bean
    public Queue inventoryQueue() {
        boolean durable = true;
        return new Queue(INVENTORY_QUEUE, durable);
    }

    @Bean
    public Queue inventoryFailedQueue() {
        boolean durable = true;
        return new Queue(INVENTORY_FAILED_QUEUE, durable);
    }

    /**
     * Retries exhausted (spring.rabbitmq.listener.simple.retry). A message that keeps failing on its own is parked,
     * same *_failed convention as wallet/order. When the database was the problem it goes back on the queue instead:
     * every handler is idempotent, and a parked release or fulfilment leaves stock reserved or uncounted for good.
     */
    @Bean
    public MessageRecoverer inventoryFailedRecoverer(RabbitTemplate rabbitTemplate) {
        MessageRecoverer park = new RepublishMessageRecoverer(rabbitTemplate, "", INVENTORY_FAILED_QUEUE);
        MessageRecoverer requeue = new ImmediateRequeueMessageRecoverer();
        return (message, cause) -> (isDatabaseUnavailable(cause) ? requeue : park).recover(message, cause);
    }

    /** True when any cause in the chain says the database was unreachable or only temporarily unable to answer. */
    static boolean isDatabaseUnavailable(Throwable failure) {
        for (Throwable cause = failure; cause != null; cause = cause.getCause()) {
            if (cause instanceof DataAccessResourceFailureException
                    || cause instanceof TransientDataAccessException
                    || cause instanceof CannotCreateTransactionException
                    || cause instanceof SQLTransientException) {
                return true;
            }
        }
        return false;
    }

    @Bean
    public FanoutExchange orderSubmittedEx() {
        return durableFanout("OrderSubmittedEvent");
    }

    @Bean
    public FanoutExchange stockReleaseEx() {
        return durableFanout("OrderStockReleaseEvent");
    }

    @Bean
    public FanoutExchange orderCompletedEx() {
        return durableFanout("OrderCompletedEvent");
    }

    @Bean
    public FanoutExchange elementSoldEx() {
        return durableFanout("ElementSoldEvent");
    }

    /**
     * Published, not consumed. Declared here because publishing to an exchange that does not exist fails, and
     * the outbox relay sends oldest first: without a subscriber this one event would hold back the saga replies
     * queued behind it. With no queue bound the broker simply drops it; readers catch up from GET /api/v1/stock.
     */
    @Bean
    public FanoutExchange stockLevelsChangedEx() {
        return durableFanout("StockLevelsChangedEvent");
    }

    @Bean
    public Binding bindSubmitted(Queue inventoryQueue, FanoutExchange orderSubmittedEx) {
        return BindingBuilder.bind(inventoryQueue).to(orderSubmittedEx);
    }

    @Bean
    public Binding bindRelease(Queue inventoryQueue, FanoutExchange stockReleaseEx) {
        return BindingBuilder.bind(inventoryQueue).to(stockReleaseEx);
    }

    @Bean
    public Binding bindCompleted(Queue inventoryQueue, FanoutExchange orderCompletedEx) {
        return BindingBuilder.bind(inventoryQueue).to(orderCompletedEx);
    }

    @Bean
    public Binding bindSold(Queue inventoryQueue, FanoutExchange elementSoldEx) {
        return BindingBuilder.bind(inventoryQueue).to(elementSoldEx);
    }

    /**
     * Default (fatal) stops the listener for good if a reconnect looks like an auth failure, which happens
     * while the broker restarts: process up, /health 200, queue never consumed. Keep retrying instead.
     */
    @Bean
    public ContainerCustomizer<SimpleMessageListenerContainer> keepListenerRetrying() {
        return container -> container.setPossibleAuthenticationFailureFatal(false);
    }

    private static FanoutExchange durableFanout(String eventTypeName) {
        boolean durable = true;
        boolean autoDelete = false;
        return new FanoutExchange(MassTransitMessage.exchange(eventTypeName), durable, autoDelete);
    }
}

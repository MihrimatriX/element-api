package com.elementmarket.wallet.config;

import com.elementmarket.wallet.domain.PermanentRefusalException;
import com.elementmarket.wallet.messaging.MalformedMessageException;
import com.elementmarket.wallet.messaging.MassTransitMessage;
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
import org.springframework.boot.amqp.autoconfigure.RabbitListenerRetrySettingsCustomizer;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;

import java.util.List;

/**
 * Declares the wallet queue, binds it to the MassTransit exchanges it consumes, and decides what happens to a
 * delivery that fails.
 * Exchange names follow MassTransit's "Element.Shared.Events:TypeName" convention so .NET and Node publishers reach us.
 */
@Configuration
public class RabbitConfig {

    /** Durable queue that receives every event the wallet listens to. */
    public static final String WALLET_QUEUE = "wallet-service";
    /** Parking queue for deliveries that still fail after the listener retry budget. */
    public static final String WALLET_FAILED_QUEUE = WALLET_QUEUE + "_failed";

    @Bean
    public Queue walletQueue() {
        boolean durable = true;
        return new Queue(WALLET_QUEUE, durable);
    }

    @Bean
    public Queue walletFailedQueue() {
        boolean durable = true;
        return new Queue(WALLET_FAILED_QUEUE, durable);
    }

    /**
     * An event that cannot be read, or that the wallet refuses for good, gets the same answer every time: park it
     * at once. There is one consumer, so its retries would hold up the orders of everybody else for 15 s each.
     */
    @Bean
    public RabbitListenerRetrySettingsCustomizer hopelessMessagesAreNotRetried() {
        return retry -> retry.setExceptionExcludes(
                List.of(MalformedMessageException.class, PermanentRefusalException.class));
    }

    /**
     * Retries exhausted (spring.rabbitmq.listener.simple.retry). A message that keeps failing on its own is parked,
     * same *_failed convention as order-service. When the database was the problem it goes back on the queue instead:
     * every handler is idempotent, and a parked refund or asset credit is money the customer never gets back.
     */
    @Bean
    public MessageRecoverer walletFailedRecoverer(RabbitTemplate rabbitTemplate) {
        MessageRecoverer park = new RepublishMessageRecoverer(rabbitTemplate, "", WALLET_FAILED_QUEUE);
        MessageRecoverer requeue = new ImmediateRequeueMessageRecoverer();
        return (message, cause) -> (DatabaseOutage.caused(cause) ? requeue : park).recover(message, cause);
    }

    /**
     * Default (true) permanently stops the listener when the broker closes the socket mid-handshake
     * (e.g. RabbitMQ still booting after a reboot) while /health stays green. Keep retrying instead.
     */
    @Bean
    public ContainerCustomizer<SimpleMessageListenerContainer> walletListenerCustomizer() {
        return container -> container.setPossibleAuthenticationFailureFatal(false);
    }

    @Bean
    public FanoutExchange paymentRequestedExchange() {
        return durableFanout("PaymentRequestedEvent");
    }

    @Bean
    public FanoutExchange paymentRefundExchange() {
        return durableFanout("PaymentRefundRequestedEvent");
    }

    @Bean
    public FanoutExchange assetsCreditedExchange() {
        return durableFanout("AssetsCreditedEvent");
    }

    /** identity-service announces a deleted account here; the wallet then removes what it holds for it. */
    @Bean
    public FanoutExchange userDeletedExchange() {
        return durableFanout("UserDeletedEvent");
    }

    @Bean
    public Binding bindPaymentRequested(Queue walletQueue, FanoutExchange paymentRequestedExchange) {
        return BindingBuilder.bind(walletQueue).to(paymentRequestedExchange);
    }

    @Bean
    public Binding bindPaymentRefund(Queue walletQueue, FanoutExchange paymentRefundExchange) {
        return BindingBuilder.bind(walletQueue).to(paymentRefundExchange);
    }

    @Bean
    public Binding bindAssetsCredited(Queue walletQueue, FanoutExchange assetsCreditedExchange) {
        return BindingBuilder.bind(walletQueue).to(assetsCreditedExchange);
    }

    @Bean
    public Binding bindUserDeleted(Queue walletQueue, FanoutExchange userDeletedExchange) {
        return BindingBuilder.bind(walletQueue).to(userDeletedExchange);
    }

    private static FanoutExchange durableFanout(String eventTypeName) {
        boolean durable = true;
        boolean autoDelete = false;
        return new FanoutExchange(MassTransitMessage.exchange(eventTypeName), durable, autoDelete);
    }
}

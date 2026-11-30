package com.elementmarket.wallet.messaging;

import com.elementmarket.wallet.application.WalletService;
import org.junit.jupiter.api.Test;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageProperties;
import tools.jackson.databind.json.JsonMapper;

import java.util.UUID;

import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;

/** How the listener routes identity-service's account deletions. */
class WalletListenerTest {

    private static final UUID USER = UUID.fromString("0b7f3f0e-5b0a-4a57-9c1c-2d1c4a3e9f10");

    private final WalletService wallets = mock(WalletService.class);
    private final WalletListener listener = new WalletListener(new JsonMapper(), wallets);

    @Test
    void aDeletedAccountIsErasedWhateverCasingThePublisherUses() throws Exception {
        // identity-service is .NET (MassTransit writes camelCase); the readers also accept PascalCase.
        listener.onMessage(userDeleted("{\"userId\":\"%s\",\"deletedAt\":\"2026-11-30T10:00:00Z\"}".formatted(USER)));
        listener.onMessage(userDeleted("{\"UserId\":\"%s\"}".formatted(USER.toString().toUpperCase())));

        verify(wallets, org.mockito.Mockito.times(2)).eraseUser(USER);
    }

    @Test
    void aDeletionWithoutAUserIsSkippedAndOneWithABrokenIdIsLeftToTheFailedQueue() throws Exception {
        listener.onMessage(userDeleted("{\"deletedAt\":\"2026-11-30T10:00:00Z\"}"));
        verifyNoInteractions(wallets);

        // The exception makes the broker retry and then park the message, where somebody sees it.
        assertThrows(IllegalArgumentException.class, () -> listener.onMessage(userDeleted("{\"userId\":\"not-an-id\"}")));
        verifyNoInteractions(wallets);
    }

    private static Message userDeleted(String payloadJson) {
        String envelope = """
                {"messageType":["urn:message:Element.Shared.Events:UserDeletedEvent"],
                 "messageId":"%s",
                 "message":%s}
                """.formatted(UUID.randomUUID(), payloadJson);
        return new Message(envelope.getBytes(), new MessageProperties());
    }
}

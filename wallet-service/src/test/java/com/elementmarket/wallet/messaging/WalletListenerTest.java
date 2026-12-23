package com.elementmarket.wallet.messaging;

import com.elementmarket.wallet.application.Delivery;
import com.elementmarket.wallet.application.WalletCommand;
import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.CreditAssets;
import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.application.WalletCommand.RefundOrder;
import com.elementmarket.wallet.application.WalletService;
import org.junit.jupiter.api.Test;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageProperties;

import java.util.Optional;
import java.util.UUID;

import static org.mockito.ArgumentMatchers.any;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.verifyNoMoreInteractions;
import static org.mockito.Mockito.when;

/** Each command reaches exactly its own use case. */
class WalletListenerTest {

    private final WalletMessageTranslator translator = mock(WalletMessageTranslator.class);
    private final WalletService wallets = mock(WalletService.class);
    private final WalletListener listener = new WalletListener(translator, wallets);

    @Test
    void everyCommandGoesToItsUseCase() {
        ChargeOrder charge = new ChargeOrder(null, null, null, null, null);
        RefundOrder refund = new RefundOrder(null, null, null, null);
        CreditAssets credit = new CreditAssets(
                new Delivery(UUID.randomUUID(), "AssetsCreditedEvent", UUID.randomUUID()), null, null, null, null, null, null);
        EraseAccount erase = new EraseAccount(null);

        deliver(charge);
        verify(wallets).chargeOrder(charge);
        deliver(refund);
        verify(wallets).refundOrder(refund);
        deliver(credit);
        verify(wallets).creditAssets(credit);
        deliver(erase);
        verify(wallets).eraseAccount(erase);
        verifyNoMoreInteractions(wallets);
    }

    @Test
    void aMessageForSomebodyElseCallsNothing() {
        deliver(null);
        verifyNoInteractions(wallets);
    }

    private void deliver(WalletCommand command) {
        when(translator.translate(any())).thenReturn(Optional.ofNullable(command));
        listener.onMessage(new Message(new byte[0], new MessageProperties()));
    }
}

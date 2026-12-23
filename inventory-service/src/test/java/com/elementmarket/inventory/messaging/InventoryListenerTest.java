package com.elementmarket.inventory.messaging;

import com.elementmarket.inventory.application.InventoryCommand;
import com.elementmarket.inventory.application.InventoryCommand.FulfillOrder;
import com.elementmarket.inventory.application.InventoryCommand.ReleaseStock;
import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.application.InventoryCommand.RestockSale;
import com.elementmarket.inventory.application.InventoryService;
import org.junit.jupiter.api.Test;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageProperties;

import java.util.Optional;

import static org.mockito.ArgumentMatchers.any;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.verifyNoMoreInteractions;
import static org.mockito.Mockito.when;

/** Each command reaches exactly its own use case. */
class InventoryListenerTest {

    private final InventoryMessageTranslator translator = mock(InventoryMessageTranslator.class);
    private final InventoryService inventory = mock(InventoryService.class);
    private final InventoryListener listener = new InventoryListener(translator, inventory);

    @Test
    void everyCommandGoesToItsUseCase() {
        ReserveStock reserve = new ReserveStock(null, null, null);
        ReleaseStock release = new ReleaseStock(null, null);
        FulfillOrder fulfill = new FulfillOrder(null);
        RestockSale sale = new RestockSale(null, null, null, null);

        deliver(reserve);
        verify(inventory).reserveForOrder(reserve);
        deliver(release);
        verify(inventory).releaseOrder(release);
        deliver(fulfill);
        verify(inventory).fulfillOrder(fulfill);
        deliver(sale);
        verify(inventory).restock(sale);
        verifyNoMoreInteractions(inventory);
    }

    @Test
    void aMessageForSomebodyElseCallsNothing() {
        deliver(null);
        verifyNoInteractions(inventory);
    }

    private void deliver(InventoryCommand command) {
        when(translator.translate(any())).thenReturn(Optional.ofNullable(command));
        listener.onMessage(new Message(new byte[0], new MessageProperties()));
    }
}

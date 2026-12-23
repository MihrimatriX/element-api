package com.elementmarket.inventory.messaging;

import com.elementmarket.inventory.application.InventoryCommand;
import com.elementmarket.inventory.application.InventoryCommand.FulfillOrder;
import com.elementmarket.inventory.application.InventoryCommand.ReleaseStock;
import com.elementmarket.inventory.application.InventoryCommand.ReserveStock;
import com.elementmarket.inventory.application.InventoryCommand.RestockSale;
import com.elementmarket.inventory.application.InventoryService;
import com.elementmarket.inventory.config.RabbitConfig;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.rabbit.annotation.RabbitListener;
import org.springframework.stereotype.Component;

/**
 * Inbound adapter for order saga and desk events: translates the message and calls the one use case it asks for,
 * which owns the transaction and the dedupe. An exception here makes the broker retry the delivery and finally
 * park it in inventory-service_failed.
 */
@Component
public class InventoryListener {

    private final InventoryMessageTranslator translator;
    private final InventoryService inventory;

    public InventoryListener(InventoryMessageTranslator translator, InventoryService inventory) {
        this.translator = translator;
        this.inventory = inventory;
    }

    @RabbitListener(queues = RabbitConfig.INVENTORY_QUEUE)
    public void onMessage(Message message) {
        translator.translate(message.getBody()).ifPresent(this::handle);
    }

    private void handle(InventoryCommand command) {
        switch (command) {
            case ReserveStock reserve -> inventory.reserveForOrder(reserve);
            case ReleaseStock release -> inventory.releaseOrder(release);
            case FulfillOrder fulfill -> inventory.fulfillOrder(fulfill);
            case RestockSale sale -> inventory.restock(sale);
        }
    }
}

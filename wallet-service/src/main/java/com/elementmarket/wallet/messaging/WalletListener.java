package com.elementmarket.wallet.messaging;

import com.elementmarket.wallet.application.WalletCommand;
import com.elementmarket.wallet.application.WalletCommand.ChargeOrder;
import com.elementmarket.wallet.application.WalletCommand.CreditAssets;
import com.elementmarket.wallet.application.WalletCommand.EraseAccount;
import com.elementmarket.wallet.application.WalletCommand.RefundOrder;
import com.elementmarket.wallet.application.WalletService;
import com.elementmarket.wallet.config.RabbitConfig;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.rabbit.annotation.RabbitListener;
import org.springframework.stereotype.Component;

/**
 * Inbound adapter for the order saga's wallet events and identity-service's account deletions: translates the
 * message and calls the one use case it asks for, which owns the transaction and the dedupe. An exception here is
 * retried and finally parked in wallet-service_failed; RabbitConfig says which ones are parked at once.
 */
@Component
public class WalletListener {

    private static final Logger log = LoggerFactory.getLogger(WalletListener.class);

    private final WalletMessageTranslator translator;
    private final WalletService wallets;

    public WalletListener(WalletMessageTranslator translator, WalletService wallets) {
        this.translator = translator;
        this.wallets = wallets;
    }

    @RabbitListener(queues = RabbitConfig.WALLET_QUEUE)
    public void onMessage(Message message) {
        translator.translate(message.getBody()).ifPresent(this::handle);
    }

    private void handle(WalletCommand command) {
        switch (command) {
            case ChargeOrder charge -> wallets.chargeOrder(charge);
            case RefundOrder refund -> wallets.refundOrder(refund);
            case CreditAssets credit -> creditAssets(credit);
            case EraseAccount erase -> eraseAccount(erase);
        }
    }

    private void creditAssets(CreditAssets credit) {
        if (wallets.creditAssets(credit)) {
            log.info("Assets credited order {} {}g {}",
                    credit.delivery().orderId(), credit.grams().value(), credit.symbol());
        } else {
            log.info("Nothing to credit for order {}: delivered before, or its account is gone",
                    credit.delivery().orderId());
        }
    }

    private void eraseAccount(EraseAccount erase) {
        int rows = wallets.eraseAccount(erase);
        if (rows > 0) {
            log.info("Erased {} wallet rows of a deleted account", rows);
        }
    }
}

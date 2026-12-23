package com.elementmarket.wallet.application;

import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.SaleOutcome;
import com.elementmarket.wallet.domain.UnitPrice;

/** How a sale at the desk ended. Only {@link Completed} changed anything. */
public sealed interface SellResult {

    /** Sold, now or by an earlier request with the same key; {@code balance} is the balance after answering. */
    record Completed(UnitPrice bid, Money proceeds, Money balance) implements SellResult {}

    /** The catalogue does not know the element, or has no price for it. */
    record PriceUnavailable() implements SellResult {}

    /** The catalogue or the compound service could not be asked; the same request can succeed in a moment. */
    record MarketUnavailable() implements SellResult {}

    /** The compound is unknown, or made of another element. */
    record UnknownProduct() implements SellResult {}

    /** The Idempotency-Key already belongs to a different sale, so this one was not made. */
    record KeyReused() implements SellResult {}

    /** The wallet said no. */
    record Refused(SaleOutcome.Refusal reason) implements SellResult {}
}

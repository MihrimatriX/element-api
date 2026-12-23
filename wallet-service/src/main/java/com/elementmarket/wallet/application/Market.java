package com.elementmarket.wallet.application;

import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.UnitPrice;

import java.math.BigDecimal;
import java.util.Optional;

/**
 * Port to the services that know prices and products. Its implementation goes over the network, so it is only
 * called while no transaction is open. Empty means the service answered and there is none; a service that could not
 * answer is a {@link MarketUnavailableException}.
 */
public interface Market {

    /** What the desk pays now for one gram of the plain element; empty when it is unknown or has no price. */
    Optional<UnitPrice> bidFor(Symbol symbol);

    /** The compound product under this slug; empty when it is unknown or not made of the element. */
    Optional<CompoundOffer> compound(Symbol symbol, String slug);

    /** A sellable compound: its canonical slug and how much a gram is worth relative to the plain element. */
    record CompoundOffer(String slug, BigDecimal priceMultiplier) {

        public CompoundOffer {
            if (priceMultiplier.signum() <= 0) {
                throw new IllegalArgumentException("price multiplier must be above zero: " + priceMultiplier);
            }
        }
    }
}

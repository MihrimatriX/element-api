package com.elementmarket.wallet.application;

import com.elementmarket.wallet.application.Market.CompoundOffer;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.LedgerEntry;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.SaleOutcome;
import com.elementmarket.wallet.domain.SaleOutcome.Refusal;
import com.elementmarket.wallet.domain.UnitPrice;
import com.elementmarket.wallet.domain.Wallet;
import org.springframework.transaction.support.TransactionOperations;

import java.math.BigDecimal;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Optional;

/**
 * Selling grams back to the desk. The price comes over the network, so it is fetched first; the sale itself is
 * one ACID transaction that locks the wallet, lets it decide, and writes the balance, the holding, the ledger
 * line and ElementSoldEvent together.
 */
public class DeskService {

    private static final CompoundOffer PLAIN_ELEMENT = new CompoundOffer(Holding.ELEMENTAL, BigDecimal.ONE);

    private final WalletRepository wallets;
    private final Outbox outbox;
    private final Market market;
    private final TransactionOperations tx;
    private final Money welcomeGrant;

    public DeskService(
            WalletRepository wallets, Outbox outbox, Market market, TransactionOperations tx, Money welcomeGrant) {
        this.wallets = wallets;
        this.outbox = outbox;
        this.market = market;
        this.tx = tx;
        this.welcomeGrant = welcomeGrant;
    }

    public SellResult sell(SellGrams request) {
        if (request.isKeyed()) {
            // Asked before the market: a client that retries a finished sale must hear so even if the catalogue
            // is down by now, or it would believe the sale never happened.
            Optional<SellResult> earlier = tx.execute(status -> earlierAnswer(request));
            if (earlier.isPresent()) {
                return earlier.get();
            }
        }
        try {
            return sellAtTheCurrentPrice(request);
        } catch (MarketUnavailableException away) {
            return new SellResult.MarketUnavailable();
        }
    }

    private SellResult sellAtTheCurrentPrice(SellGrams request) {
        Optional<UnitPrice> elementBid = market.bidFor(request.symbol());
        if (elementBid.isEmpty()) {
            return new SellResult.PriceUnavailable();
        }
        Optional<CompoundOffer> product = request.isPlainElement()
                ? Optional.of(PLAIN_ELEMENT)
                : market.compound(request.symbol(), request.compoundSlug());
        if (product.isEmpty()) {
            return new SellResult.UnknownProduct();
        }
        UnitPrice bid = elementBid.get().times(product.get().priceMultiplier());
        return tx.execute(status -> sellAt(bid, product.get().slug(), request));
    }

    private SellResult sellAt(UnitPrice bid, String slug, SellGrams request) {
        Wallet wallet = wallets.lockOrOpen(request.userId(), welcomeGrant);
        // Looked up again under the wallet lock, so of two simultaneous retries only one sells.
        Optional<SellResult> earlier = earlierAnswer(request);
        if (earlier.isPresent()) {
            return earlier.get();
        }
        Holding holding = wallets.lockHolding(request.userId(), request.symbol(), slug)
                .orElseGet(() -> Holding.empty(request.symbol(), slug, null));

        return switch (wallet.sell(holding, request.grams(), bid)) {
            case Refusal refusal -> new SellResult.Refused(refusal);
            case SaleOutcome.Sold(Money proceeds) -> {
                wallets.save(wallet);
                wallets.saveHolding(request.userId(), holding);
                wallets.record(request.ledgerId(), LedgerEntry.sell(
                        request.userId(), proceeds, request.symbol(), request.grams(), slug));
                outbox.add("ElementSoldEvent", elementSold(request));
                yield new SellResult.Completed(bid, proceeds, wallet.balance());
            }
        };
    }

    /** What a request with this key was answered before; empty for a new key or none. */
    private Optional<SellResult> earlierAnswer(SellGrams request) {
        if (!request.isKeyed()) {
            return Optional.empty();
        }
        return wallets.saleUnder(request.ledgerId()).map(sale -> {
            if (!request.isRepeatOf(sale)) {
                return new SellResult.KeyReused();
            }
            Money balance = wallets.view(request.userId()).orElseThrow().balance();
            return new SellResult.Completed(UnitPrice.paid(sale.proceeds(), sale.grams()), sale.proceeds(), balance);
        });
    }

    private static Map<String, Object> elementSold(SellGrams sale) {
        Map<String, Object> event = new LinkedHashMap<>();
        event.put("elementSymbol", sale.symbol().value());
        event.put("grams", sale.grams().value());
        event.put("customerId", sale.userId().toString());
        return event;
    }
}

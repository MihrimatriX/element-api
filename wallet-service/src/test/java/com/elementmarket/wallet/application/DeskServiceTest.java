package com.elementmarket.wallet.application;

import com.elementmarket.wallet.application.Market.CompoundOffer;
import com.elementmarket.wallet.application.SellResult.Completed;
import com.elementmarket.wallet.application.SellResult.KeyReused;
import com.elementmarket.wallet.application.SellResult.MarketUnavailable;
import com.elementmarket.wallet.application.SellResult.PriceUnavailable;
import com.elementmarket.wallet.application.SellResult.Refused;
import com.elementmarket.wallet.application.SellResult.UnknownProduct;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.SaleOutcome.Refusal;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.UnitPrice;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.transaction.TransactionStatus;
import org.springframework.transaction.support.SimpleTransactionStatus;
import org.springframework.transaction.support.TransactionCallback;
import org.springframework.transaction.support.TransactionOperations;

import java.math.BigDecimal;
import java.util.HashMap;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;

import static org.junit.jupiter.api.Assertions.*;

/** Pricing, retries and refusals of a desk sale, without a database or a network. */
class DeskServiceTest {

    private static final Symbol AU = Symbol.of("AU");
    private static final Symbol NA = Symbol.of("NA");
    private static final String SALT = "sodium-chloride";

    private final UUID user = UUID.randomUUID();
    private final InMemoryWallets wallets = new InMemoryWallets();
    private final QueuedEvents outbox = new QueuedEvents();
    private final TrackedTransactions tx = new TrackedTransactions();
    private final FakeMarket market = new FakeMarket();
    private final DeskService desk = new DeskService(wallets, outbox, market, tx, Money.of("100"));

    @BeforeEach
    void setUp() {
        wallets.open(user, "100");
        wallets.hold(user, AU, "elemental", new Holding(AU, "elemental", null, Grams.of("5"), Money.of("10")));
        wallets.hold(user, NA, SALT, new Holding(NA, SALT, "Salt", Grams.of("5"), Money.of("1")));
        market.bids.put(AU, UnitPrice.of("25"));
        market.bids.put(NA, UnitPrice.of("0.001"));
        market.compounds.put(SALT, new CompoundOffer(SALT, new BigDecimal("1.476")));
    }

    @Test
    void aSalePaysTheBidAndTellsInventory() {
        assertEquals(new Completed(UnitPrice.of("25"), Money.of("50"), Money.of("150")), sell(AU, "2", null, null));
        assertEquals(Grams.of("3"), wallets.holdings(user).getFirst().grams());
        assertEquals("ElementSoldEvent", outbox.only().type());
        assertEquals(Map.of("elementSymbol", "AU", "grams", Grams.of("2").value(), "customerId", user.toString()),
                outbox.only().payload());
    }

    @Test
    void aCompoundIsPricedByItsMultiplierWithoutRoundingInBetween() {
        // 0.001 x 1.476 = 0.001476 a gram; rounded to 0.0015 first, five grams would pay 0.0075.
        assertEquals(new Completed(UnitPrice.of("0.001476"), Money.of("0.0073"), Money.of("100.0073")),
                sell(NA, "5", SALT, null));
    }

    @Test
    void aSaleThatCannotBePricedOrMadeChangesNothing() {
        assertEquals(new PriceUnavailable(), sell(Symbol.of("FE"), "1", null, null));
        assertEquals(new UnknownProduct(), sell(AU, "1", "fools-gold", null));
        assertEquals(new Refused(Refusal.OVER_HOLDING), sell(AU, "5.0001", null, null));
        assertEquals(new Refused(Refusal.TOO_SMALL), sell(NA, "0.0001", SALT, null));
        market.bids.put(Symbol.of("AG"), UnitPrice.of("3"));
        assertEquals(new Refused(Refusal.NO_HOLDING), sell(Symbol.of("AG"), "1", null, null));

        assertEquals(Money.of("100"), wallets.balances.get(user));
        assertTrue(outbox.events.isEmpty());
        assertTrue(wallets.ledger.isEmpty());
    }

    @Test
    void aSaleWaitsForAMarketThatCannotAnswerInsteadOfCallingTheProductUnknown() {
        market.down = true;
        assertEquals(new MarketUnavailable(), sell(AU, "2", null, null));
        assertEquals(Money.of("100"), wallets.balances.get(user));
        assertTrue(outbox.events.isEmpty());
        assertTrue(wallets.ledger.isEmpty());
    }

    @Test
    void aRetryIsAnsweredWithTheFirstSaleEvenWhenTheCatalogueIsDownByThen() {
        UUID key = UUID.randomUUID();
        SellResult first = sell(AU, "2", null, key);
        market.down = true;
        assertEquals(first, sell(AU, "2", null, key));
        assertEquals(1, outbox.events.size(), "sold once");
    }

    @Test
    void aRetryReportsThePriceThatWasPaidNotTheOneOfTheMoment() {
        UUID key = UUID.randomUUID();
        sell(AU, "2", null, key);
        market.bids.put(AU, UnitPrice.of("90"));
        assertEquals(UnitPrice.of("25"), assertInstanceOf(Completed.class, sell(AU, "2", null, key)).bid());
    }

    @Test
    void oneKeyBelongsToOneSale() {
        UUID key = UUID.randomUUID();
        sell(AU, "2", null, key);
        assertEquals(new KeyReused(), sell(AU, "3", null, key), "other grams");
        assertEquals(new KeyReused(), sell(NA, "2", SALT, key), "another product");
        assertInstanceOf(Completed.class, sell(AU, "2", "elemental-au", key), "the same product, spelled out");
        assertEquals(Money.of("150"), wallets.balances.get(user));
    }

    @Test
    void theSameKeyOfAnotherAccountIsAnotherSale() {
        UUID key = UUID.randomUUID();
        sell(AU, "2", null, key);
        SellResult stranger = desk.sell(new SellGrams(UUID.randomUUID(), AU, Grams.of("2"), null, key));
        assertEquals(new Refused(Refusal.NO_HOLDING), stranger);
    }

    @Test
    void withoutAKeyARepeatIsASecondSale() {
        sell(AU, "2", null, null);
        sell(AU, "2", null, null);
        assertEquals(Money.of("200"), wallets.balances.get(user));
    }

    private SellResult sell(Symbol symbol, String grams, String slug, UUID key) {
        return desk.sell(new SellGrams(user, symbol, Grams.of(grams), slug, key));
    }

    /** Fails the test when it is called while a transaction is open: a lock must never wait for the network. */
    private final class FakeMarket implements Market {

        private final Map<Symbol, UnitPrice> bids = new HashMap<>();
        private final Map<String, CompoundOffer> compounds = new HashMap<>();
        private boolean down;

        @Override
        public Optional<UnitPrice> bidFor(Symbol symbol) {
            assertFalse(tx.open, "asked for a price inside a transaction");
            answerIfUp();
            return Optional.ofNullable(bids.get(symbol));
        }

        @Override
        public Optional<CompoundOffer> compound(Symbol symbol, String slug) {
            assertFalse(tx.open, "asked for a product inside a transaction");
            answerIfUp();
            return Optional.ofNullable(compounds.get(slug));
        }

        private void answerIfUp() {
            if (down) {
                throw new MarketUnavailableException("the catalogue is down", null);
            }
        }
    }

    private static final class TrackedTransactions implements TransactionOperations {

        private boolean open;

        @Override
        public <T> T execute(TransactionCallback<T> action) {
            open = true;
            try {
                TransactionStatus status = new SimpleTransactionStatus();
                return action.doInTransaction(status);
            } finally {
                open = false;
            }
        }
    }
}

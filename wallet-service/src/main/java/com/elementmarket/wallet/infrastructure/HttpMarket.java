package com.elementmarket.wallet.infrastructure;

import com.elementmarket.wallet.application.Market;
import com.elementmarket.wallet.application.MarketUnavailableException;
import com.elementmarket.wallet.config.WalletSettings;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.UnitPrice;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.HttpClientErrorException;
import org.springframework.web.client.RestClient;
import org.springframework.web.client.RestClientException;
import tools.jackson.databind.JsonNode;

import java.math.BigDecimal;
import java.util.Optional;

/**
 * Anti-corruption layer towards the catalogue (ticker) and the compound service: their JSON goes in, this
 * context's {@link UnitPrice} and {@link Market.CompoundOffer} come out. Only a 404 or an answer without a price
 * means "there is none"; anything else that is no answer is a {@link MarketUnavailableException}.
 */
@Component
public class HttpMarket implements Market {

    private static final Logger log = LoggerFactory.getLogger(HttpMarket.class);

    private final RestClient http;
    private final WalletSettings settings;

    // Boot's builder carries spring.http.clients.connect-timeout/read-timeout; RestClient.create() has none.
    public HttpMarket(WalletSettings settings, RestClient.Builder http) {
        this.settings = settings;
        this.http = http.build();
    }

    /** The ticker's bid, or its last price minus the configured spread when no bid is published. */
    @Override
    public Optional<UnitPrice> bidFor(Symbol symbol) {
        return get(settings.catalogUrl() + "/api/v1/elements/{symbol}/ticker", symbol.value())
                .flatMap(ticker -> positive(ticker, "bid", "Bid").map(UnitPrice::new)
                        .or(() -> positive(ticker, "last", "Last")
                                .map(last -> new UnitPrice(last).lessSpread(settings.spreadPct()))));
    }

    @Override
    public Optional<CompoundOffer> compound(Symbol symbol, String slug) {
        return get(settings.compoundUrl() + "/api/v1/compounds/{slug}", slug)
                .filter(compound -> isMadeOf(symbol, compound))
                .flatMap(compound -> positive(compound, "priceMult", "PriceMult")
                        .map(multiplier -> new CompoundOffer(text(compound, "slug", "Slug").orElse(slug), multiplier)));
    }

    /** Priced by the element's bid, so the compound has to say it is made of it; order-service asks the same. */
    private static boolean isMadeOf(Symbol symbol, JsonNode compound) {
        return text(compound, "elementSymbol", "ElementSymbol").filter(symbol.value()::equalsIgnoreCase).isPresent();
    }

    private Optional<JsonNode> get(String url, String variable) {
        try {
            return Optional.ofNullable(http.get().uri(url, variable).retrieve().body(JsonNode.class));
        } catch (HttpClientErrorException.NotFound unknown) {
            return Optional.empty();
        } catch (RestClientException e) {
            log.warn("No usable answer from {}: {}", url, e.toString());
            throw new MarketUnavailableException("no usable answer from " + url, e);
        }
    }

    /** Reads a number by its camelCase or PascalCase name; empty when it is missing, not a number or not above zero. */
    private static Optional<BigDecimal> positive(JsonNode node, String camelName, String pascalName) {
        JsonNode field = node.has(camelName) ? node.get(camelName) : node.path(pascalName);
        return field.isNumber() && field.decimalValue().signum() > 0
                ? Optional.of(field.decimalValue())
                : Optional.empty();
    }

    /** Reads text by its camelCase or PascalCase name; empty when neither holds any. */
    private static Optional<String> text(JsonNode node, String camelName, String pascalName) {
        JsonNode field = node.hasNonNull(camelName) ? node.get(camelName) : node.path(pascalName);
        return field.isString() && !field.stringValue().isEmpty() ? Optional.of(field.stringValue()) : Optional.empty();
    }
}

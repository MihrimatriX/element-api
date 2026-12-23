package com.elementmarket.wallet.infrastructure;

import com.elementmarket.wallet.application.Market.CompoundOffer;
import com.elementmarket.wallet.application.MarketUnavailableException;
import com.elementmarket.wallet.config.WalletSettings;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.UnitPrice;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.MethodSource;
import org.junit.jupiter.params.provider.ValueSource;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.http.converter.json.JacksonJsonHttpMessageConverter;
import org.springframework.test.web.client.MockRestServiceServer;
import org.springframework.test.web.client.ResponseCreator;
import org.springframework.web.client.RestClient;
import tools.jackson.databind.DeserializationFeature;
import tools.jackson.databind.json.JsonMapper;

import java.io.IOException;
import java.math.BigDecimal;
import java.util.Optional;
import java.util.stream.Stream;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.springframework.test.web.client.match.MockRestRequestMatchers.requestTo;
import static org.springframework.test.web.client.response.MockRestResponseCreators.withException;
import static org.springframework.test.web.client.response.MockRestResponseCreators.withResourceNotFound;
import static org.springframework.test.web.client.response.MockRestResponseCreators.withServerError;
import static org.springframework.test.web.client.response.MockRestResponseCreators.withStatus;
import static org.springframework.test.web.client.response.MockRestResponseCreators.withSuccess;

/** What this service understands of the catalogue's ticker and the compound service, and what it makes of silence. */
class HttpMarketTest {

    private static final Symbol FE = Symbol.of("FE");
    private static final String TICKER = "http://catalog/api/v1/elements/FE/ticker";
    private static final String RUST = "http://compound/api/v1/compounds/ferric-oxide";

    private final RestClient.Builder http = RestClient.builder().configureMessageConverters(converters ->
            converters.withJsonConverter(new JacksonJsonHttpMessageConverter(
                    JsonMapper.builder().enable(DeserializationFeature.USE_BIG_DECIMAL_FOR_FLOATS).build())));
    private final MockRestServiceServer peers = MockRestServiceServer.bindTo(http).build();
    private final HttpMarket market = new HttpMarket(
            new WalletSettings(new BigDecimal("50000"), new BigDecimal("10000"), "http://catalog", "http://compound",
                    new BigDecimal("0.008"), "key"),
            http);

    @Test
    void theDeskPaysTheBidDigitForDigit() {
        ticker("{\"last\":0.0017,\"bid\":0.00167634521,\"ask\":0.0018}");
        assertEquals(Optional.of(UnitPrice.of("0.00167634521")), market.bidFor(FE));
    }

    @ParameterizedTest
    @ValueSource(strings = {"{\"last\":0.0016}", "{\"last\":0.0016,\"bid\":null}", "{\"Last\":0.0016,\"Bid\":0}"})
    void withoutABidItIsTheLastPriceLessTheSpreadAndNotRounded(String ticker) {
        ticker(ticker);
        assertEquals(Optional.of(UnitPrice.of("0.0015872")), market.bidFor(FE));
    }

    @ParameterizedTest
    @ValueSource(strings = {"{}", "{\"last\":0,\"bid\":0}", "{\"last\":\"12\"}", "[]"})
    void aTickerWithoutAPriceIsNoPrice(String ticker) {
        ticker(ticker);
        assertEquals(Optional.empty(), market.bidFor(FE));
    }

    @Test
    void anUnknownElementHasNoPrice() {
        peers.expect(requestTo(TICKER)).andRespond(withResourceNotFound());
        assertEquals(Optional.empty(), market.bidFor(FE));
    }

    static Stream<ResponseCreator> silence() {
        return Stream.of(
                withServerError(),
                withStatus(HttpStatus.SERVICE_UNAVAILABLE),
                withStatus(HttpStatus.TOO_MANY_REQUESTS),
                withException(new IOException("connection refused")),
                withSuccess("not json", MediaType.APPLICATION_JSON));
    }

    /** The product may well exist, so "unknown" would be a lie and the caller has to be told to come back. */
    @ParameterizedTest
    @MethodSource("silence")
    void aPeerThatCannotAnswerIsNotTheSameAsNoSuchProduct(ResponseCreator silence) {
        peers.expect(requestTo(TICKER)).andRespond(silence);
        peers.expect(requestTo(RUST)).andRespond(silence);
        assertThrows(MarketUnavailableException.class, () -> market.bidFor(FE));
        assertThrows(MarketUnavailableException.class, () -> market.compound(FE, "ferric-oxide"));
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "{\"slug\":\"ferric-oxide\",\"elementSymbol\":\"Fe\",\"priceMult\":1.476}",
        "{\"Slug\":\"ferric-oxide\",\"ElementSymbol\":\"FE\",\"PriceMult\":1.476}",
        "{\"elementSymbol\":\"Fe\",\"priceMult\":1.476}"
    })
    void aCompoundOfTheElementCanBeSold(String compound) {
        compound(compound);
        assertEquals(Optional.of(new CompoundOffer("ferric-oxide", new BigDecimal("1.476"))),
                market.compound(FE, "ferric-oxide"));
    }

    @Test
    void theHoldingIsLookedUpUnderTheStoredSlugNotTheSpellingOfTheRequest() {
        peers.expect(requestTo("http://compound/api/v1/compounds/Ferric-Oxide"))
                .andRespond(withSuccess("{\"slug\":\"ferric-oxide\",\"elementSymbol\":\"Fe\",\"priceMult\":2}", MediaType.APPLICATION_JSON));
        assertEquals("ferric-oxide", market.compound(FE, "Ferric-Oxide").orElseThrow().slug());
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "{\"slug\":\"ferric-oxide\",\"elementSymbol\":\"Au\",\"priceMult\":1.5}",
        "{\"slug\":\"ferric-oxide\",\"priceMult\":1.5}",
        "{\"slug\":\"ferric-oxide\",\"elementSymbol\":\"Fe\"}",
        "{\"slug\":\"ferric-oxide\",\"elementSymbol\":\"Fe\",\"priceMult\":0}",
        "{\"slug\":\"ferric-oxide\",\"elementSymbol\":\"Fe\",\"priceMult\":-1}"
    })
    void aCompoundOfAnotherOrNoNamedElementOrWithoutAWorthCannot(String compound) {
        compound(compound);
        assertEquals(Optional.empty(), market.compound(FE, "ferric-oxide"));
    }

    @Test
    void anUnknownCompoundCannotBeSold() {
        peers.expect(requestTo(RUST)).andRespond(withResourceNotFound());
        assertEquals(Optional.empty(), market.compound(FE, "ferric-oxide"));
    }

    private void ticker(String json) {
        peers.expect(requestTo(TICKER)).andRespond(withSuccess(json, MediaType.APPLICATION_JSON));
    }

    private void compound(String json) {
        peers.expect(requestTo(RUST)).andRespond(withSuccess(json, MediaType.APPLICATION_JSON));
    }
}

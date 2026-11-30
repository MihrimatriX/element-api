package com.elementmarket.wallet.web;

import com.elementmarket.wallet.application.LedgerPage;
import com.elementmarket.wallet.application.LedgerPage.Cursor;
import com.elementmarket.wallet.application.LedgerPage.Line;
import com.elementmarket.wallet.application.WalletService;
import com.elementmarket.wallet.application.WalletService.SaleResult;
import com.elementmarket.wallet.config.RabbitConfig.WalletSettings;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.LedgerEntry.Kind;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.web.MarketClient.CompoundQuote;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.boot.webmvc.test.autoconfigure.WebMvcTest;
import org.springframework.context.annotation.Bean;
import org.springframework.http.MediaType;
import org.springframework.test.context.bean.override.mockito.MockitoBean;
import org.springframework.test.web.servlet.MockMvc;
import org.springframework.test.web.servlet.request.MockHttpServletRequestBuilder;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.List;
import java.util.Optional;
import java.util.UUID;

import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.nullValue;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.get;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.post;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.content;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.jsonPath;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.status;

/**
 * Errors leave this service as RFC 9457 problem+json, the shape the README promises for every service.
 * The web layer runs alone here: the wallet and the market client are mocks, so no database or broker is needed.
 */
@WebMvcTest(WalletController.class)
class WalletControllerTest {

    private static final String INTERNAL_KEY = "test-internal-key";
    private static final String USER_ID = "7b0d5a4e-2c1f-4e7a-9a53-0d6f0c1b2a3e";

    @Autowired
    private MockMvc mvc;

    @MockitoBean
    private WalletService wallets;

    @MockitoBean
    private MarketClient market;

    @Test
    void callWithoutTheInternalKeyIsAnUnauthorizedProblem() throws Exception {
        mvc.perform(get("/api/v1/me/wallet").header("X-User-Id", USER_ID))
                .andExpect(status().isUnauthorized())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.title").value("Unauthorized"))
                .andExpect(jsonPath("$.status").value(401))
                .andExpect(jsonPath("$.error").value("Unauthorized"));
    }

    @Test
    void sellWithoutGramsIsABadRequestProblemThatStillCarriesTheOldErrorMember() throws Exception {
        mvc.perform(sell("{\"symbol\":\"FE\"}"))
                .andExpect(status().isBadRequest())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.status").value(400))
                .andExpect(jsonPath("$.detail").value("symbol and grams are required."))
                .andExpect(jsonPath("$.error").value("symbol and grams are required."));
    }

    @Test
    void refusedSaleKeepsItsMachineReadableReason() throws Exception {
        when(market.resolveBid("FE")).thenReturn(Optional.of(new BigDecimal("12.5")));
        when(market.resolveCompound("FE", null)).thenReturn(Optional.of(new CompoundQuote(null, "Fe", "Demir", 1.0)));
        when(wallets.sell(any(), eq("FE"), any(), any(), any(), any()))
                .thenReturn(new SaleResult("no_holding", null, null));

        mvc.perform(sell("{\"symbol\":\"fe\",\"grams\":2}"))
                .andExpect(status().isBadRequest())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.detail").value("No holdings for this symbol."))
                .andExpect(jsonPath("$.error").value("No holdings for this symbol."))
                .andExpect(jsonPath("$.reason").value("no_holding"));
    }

    @Test
    void unreadableBodyIsAProblemToo() throws Exception {
        // application.yml turns spring.mvc.problemdetails on; without it this would be Boot's /error JSON.
        mvc.perform(sell("{not json"))
                .andExpect(status().isBadRequest())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.status").value(400));
    }

    @Test
    void ledgerAnswersSignedLinesNewestFirstAndTheCursorOfTheNextPage() throws Exception {
        UUID order = UUID.fromString("0a0a0a0a-1111-4222-8333-444444444444");
        Instant at = Instant.parse("2026-11-30T10:00:15.123456Z");
        Line sale = new Line(uuid(3), Kind.SELL, Money.of("7.25"), "NA", Grams.of("0.5"), null, "sodium-chloride", at);
        Line purchase = new Line(uuid(2), Kind.BUY, Money.of("12.5"), "FE", Grams.of("2"), order, "elemental", at.minusSeconds(60));
        Line grant = new Line(uuid(1), Kind.GRANT, Money.of("1000"), null, null, null, "elemental", at.minusSeconds(120));
        Cursor next = new Cursor(grant.createdAt(), grant.id());
        when(wallets.ledgerOf(UUID.fromString(USER_ID), null, 50))
                .thenReturn(new LedgerPage(List.of(sale, purchase, grant), next));

        mvc.perform(ledger(""))
                .andExpect(status().isOk())
                .andExpect(jsonPath("$.currency").value("KREDI"))
                .andExpect(jsonPath("$.nextCursor").value(next.encode()))
                .andExpect(jsonPath("$.entries", hasSize(3)))
                .andExpect(jsonPath("$.entries[0].id").value(uuid(3).toString()))
                .andExpect(jsonPath("$.entries[0].kind").value("sell"))
                .andExpect(jsonPath("$.entries[0].deltaElx").value(7.25))
                .andExpect(jsonPath("$.entries[0].symbol").value("NA"))
                .andExpect(jsonPath("$.entries[0].grams").value(0.5))
                .andExpect(jsonPath("$.entries[0].orderId").value(nullValue()))
                .andExpect(jsonPath("$.entries[0].compoundSlug").value("sodium-chloride"))
                .andExpect(jsonPath("$.entries[0].createdAt").value("2026-11-30T10:00:15.123456Z"))
                .andExpect(jsonPath("$.entries[1].kind").value("buy"))
                .andExpect(jsonPath("$.entries[1].deltaElx").value(-12.5))
                .andExpect(jsonPath("$.entries[1].orderId").value(order.toString()))
                // A purchase does not record its product, so the default slug of the column is not passed off as one.
                .andExpect(jsonPath("$.entries[1].compoundSlug").value(nullValue()))
                .andExpect(jsonPath("$.entries[2].kind").value("grant"))
                .andExpect(jsonPath("$.entries[2].deltaElx").value(1000.0))
                .andExpect(jsonPath("$.entries[2].symbol").value(nullValue()))
                .andExpect(jsonPath("$.entries[2].grams").value(nullValue()));
    }

    @Test
    void ledgerHandsLimitAndCursorToTheUseCaseAndEndsWithANullCursor() throws Exception {
        Cursor from = new Cursor(Instant.parse("2026-11-30T10:00:15.123456Z"), uuid(7));
        when(wallets.ledgerOf(UUID.fromString(USER_ID), from, 2)).thenReturn(new LedgerPage(List.of(), null));

        mvc.perform(ledger("?limit=2&cursor=" + from.encode()))
                .andExpect(status().isOk())
                .andExpect(jsonPath("$.entries", hasSize(0)))
                .andExpect(jsonPath("$.nextCursor").value(nullValue()));
    }

    @ParameterizedTest
    @ValueSource(strings = {"0", "101", "-1", "1.5", "many"})
    void ledgerRefusesALimitOutsideOneToAHundred(String limit) throws Exception {
        mvc.perform(ledger("?limit=" + limit))
                .andExpect(status().isBadRequest())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.detail").value("limit must be between 1 and 100."));
        verifyNoInteractions(wallets);
    }

    @Test
    void ledgerRefusesACursorItDidNotIssue() throws Exception {
        mvc.perform(ledger("?cursor=2026-11-30"))
                .andExpect(status().isBadRequest())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.detail").value("cursor is not valid."));
        verifyNoInteractions(wallets);
    }

    @Test
    void ledgerWithoutTheInternalKeyIsUnauthorized() throws Exception {
        mvc.perform(get("/api/v1/me/ledger").header("X-User-Id", USER_ID))
                .andExpect(status().isUnauthorized());
        verifyNoInteractions(wallets);
    }

    private static MockHttpServletRequestBuilder ledger(String query) {
        return get("/api/v1/me/ledger" + query)
                .header("INTERNAL_API_KEY", INTERNAL_KEY)
                .header("X-User-Id", USER_ID);
    }

    private static UUID uuid(int last) {
        return UUID.fromString("00000000-0000-4000-8000-00000000000" + last);
    }

    private static MockHttpServletRequestBuilder sell(String json) {
        return post("/api/v1/desk/sell")
                .header("INTERNAL_API_KEY", INTERNAL_KEY)
                .header("X-User-Id", USER_ID)
                .contentType(MediaType.APPLICATION_JSON)
                .content(json);
    }

    @TestConfiguration
    static class Settings {

        @Bean
        WalletSettings walletSettings() {
            return new WalletSettings(50_000, 10_000, "http://catalog.invalid", "http://compound.invalid", 0.008, INTERNAL_KEY);
        }
    }
}

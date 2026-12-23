package com.elementmarket.wallet.web;

import com.elementmarket.wallet.application.LedgerPage;
import com.elementmarket.wallet.application.LedgerPage.Cursor;
import com.elementmarket.wallet.application.LedgerPage.Line;
import com.elementmarket.wallet.application.WalletService;
import com.elementmarket.wallet.application.WalletRepository.WalletView;
import com.elementmarket.wallet.config.WalletSettings;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.LedgerEntry.Kind;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.Symbol;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.MethodSource;
import org.junit.jupiter.params.provider.ValueSource;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.boot.webmvc.test.autoconfigure.WebMvcTest;
import org.springframework.context.annotation.Bean;
import org.springframework.dao.QueryTimeoutException;
import org.springframework.http.MediaType;
import org.springframework.jdbc.CannotGetJdbcConnectionException;
import org.springframework.test.context.bean.override.mockito.MockitoBean;
import org.springframework.test.web.servlet.MockMvc;
import org.springframework.test.web.servlet.request.MockHttpServletRequestBuilder;
import org.springframework.transaction.CannotCreateTransactionException;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.List;
import java.util.UUID;
import java.util.stream.Stream;

import static org.hamcrest.Matchers.containsString;
import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.nullValue;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.get;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.content;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.header;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.jsonPath;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.status;

/**
 * Errors leave this service as RFC 9457 problem+json, the shape the README promises for every service.
 * The web layer runs alone here: the use case is a mock, so no database or broker is needed.
 */
@WebMvcTest(WalletController.class)
class WalletControllerTest {

    private static final String INTERNAL_KEY = "test-internal-key";
    private static final String USER_ID = "7b0d5a4e-2c1f-4e7a-9a53-0d6f0c1b2a3e";

    @Autowired
    private MockMvc mvc;

    @MockitoBean
    private WalletService wallets;

    @Test
    void callWithoutTheInternalKeyIsAnUnauthorizedProblem() throws Exception {
        mvc.perform(get("/api/v1/me/wallet").header("X-User-Id", USER_ID))
                .andExpect(status().isUnauthorized())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.title").value("Unauthorized"))
                .andExpect(jsonPath("$.status").value(401))
                .andExpect(jsonPath("$.error").value("Unauthorized"));
    }

    static Stream<Exception> outages() {
        return Stream.of(
                new CannotCreateTransactionException("Could not open JDBC Connection for transaction"),
                new CannotGetJdbcConnectionException("Failed to obtain JDBC Connection"),
                new QueryTimeoutException("too slow"));
    }

    /** Same answer as the other services: the request is fine, and it works again when the database does. */
    @ParameterizedTest
    @MethodSource("outages")
    void aDatabaseThatIsAwayIsA503ThatSaysWhenToComeBack(Exception outage) throws Exception {
        when(wallets.walletOf(UUID.fromString(USER_ID))).thenThrow(outage);

        mvc.perform(get("/api/v1/me/wallet").header("INTERNAL_API_KEY", INTERNAL_KEY).header("X-User-Id", USER_ID))
                .andExpect(status().isServiceUnavailable())
                .andExpect(header().string("Retry-After", "5"))
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.title").value("Service Unavailable"))
                .andExpect(jsonPath("$.detail").value("The data cannot be read or changed right now. Try again in a few seconds."));
    }

    @ParameterizedTest
    @ValueSource(strings = {"", "not-a-uuid", "7b0d5a4e2c1f4e7a9a530d6f0c1b2a3e", "1-1-1-1-1"})
    void aCallerTheGatewayDidNotNameProperlyIsUnauthorized(String userId) throws Exception {
        mvc.perform(get("/api/v1/me/wallet").header("INTERNAL_API_KEY", INTERNAL_KEY).header("X-User-Id", userId))
                .andExpect(status().isUnauthorized());
        verifyNoInteractions(wallets);
    }

    @Test
    void aWrongInternalKeyIsUnauthorized() throws Exception {
        mvc.perform(get("/api/v1/me/holdings").header("INTERNAL_API_KEY", INTERNAL_KEY + "x").header("X-User-Id", USER_ID))
                .andExpect(status().isUnauthorized());
        verifyNoInteractions(wallets);
    }

    @Test
    void theBalanceIsTheExactDecimalOfTheDatabase() throws Exception {
        // 17 digits: a double would answer 12345678901234.568.
        when(wallets.walletOf(UUID.fromString(USER_ID)))
                .thenReturn(new WalletView(Money.of("12345678901234.5678"), Instant.parse("2026-11-30T10:00:15Z")));

        mvc.perform(get("/api/v1/me/wallet").header("INTERNAL_API_KEY", INTERNAL_KEY).header("X-User-Id", USER_ID))
                .andExpect(status().isOk())
                .andExpect(content().string(containsString("\"balanceElx\":12345678901234.5678")))
                .andExpect(jsonPath("$.currency").value("KREDI"))
                .andExpect(jsonPath("$.updatedAt").value("2026-11-30T10:00:15Z"));
    }

    @Test
    void aHoldingWithoutALabelIsCalledByItsSymbol() throws Exception {
        when(wallets.holdingsOf(UUID.fromString(USER_ID))).thenReturn(List.of(
                new Holding(Symbol.of("AU"), "elemental", null, Grams.of("2"), Money.of("20.5"))));

        mvc.perform(get("/api/v1/me/holdings").header("INTERNAL_API_KEY", INTERNAL_KEY).header("X-User-Id", USER_ID))
                .andExpect(status().isOk())
                .andExpect(jsonPath("$[0].symbol").value("AU"))
                .andExpect(jsonPath("$[0].grams").value(2.0))
                .andExpect(jsonPath("$[0].avgCostElx").value(20.5))
                .andExpect(jsonPath("$[0].compoundSlug").value("elemental"))
                .andExpect(jsonPath("$[0].productLabel").value("AU"));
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

    @TestConfiguration
    static class Settings {

        @Bean
        WalletSettings walletSettings() {
            return new WalletSettings(
                    new BigDecimal("50000"), new BigDecimal("10000"), "http://catalog.invalid", "http://compound.invalid",
                    new BigDecimal("0.008"), INTERNAL_KEY);
        }
    }
}

package com.elementmarket.inventory.web;

import com.elementmarket.inventory.application.InventoryService;
import com.elementmarket.inventory.application.StockLevel;
import com.elementmarket.inventory.application.StockOverview;
import com.elementmarket.inventory.domain.Grams;
import com.elementmarket.inventory.domain.StockItem;
import com.elementmarket.inventory.domain.Symbol;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.MethodSource;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.webmvc.test.autoconfigure.WebMvcTest;
import org.springframework.dao.QueryTimeoutException;
import org.springframework.http.MediaType;
import org.springframework.jdbc.CannotGetJdbcConnectionException;
import org.springframework.test.context.bean.override.mockito.MockitoBean;
import org.springframework.test.web.servlet.MockMvc;
import org.springframework.transaction.CannotCreateTransactionException;

import java.util.List;
import java.util.stream.Stream;

import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.mockito.Mockito.when;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.get;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.post;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.content;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.header;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.jsonPath;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.status;

/**
 * Errors leave this service as RFC 9457 problem+json, the shape the README promises for every service, and the
 * whole-shelf read keeps exact decimals. The web layer runs alone here: no database, no broker.
 */
@WebMvcTest(StockController.class)
class StockControllerTest {

    @Autowired
    private MockMvc mvc;

    @MockitoBean
    private InventoryService inventory;

    @Test
    void invalidSymbolIsAProblemBodyThatStillCarriesTheOldErrorMember() throws Exception {
        mvc.perform(get("/api/v1/stock/hydrogen"))
                .andExpect(status().isBadRequest())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.title").value("Bad Request"))
                .andExpect(jsonPath("$.status").value(400))
                .andExpect(jsonPath("$.detail").value("Invalid symbol."))
                .andExpect(jsonPath("$.error").value("Invalid symbol."));
    }

    @Test
    void theWholeShelfListsStoredSymbolsWithVersionsAndTheDefaultForTheRest() throws Exception {
        when(inventory.allStock()).thenReturn(new StockOverview(Grams.of("100000"), List.of(
                new StockLevel("AU", Grams.of("99990.5"), Grams.of("12.25"), 7))));

        String body = mvc.perform(get("/api/v1/stock"))
                .andExpect(status().isOk())
                .andExpect(jsonPath("$.items.length()").value(1))
                .andExpect(jsonPath("$.items[0].symbol").value("AU"))
                .andExpect(jsonPath("$.items[0].version").value(7))
                .andReturn().getResponse().getContentAsString();

        // Exact decimals with their four places, not doubles: readers copy these into NUMERIC columns.
        assertTrue(body.contains("\"defaultStockGrams\":100000.0000"), body);
        assertTrue(body.contains("\"stockGrams\":99990.5000"), body);
        assertTrue(body.contains("\"reservedGrams\":12.2500"), body);
        assertTrue(body.contains("\"availableGrams\":99978.2500"), body);
    }

    @Test
    void oneSymbolIsFoundInEitherCaseAndAnswersExactDecimals() throws Exception {
        when(inventory.stockOf(Symbol.of("AU")))
                .thenReturn(new StockItem(Symbol.of("AU"), Grams.of("12345678901234.5678"), Grams.of("0.25")));

        String body = mvc.perform(get("/api/v1/stock/au"))
                .andExpect(status().isOk())
                .andExpect(jsonPath("$.symbol").value("AU"))
                .andExpect(jsonPath("$.reservedGrams").value(0.25))
                .andReturn().getResponse().getContentAsString();

        // 18 digits: a double would answer 12345678901234.568.
        assertTrue(body.contains("\"stockGrams\":12345678901234.5678"), body);
        assertTrue(body.contains("\"availableGrams\":12345678901234.3178"), body);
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
        when(inventory.stockOf(Symbol.of("AU"))).thenThrow(outage);

        mvc.perform(get("/api/v1/stock/AU"))
                .andExpect(status().isServiceUnavailable())
                .andExpect(header().string("Retry-After", "5"))
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.title").value("Service Unavailable"))
                .andExpect(jsonPath("$.detail").value("The data cannot be read or changed right now. Try again in a few seconds."));
    }

    @Test
    void clientThatAsksForPlainJsonStillGetsTheProblemMediaType() throws Exception {
        mvc.perform(get("/api/v1/stock/hydrogen").accept(MediaType.APPLICATION_JSON))
                .andExpect(status().isBadRequest())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.error").value("Invalid symbol."));
    }

    @Test
    void errorsRaisedByTheFrameworkUseTheSameShape() throws Exception {
        // application.yml turns spring.mvc.problemdetails on; without it this would be Boot's /error JSON.
        mvc.perform(post("/api/v1/stock/H"))
                .andExpect(status().isMethodNotAllowed())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.status").value(405));
        mvc.perform(get("/api/v1/no-such-path"))
                .andExpect(status().isNotFound())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.status").value(404));
    }
}

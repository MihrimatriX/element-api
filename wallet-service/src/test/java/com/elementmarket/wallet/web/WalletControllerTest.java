package com.elementmarket.wallet.web;

import com.elementmarket.wallet.application.WalletService;
import com.elementmarket.wallet.application.WalletService.SaleResult;
import com.elementmarket.wallet.config.RabbitConfig.WalletSettings;
import com.elementmarket.wallet.web.MarketClient.CompoundQuote;
import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.TestConfiguration;
import org.springframework.boot.webmvc.test.autoconfigure.WebMvcTest;
import org.springframework.context.annotation.Bean;
import org.springframework.http.MediaType;
import org.springframework.test.context.bean.override.mockito.MockitoBean;
import org.springframework.test.web.servlet.MockMvc;
import org.springframework.test.web.servlet.request.MockHttpServletRequestBuilder;

import java.math.BigDecimal;
import java.util.Optional;

import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.eq;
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

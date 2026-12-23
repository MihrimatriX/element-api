package com.elementmarket.wallet.web;

import com.elementmarket.wallet.application.DeskService;
import com.elementmarket.wallet.application.SellGrams;
import com.elementmarket.wallet.application.SellResult;
import com.elementmarket.wallet.application.SellResult.Completed;
import com.elementmarket.wallet.application.SellResult.KeyReused;
import com.elementmarket.wallet.application.SellResult.MarketUnavailable;
import com.elementmarket.wallet.application.SellResult.PriceUnavailable;
import com.elementmarket.wallet.application.SellResult.Refused;
import com.elementmarket.wallet.application.SellResult.UnknownProduct;
import com.elementmarket.wallet.config.WalletSettings;
import com.elementmarket.wallet.domain.Grams;
import com.elementmarket.wallet.domain.Money;
import com.elementmarket.wallet.domain.SaleOutcome.Refusal;
import com.elementmarket.wallet.domain.Symbol;
import com.elementmarket.wallet.domain.UnitPrice;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.Arguments;
import org.junit.jupiter.params.provider.MethodSource;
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
import java.util.UUID;
import java.util.stream.Stream;

import static org.mockito.ArgumentMatchers.any;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.post;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.content;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.header;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.jsonPath;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.status;

/** The HTTP contract of a desk sale: what is accepted, and how each result of the use case is worded. */
@WebMvcTest(DeskController.class)
class DeskControllerTest {

    private static final String INTERNAL_KEY = "test-internal-key";
    private static final String USER_ID = "7b0d5a4e-2c1f-4e7a-9a53-0d6f0c1b2a3e";
    private static final Symbol FE = Symbol.of("FE");

    @Autowired
    private MockMvc mvc;

    @MockitoBean
    private DeskService desk;

    @Test
    void aSaleAnswersWithThePriceTheProceedsAndTheNewBalance() throws Exception {
        UUID key = UUID.randomUUID();
        SellGrams request = new SellGrams(UUID.fromString(USER_ID), FE, Grams.of("1.5"), "ferric-oxide", key);
        when(desk.sell(request)).thenReturn(new Completed(UnitPrice.of("0.00167"), Money.of("0.0025"), Money.of("100.0025")));

        mvc.perform(sell("{\"symbol\":\"fe\",\"grams\":1.5,\"compoundSlug\":\"ferric-oxide\"}")
                        .header("Idempotency-Key", " " + key + " "))
                .andExpect(status().isOk())
                .andExpect(jsonPath("$.symbol").value("FE"))
                .andExpect(jsonPath("$.grams").value(1.5))
                .andExpect(jsonPath("$.bid").value(0.0017))
                .andExpect(jsonPath("$.proceedsElx").value(0.0025))
                .andExpect(jsonPath("$.balanceElx").value(100.0025))
                .andExpect(jsonPath("$.currency").value("KREDI"));
    }

    @Test
    void aBlankSlugAndABlankKeyMeanNone() throws Exception {
        SellGrams plain = new SellGrams(UUID.fromString(USER_ID), FE, Grams.of("2"), null, null);
        when(desk.sell(any())).thenReturn(new PriceUnavailable());

        mvc.perform(sell("{\"symbol\":\"Fe\",\"grams\":2,\"compoundSlug\":\" \"}").header("Idempotency-Key", " "));

        verify(desk).sell(plain);
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "{}",
        "{\"symbol\":\"FE\"}",
        "{\"grams\":2}",
        "{\"symbol\":\"FE\",\"grams\":\"2\"}",
        "{\"symbol\":\"FE1\",\"grams\":2}",
        "{\"symbol\":\"IRON\",\"grams\":2}",
        "{\"symbol\":\"FE\",\"grams\":0.00009}",
        "{\"symbol\":\"FE\",\"grams\":1000000.0001}",
        "{\"symbol\":\"FE\",\"grams\":-1}",
        "{\"symbol\":\"FE\",\"grams\":1e999999999}",
        "{\"symbol\":\"FE\",\"grams\":2,\"compoundSlug\":\"../elements\"}"
    })
    void whatIsNotASaleIsABadRequestProblemThatStillCarriesTheOldErrorMember(String body) throws Exception {
        mvc.perform(sell(body))
                .andExpect(status().isBadRequest())
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.status").value(400))
                .andExpect(jsonPath("$.detail").value("symbol and grams are required."))
                .andExpect(jsonPath("$.error").value("symbol and grams are required."));
        verifyNoInteractions(desk);
    }

    @ParameterizedTest
    @ValueSource(strings = {"0.0001", "1000000"})
    void theLimitsThemselvesAreAccepted(String grams) throws Exception {
        when(desk.sell(any())).thenReturn(new Completed(UnitPrice.of("1"), Money.of(grams), Money.of(grams)));
        mvc.perform(sell("{\"symbol\":\"FE\",\"grams\":" + grams + "}")).andExpect(status().isOk());
    }

    @Test
    void aKeyThatIsNoUuidIsRefused() throws Exception {
        mvc.perform(sell("{\"symbol\":\"FE\",\"grams\":2}").header("Idempotency-Key", "again"))
                .andExpect(status().isBadRequest())
                .andExpect(jsonPath("$.detail").value("Idempotency-Key must be a UUID."));
        verifyNoInteractions(desk);
    }

    static Stream<Arguments> answersThatAreNoSale() {
        return Stream.of(
                Arguments.of(new PriceUnavailable(), 400, "Could not determine bid for 'FE'.", null),
                Arguments.of(new UnknownProduct(), 400, "Unknown product.", null),
                Arguments.of(new KeyReused(), 409, "Idempotency-Key was already used for a different sale.", null),
                Arguments.of(new Refused(Refusal.TOO_SMALL), 400, "Sale amount is too small.", null),
                Arguments.of(new Refused(Refusal.NO_HOLDING), 400, "No holdings for this symbol.", "no_holding"),
                Arguments.of(new Refused(Refusal.OVER_HOLDING), 400, "Insufficient holdings.", "over_holding"));
    }

    @ParameterizedTest
    @MethodSource("answersThatAreNoSale")
    void everyOtherAnswerIsAProblemWithItsSentenceAndReason(SellResult result, int status, String sentence, String reason)
            throws Exception {
        when(desk.sell(any())).thenReturn(result);

        var answer = mvc.perform(sell("{\"symbol\":\"fe\",\"grams\":2}"))
                .andExpect(status().is(status))
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.status").value(status))
                .andExpect(jsonPath("$.detail").value(sentence))
                .andExpect(jsonPath("$.error").value(sentence));
        if (reason == null) {
            answer.andExpect(jsonPath("$.reason").doesNotExist());
        } else {
            answer.andExpect(jsonPath("$.reason").value(reason));
        }
    }

    @Test
    void whenThePriceCannotBeAskedTheCallerIsToldToComeBack() throws Exception {
        when(desk.sell(any())).thenReturn(new MarketUnavailable());

        mvc.perform(sell("{\"symbol\":\"fe\",\"grams\":2}"))
                .andExpect(status().isServiceUnavailable())
                .andExpect(header().string("Retry-After", "5"))
                .andExpect(header().string("Cache-Control", "no-store"))
                .andExpect(content().contentTypeCompatibleWith(MediaType.APPLICATION_PROBLEM_JSON))
                .andExpect(jsonPath("$.detail").value("The price cannot be asked right now. Try again in a few seconds."))
                .andExpect(jsonPath("$.error").value("The price cannot be asked right now. Try again in a few seconds."));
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
    void aSaleWithoutTheInternalKeyIsUnauthorized() throws Exception {
        mvc.perform(post("/api/v1/desk/sell").header("X-User-Id", USER_ID)
                        .contentType(MediaType.APPLICATION_JSON).content("{\"symbol\":\"FE\",\"grams\":2}"))
                .andExpect(status().isUnauthorized());
        verifyNoInteractions(desk);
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
            return new WalletSettings(
                    new BigDecimal("50000"), new BigDecimal("10000"), "http://catalog.invalid", "http://compound.invalid",
                    new BigDecimal("0.008"), INTERNAL_KEY);
        }
    }
}

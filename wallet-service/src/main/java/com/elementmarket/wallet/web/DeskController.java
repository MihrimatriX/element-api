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
import com.elementmarket.wallet.domain.SaleOutcome;
import com.elementmarket.wallet.domain.Symbol;
import org.springframework.http.HttpStatus;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestHeader;
import org.springframework.web.bind.annotation.RestController;

import java.math.BigDecimal;
import java.util.Map;
import java.util.UUID;
import java.util.regex.Pattern;

/**
 * Selling grams back to the desk over HTTP. Reached through the gateway, see {@link GatewayAuth}. This adapter
 * identifies the caller, checks the input and words the answer; {@link DeskService} prices and sells.
 */
@RestController
public class DeskController {

    private static final Pattern SYMBOL_PATTERN = Pattern.compile("(?i)^[a-z]{1,3}$");
    /** The slug goes into the compound-service URL path: same shape order-service accepts, no '/', '.' or '%'. */
    private static final Pattern COMPOUND_SLUG_PATTERN = Pattern.compile("(?i)^[a-z0-9-]{1,64}$");
    private static final BigDecimal MIN_SELL_GRAMS = new BigDecimal("0.0001");
    private static final BigDecimal MAX_SELL_GRAMS = new BigDecimal("1000000");

    private final DeskService desk;
    private final GatewayAuth auth;

    public DeskController(DeskService desk, WalletSettings settings) {
        this.desk = desk;
        this.auth = new GatewayAuth(settings.internalApiKey());
    }

    /**
     * Sells grams at the current bid (times the compound multiplier). An optional Idempotency-Key header (a UUID)
     * makes a retried request return the first sale instead of selling again; the same key with another sale is
     * a conflict.
     */
    @PostMapping("/api/v1/desk/sell")
    public Map<String, Object> sell(
            @RequestHeader(value = "INTERNAL_API_KEY", required = false) String key,
            @RequestHeader(value = "X-User-Id", required = false) String userId,
            @RequestHeader(value = "Idempotency-Key", required = false) String idempotencyKey,
            @RequestBody Map<String, Object> body) {
        SellGrams request = read(auth.callerOf(key, userId), saleKey(idempotencyKey), body);
        return answer(request, desk.sell(request));
    }

    private static UUID saleKey(String header) {
        if (header == null || header.isBlank()) {
            return null;
        }
        try {
            return UUID.fromString(header.trim());
        } catch (IllegalArgumentException notAUuid) {
            throw Problem.badRequest("Idempotency-Key must be a UUID.");
        }
    }

    private static SellGrams read(UUID caller, UUID saleKey, Map<String, Object> body) {
        // A blank slug means the plain element, same as a missing one.
        String slug = body.get("compoundSlug") instanceof String text && !text.isBlank() ? text : null;
        if (body.get("symbol") instanceof String symbol && SYMBOL_PATTERN.matcher(symbol).matches()
                && body.get("grams") instanceof Number number
                && (slug == null || COMPOUND_SLUG_PATTERN.matcher(slug).matches())) {
            // Jackson hands over a BigDecimal or an integer (use-big-decimal-for-floats), so the text is exact.
            BigDecimal grams = new BigDecimal(number.toString());
            if (grams.compareTo(MIN_SELL_GRAMS) >= 0 && grams.compareTo(MAX_SELL_GRAMS) <= 0) {
                return new SellGrams(caller, Symbol.of(symbol), Grams.of(grams), slug, saleKey);
            }
        }
        throw Problem.badRequest("symbol and grams are required.");
    }

    private static Map<String, Object> answer(SellGrams request, SellResult result) {
        return switch (result) {
            case Completed sale -> Map.of(
                    "symbol", request.symbol().value(),
                    "grams", request.grams().value(),
                    "bid", sale.bid().rounded().amount(),
                    "proceedsElx", sale.proceeds().amount(),
                    "balanceElx", sale.balance().amount(),
                    "currency", WalletController.CURRENCY);
            case PriceUnavailable() ->
                    throw Problem.badRequest("Could not determine bid for '" + request.symbol() + "'.");
            case MarketUnavailable() ->
                    throw Problem.comeBack("The price cannot be asked right now. Try again in a few seconds.");
            case UnknownProduct() -> throw Problem.badRequest("Unknown product.");
            case KeyReused() ->
                    throw new Problem(HttpStatus.CONFLICT, "Idempotency-Key was already used for a different sale.");
            case Refused(SaleOutcome.Refusal reason) -> throw refusal(reason);
        };
    }

    private static Problem refusal(SaleOutcome.Refusal reason) {
        return switch (reason) {
            case TOO_SMALL -> Problem.badRequest("Sale amount is too small.");
            case NO_HOLDING -> Problem.badRequest("No holdings for this symbol.").withReason("no_holding");
            case OVER_HOLDING -> Problem.badRequest("Insufficient holdings.").withReason("over_holding");
        };
    }
}

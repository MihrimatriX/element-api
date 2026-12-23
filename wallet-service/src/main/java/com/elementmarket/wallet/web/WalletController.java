package com.elementmarket.wallet.web;

import com.elementmarket.wallet.application.LedgerPage;
import com.elementmarket.wallet.application.WalletRepository.WalletView;
import com.elementmarket.wallet.application.WalletService;
import com.elementmarket.wallet.config.WalletSettings;
import com.elementmarket.wallet.domain.Holding;
import com.elementmarket.wallet.domain.LedgerEntry;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RequestHeader;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

/**
 * What users read about their own account: balance, holdings and ledger. Reached through the gateway, see
 * {@link GatewayAuth}. This adapter identifies the caller, checks the input and shapes JSON;
 * {@link WalletService} does the work.
 */
@RestController
public class WalletController {

    static final String CURRENCY = "KREDI";
    private static final int LEDGER_DEFAULT_LIMIT = 50;
    private static final int LEDGER_MAX_LIMIT = 100;

    private final WalletService wallets;
    private final GatewayAuth auth;

    public WalletController(WalletService wallets, WalletSettings settings) {
        this.wallets = wallets;
        this.auth = new GatewayAuth(settings.internalApiKey());
    }

    /** Returns the caller's KREDI balance, creating the wallet with the welcome grant on first call. */
    @GetMapping("/api/v1/me/wallet")
    public Map<String, Object> wallet(
            @RequestHeader(value = "INTERNAL_API_KEY", required = false) String key,
            @RequestHeader(value = "X-User-Id", required = false) String userId) {
        WalletView wallet = wallets.walletOf(auth.callerOf(key, userId));
        return Map.of(
                "balanceElx", wallet.balance().amount(),
                "currency", CURRENCY,
                "updatedAt", wallet.updatedAt().toString());
    }

    /** Lists the grams the caller owns per element/compound with their average cost. */
    @GetMapping("/api/v1/me/holdings")
    public List<Map<String, Object>> holdings(
            @RequestHeader(value = "INTERNAL_API_KEY", required = false) String key,
            @RequestHeader(value = "X-User-Id", required = false) String userId) {
        return wallets.holdingsOf(auth.callerOf(key, userId)).stream().map(WalletController::toHoldingJson).toList();
    }

    /**
     * Lists the caller's KREDI movements newest first: the welcome grant, purchases, refunds and desk sales.
     * Pages by cursor: {@code nextCursor} of one answer is the {@code cursor} of the next request, and it is
     * null on the last page. Reads only, so it does not open a wallet for a user who has none yet.
     */
    @GetMapping("/api/v1/me/ledger")
    public Map<String, Object> ledger(
            @RequestHeader(value = "INTERNAL_API_KEY", required = false) String key,
            @RequestHeader(value = "X-User-Id", required = false) String userId,
            @RequestParam(value = "limit", required = false) String limitText,
            @RequestParam(value = "cursor", required = false) String cursorText) {
        UUID caller = auth.callerOf(key, userId);
        LedgerPage page = wallets.ledgerOf(caller, cursor(cursorText), limit(limitText));
        Map<String, Object> body = new LinkedHashMap<>();
        body.put("entries", page.lines().stream().map(WalletController::toLedgerJson).toList());
        body.put("nextCursor", page.next() == null ? null : page.next().encode());
        body.put("currency", CURRENCY);
        return body;
    }

    private static int limit(String text) {
        if (text == null || text.isBlank()) {
            return LEDGER_DEFAULT_LIMIT;
        }
        int limit;
        try {
            limit = Integer.parseInt(text.trim());
        } catch (NumberFormatException notANumber) {
            limit = 0;
        }
        if (limit < 1 || limit > LEDGER_MAX_LIMIT) {
            throw Problem.badRequest("limit must be between 1 and " + LEDGER_MAX_LIMIT + ".");
        }
        return limit;
    }

    private static LedgerPage.Cursor cursor(String text) {
        if (text == null || text.isBlank()) {
            return null;
        }
        return LedgerPage.Cursor.parse(text.trim()).orElseThrow(() -> Problem.badRequest("cursor is not valid."));
    }

    /** Maps a holding to the wire shape; the product label falls back to the symbol. */
    private static Map<String, Object> toHoldingJson(Holding holding) {
        String symbol = holding.symbol().value();
        Map<String, Object> json = new LinkedHashMap<>();
        json.put("symbol", symbol);
        json.put("grams", holding.grams().value());
        json.put("avgCostElx", holding.averageCost().amount());
        json.put("compoundSlug", holding.compoundSlug());
        json.put("productLabel", holding.productLabel() != null ? holding.productLabel() : symbol);
        return json;
    }

    /**
     * Maps a ledger line to the wire shape. {@code deltaElx} is signed (a purchase is negative), so a client
     * can add the lines up without knowing the kinds. Members a kind does not have are null.
     */
    private static Map<String, Object> toLedgerJson(LedgerPage.Line line) {
        Map<String, Object> json = new LinkedHashMap<>();
        json.put("id", line.id().toString());
        json.put("kind", line.kind().column());
        json.put("deltaElx", line.delta());
        json.put("symbol", line.symbol());
        json.put("grams", line.grams() == null ? null : line.grams().value());
        json.put("orderId", line.orderId() == null ? null : line.orderId().toString());
        // Only a desk sale records which product it was; a purchase stores the element and names its order.
        json.put("compoundSlug", line.kind() == LedgerEntry.Kind.SELL ? line.compoundSlug() : null);
        json.put("createdAt", line.createdAt().toString());
        return json;
    }
}

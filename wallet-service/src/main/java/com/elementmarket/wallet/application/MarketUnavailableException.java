package com.elementmarket.wallet.application;

/**
 * The service that knows the price or the product could not answer: it is down, too slow, overloaded or talks
 * nonsense. The product may well exist, so the caller has to come back instead of being told it is unknown.
 */
public class MarketUnavailableException extends RuntimeException {

    public MarketUnavailableException(String message, Throwable cause) {
        super(message, cause);
    }
}

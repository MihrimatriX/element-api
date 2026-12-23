package com.elementmarket.inventory.domain;

/**
 * What is asked contradicts what is stored, and will tomorrow as well. RabbitConfig therefore parks such an event
 * at once: retried, it would hold up the events of every other customer and be refused again. An answer that can
 * change, or a bug, throws something else and keeps its retries.
 */
public class PermanentRefusalException extends RuntimeException {

    public PermanentRefusalException(String message) {
        super(message);
    }

    public PermanentRefusalException(String message, Throwable cause) {
        super(message, cause);
    }
}

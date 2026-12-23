package com.elementmarket.inventory.messaging;

/**
 * An event meant for this service that cannot be turned into a command. Trying again cannot help, so
 * RabbitConfig excludes it from the retries and the delivery is parked in the failed queue at once.
 */
public class MalformedMessageException extends RuntimeException {

    public MalformedMessageException(String message) {
        super(message);
    }

    public MalformedMessageException(String message, Throwable cause) {
        super(message, cause);
    }
}

package com.elementmarket.inventory.messaging;

import tools.jackson.databind.JsonNode;
import tools.jackson.databind.ObjectMapper;
import tools.jackson.databind.node.ObjectNode;

import java.math.BigDecimal;
import java.util.List;
import java.util.Map;
import java.util.UUID;

/**
 * Minimal MassTransit envelope helpers so this Java service can talk to the .NET and Node services on RabbitMQ.
 * Broken JSON leaves the readers as Jackson's unchecked exception.
 * Reads accept both camelCase and PascalCase field names because publishers differ in casing.
 */
public final class MassTransitMessage {

    /** Content type MassTransit uses for its JSON envelope. */
    public static final String CONTENT_TYPE = "application/vnd.masstransit+json";

    private static final String EVENTS_NAMESPACE = "Element.Shared.Events:";
    private static final String URN_PREFIX = "urn:message:" + EVENTS_NAMESPACE;

    private MassTransitMessage() {}

    /** Returns the short event type name (e.g. "OrderSubmittedEvent") from the envelope, or null if absent. */
    public static String typeOf(byte[] body, ObjectMapper mapper) {
        JsonNode root = mapper.readTree(body);
        JsonNode messageTypes = root.get("messageType");
        if (messageTypes == null || !messageTypes.isArray() || messageTypes.isEmpty()) {
            return null;
        }
        String urn = messageTypes.get(0).asText();
        int lastColon = urn.lastIndexOf(':');
        if (lastColon < 0) {
            return urn;
        }
        return urn.substring(lastColon + 1);
    }

    /** Returns the "message" payload, or the whole document when it was sent without an envelope. */
    public static JsonNode messageOf(byte[] body, ObjectMapper mapper) {
        JsonNode root = mapper.readTree(body);
        if (root.has("message")) {
            return root.get("message");
        }
        return root;
    }

    /** Returns the envelope's messageId, or null when the publisher did not set one. */
    public static String messageIdOf(byte[] body, ObjectMapper mapper) {
        JsonNode root = mapper.readTree(body);
        JsonNode messageId = root.get("messageId");
        if (messageId == null || messageId.isNull()) {
            return null;
        }
        return messageId.asText();
    }

    /** Reads a text field by its camelCase or PascalCase name; null when neither is present. */
    public static String text(JsonNode message, String camelName, String pascalName) {
        JsonNode field = findField(message, camelName, pascalName);
        if (field == null) {
            return null;
        }
        return field.asText();
    }

    /**
     * Reads a decimal field without passing through double (needs the mapper's USE_BIG_DECIMAL_FOR_FLOATS). A number
     * written as text counts too, because that is how MassTransit writes a C# decimal. 0 when neither name is
     * present; anything else throws, so that an amount nobody can read never passes for no amount.
     */
    public static BigDecimal decimal(JsonNode message, String camelName, String pascalName) {
        JsonNode field = findField(message, camelName, pascalName);
        if (field == null) {
            return BigDecimal.ZERO;
        }
        if (field.isNumber()) {
            return field.decimalValue();
        }
        try {
            return new BigDecimal(field.isString() ? field.stringValue() : "");
        } catch (NumberFormatException notANumber) {
            throw new MalformedMessageException(camelName + " is not a number", notANumber);
        }
    }

    /**
     * Wraps a payload in a MassTransit envelope. The outbox passes its row id as messageId, so a re-sent row
     * carries the same id and consumers can drop the duplicate.
     */
    public static byte[] publishBody(ObjectMapper mapper, String typeName, ObjectNode payload, UUID messageId) {
        ObjectNode envelope = mapper.createObjectNode();
        envelope.put("messageId", messageId.toString());
        envelope.put("conversationId", UUID.randomUUID().toString());
        envelope.set("messageType", mapper.valueToTree(List.of(URN_PREFIX + typeName)));
        envelope.set("message", payload);
        return mapper.writeValueAsBytes(envelope);
    }

    /** AMQP headers MassTransit consumers expect next to the body. */
    public static Map<String, Object> headers(String typeName) {
        return Map.of(
                "MT-Message-Type", URN_PREFIX + typeName,
                "Content-Type", CONTENT_TYPE);
    }

    /** Name of the fanout exchange MassTransit uses for the given event type. */
    public static String exchange(String typeName) {
        return EVENTS_NAMESPACE + typeName;
    }

    /** Returns the first non-null field among the camelCase and PascalCase names, or null. */
    private static JsonNode findField(JsonNode message, String camelName, String pascalName) {
        JsonNode camelField = message.get(camelName);
        if (camelField != null && !camelField.isNull()) {
            return camelField;
        }
        JsonNode pascalField = message.get(pascalName);
        if (pascalField != null && !pascalField.isNull()) {
            return pascalField;
        }
        return null;
    }
}

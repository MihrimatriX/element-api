package com.elementmarket.wallet.application;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/** The outbox port as a list. */
class QueuedEvents implements Outbox {

    record Event(String type, Map<String, Object> payload) {}

    final List<Event> events = new ArrayList<>();

    @Override
    public void add(String eventType, Map<String, Object> payload) {
        events.add(new Event(eventType, payload));
    }

    List<String> types() {
        return events.stream().map(Event::type).toList();
    }

    Event only() {
        if (events.size() != 1) {
            throw new AssertionError("expected one event but got " + events);
        }
        return events.getFirst();
    }
}

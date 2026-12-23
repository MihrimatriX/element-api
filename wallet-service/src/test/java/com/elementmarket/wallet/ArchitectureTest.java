package com.elementmarket.wallet;

import org.junit.jupiter.api.DynamicTest;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.TestFactory;

import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.Map;
import java.util.function.Predicate;
import java.util.regex.Pattern;
import java.util.stream.Stream;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;

/**
 * The dependency rule of the service, read from the import lines of the source: domain knows nobody, application
 * knows the domain and its own ports, and the adapters around them do not know each other.
 */
class ArchitectureTest {

    private static final String BASE = "com.elementmarket.wallet.";
    private static final Path SOURCES = Path.of("src/main/java/com/elementmarket/wallet");
    private static final Pattern IMPORT = Pattern.compile("^import (?:static )?([\\w.]+);", Pattern.MULTILINE);
    /** Arithmetic on decimals; reading a sign or comparing is not. */
    private static final Pattern ARITHMETIC =
            Pattern.compile("RoundingMode|MathContext|\\.(multiply|divide|subtract|setScale|doubleValue)\\(");

    /** Per package: what it may import besides the JDK. */
    private static final Map<String, List<String>> ALLOWED = Map.of(
            "domain", List.of(BASE + "domain."),
            "application", List.of(
                    BASE + "domain.", BASE + "application.",
                    // The one framework type of the use cases: it marks where a transaction begins and ends.
                    "org.springframework.transaction.support.TransactionOperations"),
            "web", List.of(
                    BASE + "domain.", BASE + "application.", BASE + "config.", "org.springframework.web.",
                    "org.springframework.http.",
                    // HealthController pings its two dependencies; there is no use case in that.
                    "org.springframework.jdbc.core.JdbcTemplate", "org.springframework.amqp.rabbit.connection."),
            "messaging", List.of(
                    BASE + "domain.", BASE + "application.", BASE + "config.RabbitConfig", "org.springframework.amqp.",
                    "org.springframework.stereotype.", "org.slf4j.", "tools.jackson."),
            "infrastructure", List.of(
                    BASE + "domain.", BASE + "application.", BASE + "config.WalletSettings",
                    BASE + "messaging.MassTransitMessage", "org.springframework.", "org.slf4j.", "tools.jackson."));

    @TestFactory
    Stream<DynamicTest> eachPackageImportsOnlyWhatItMay() {
        return ALLOWED.entrySet().stream().map(rule -> DynamicTest.dynamicTest(rule.getKey(), () -> {
            Predicate<String> forbidden = name ->
                    !name.startsWith("java.") && rule.getValue().stream().noneMatch(name::startsWith);
            List<String> violations = sources(rule.getKey())
                    .flatMap(file -> importsOf(file).filter(forbidden).map(name -> file.getFileName() + " -> " + name))
                    .toList();
            assertEquals(List.of(), violations);
        }));
    }

    @Test
    void amountsAreOnlyCalculatedInTheDomain() {
        List<String> violations = Stream.of("application", "web", "messaging", "infrastructure", "config")
                .flatMap(ArchitectureTest::sources)
                .filter(file -> ARITHMETIC.matcher(read(file)).find())
                .map(file -> file.getFileName().toString())
                .toList();
        assertEquals(List.of(), violations, "one rounding rule, in one place");
    }

    @Test
    void onlyTheHealthPageOfTheWebLayerTouchesTheDatabaseDirectly() {
        List<String> direct = sources("web")
                .filter(file -> read(file).contains("JdbcTemplate"))
                .map(file -> file.getFileName().toString())
                .toList();
        assertEquals(List.of("HealthController.java"), direct);
    }

    private static Stream<Path> sources(String packageName) {
        try (Stream<Path> files = Files.walk(SOURCES.resolve(packageName))) {
            List<Path> java = files.filter(file -> file.toString().endsWith(".java")).toList();
            assertFalse(java.isEmpty(), "no sources in " + packageName + "; the rule would hold for nothing");
            return java.stream();
        } catch (IOException e) {
            throw new UncheckedIOException(e);
        }
    }

    private static Stream<String> importsOf(Path file) {
        return IMPORT.matcher(read(file)).results().map(match -> match.group(1));
    }

    private static String read(Path file) {
        try {
            return Files.readString(file);
        } catch (IOException e) {
            throw new UncheckedIOException(e);
        }
    }
}

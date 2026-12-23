using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Element.Shared.Events;
using FluentAssertions;
using MassTransit;
using MassTransit.Serialization;

namespace Element.Services.UnitTests.Shared;

/// <summary>
/// The published language of the platform (shared-lib/Events). The records are compiled into the .NET services
/// only; order-service (Node), wallet and inventory (Java) repeat the names as text. A rename would compile
/// everywhere and lose messages at runtime, so it has to fail here first.
/// </summary>
public class EventContractTests
{
    private const string Namespace = "Element.Shared.Events";

    /// <summary>Every event and every field, as they are on the wire. Add at the end of an event, nullable; never rename or remove.</summary>
    private const string Contract = """
        AssetsCreditedEvent(OrderId Guid, CustomerId Guid, ElementSymbol String, Quantity Decimal, TotalPrice Decimal, CompoundSlug String, ProductLabel String?)
        ElementPriceItem(Symbol String, Price Decimal)
        ElementPricesChangedEvent(ChangedAt DateTime, Prices ElementPriceItem[])
        ElementSoldEvent(ElementSymbol String, Grams Decimal, CustomerId Guid)
        OrderCompletedEvent(OrderId Guid, ElementSymbol String, Quantity Decimal)
        OrderStockReleaseEvent(OrderId Guid, ElementSymbol String, Quantity Decimal)
        OrderSubmittedEvent(OrderId Guid, CustomerId Guid, ElementSymbol String, Quantity Decimal, TotalPrice Decimal)
        PaymentFailedEvent(OrderId Guid, Reason String)
        PaymentProcessedEvent(OrderId Guid)
        PaymentRefundRequestedEvent(OrderId Guid, CustomerId Guid, ElementSymbol String?, Quantity Decimal?)
        PaymentRequestedEvent(OrderId Guid, CustomerId Guid, Amount Decimal, ElementSymbol String, Quantity Decimal)
        ShipmentDispatchedEvent(OrderId Guid, TrackingNumber String)
        ShipmentFailedEvent(OrderId Guid, Reason String)
        ShipmentRequestedEvent(OrderId Guid, CustomerId String, ElementSymbol String, Quantity Decimal)
        StockLevelItem(Symbol String, StockGrams Decimal, ReservedGrams Decimal, Version Int64)
        StockLevelsChangedEvent(Items StockLevelItem[])
        StockReservationFailedEvent(OrderId Guid, Reason String)
        StockReservedEvent(OrderId Guid)
        UpdateOrderStatusEvent(OrderId Guid, Status String, ErrorMessage String?, TrackingNumber String?, CustomerId Guid?)
        UserDeletedEvent(UserId Guid, DeletedAt DateTime)
        """;

    private static readonly Dictionary<string, Type> Events = typeof(OrderSubmittedEvent).Assembly.GetTypes()
        .Where(type => type.Namespace == Namespace && type.IsPublic)
        .ToDictionary(type => type.Name);

    [Fact]
    public void EveryEvent_KeepsItsNameAndFields()
    {
        var actual = Events.Values.OrderBy(type => type.Name, StringComparer.Ordinal).Select(type =>
            $"{type.Name}({string.Join(", ", type.GetProperties().Select(field => $"{field.Name} {Describe(field)}"))})");

        string.Join('\n', actual).Should().Be(Contract.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AnEvent_TravelsUnderTheUrnTheOtherLanguagesWrite()
    {
        foreach (var type in Events.Values)
            MessageUrn.ForType(type).ToString().Should().Be($"urn:message:{Namespace}:{type.Name}");
    }

    [Fact]
    public void DotNet_WritesCamelCase_AndDecimalsAsText_ButReadsNumbersToo()
    {
        var options = new JsonSerializerOptions(SystemTextJsonMessageSerializer.Options) { WriteIndented = false };
        var prices = new ElementPricesChangedEvent(new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc), [new ElementPriceItem("Fe", 12.5m)]);

        JsonSerializer.Serialize(prices, options).Should().Be(
            """{"changedAt":"2026-09-01T12:00:00Z","prices":[{"symbol":"Fe","price":"12.5"}]}""");
        // What Node and Java write: a JSON number.
        JsonSerializer.Deserialize<ElementPriceItem>("""{"symbol":"Fe","price":12.5}""", options)
            .Should().Be(new ElementPriceItem("Fe", 12.5m));
    }

    [Fact]
    public void NoJavaService_ConsumesADecimalThatDotNetWrote()
    {
        // MassTransit writes a decimal as text ("12.5") and the Java readers take only JSON numbers: they would
        // read zero grams without an error. Every event with a decimal that they read comes from Node or Java
        // today. A .NET publisher of such an event needs a Java reader that accepts text first.
        string[] publishedByDotNet = ["ElementPricesChangedEvent", "ShipmentDispatchedEvent", "ShipmentFailedEvent", "UserDeletedEvent"];
        var readByJava = new[] { "wallet-service/src/main/java", "inventory-service/src/main/java" }
            .SelectMany(folder => SourcesIn(folder)).SelectMany(source => Regex.Matches(source.Text, "case \"(\\w+Event)\"").Select(match => match.Groups[1].Value));

        readByJava.Intersect(publishedByDotNet).Should().Equal("UserDeletedEvent");
        Events["UserDeletedEvent"].GetProperties().Should().NotContain(field => field.PropertyType == typeof(decimal));
    }

    [Theory]
    [InlineData("order-service/src")]
    [InlineData("wallet-service/src/main/java")]
    [InlineData("inventory-service/src/main/java")]
    public void AnotherLanguage_NamesOnlyEventsThatExist(string folder)
    {
        var sources = SourcesIn(folder);

        sources.SelectMany(source => EventsNamedIn(source.Text)).Distinct().Should().NotBeEmpty().And.BeSubsetOf(Events.Keys);
        // The prefix every service puts in front of the name, for the exchange and for the URN.
        sources.SelectMany(source => Regex.Matches(source.Text, "= \"(Element\\.[^\"]*)\";").Select(match => match.Groups[1].Value))
            .Distinct().Should().Equal($"{Namespace}:");
    }

    [Theory]
    [InlineData("wallet-service/src/main/java")]
    [InlineData("inventory-service/src/main/java")]
    public void Java_ReadsAndWritesTheFieldsOfTheEventsItNames(string folder)
    {
        // A reader names a field twice, (event, "orderId", "OrderId"), and answers to events by name in a switch.
        var readers = SourcesIn(folder).Where(source => source.Text.Contains("case \"")).Select(source => (source.Name, source.Text,
            Pairs: Regex.Matches(source.Text, """
                "([a-z]\w*)", "([A-Z]\w*)"
                """.Trim()))).Where(source => source.Pairs.Count > 0).ToList();
        readers.Should().NotBeEmpty();
        foreach (var (name, text, pairs) in readers)
        {
            pairs.Select(pair => pair.Groups[2].Value).Should().BeSubsetOf(FieldsOf(EventsNamedIn(text)), name);
            pairs.Should().OnlyContain(pair => pair.Groups[1].Value == Wire(pair.Groups[2].Value), name);
        }

        // A writer puts the fields into a map and hands it to the outbox under the event's name.
        var writers = SourcesIn(folder).Where(source => source.Text.Contains("outbox.add(")).ToList();
        writers.Should().NotBeEmpty();
        foreach (var (name, text) in writers)
        {
            var events = EventsNamedIn(text).ToList();
            var written = Regex.Matches(text, """
                (?:\.put\(|Map\.of\(|toString\(\), )"([a-z]\w*)",
                """.Trim()).Select(match => match.Groups[1].Value).ToList();
            written.Should().BeSubsetOf(FieldsOf(events).Select(Wire), name);
            FieldsOf(events, requiredOnly: true).Select(Wire).Should().BeSubsetOf(written, name);
        }
    }

    [Fact]
    public void Node_PublishesTheFieldsOfTheRecords()
    {
        var (_, text) = SourcesIn("order-service/src").Single(source => source.Name == "integrationEvents.ts");
        var purchase = TypeScriptFields(Regex.Match(text, @"interface Purchase \{(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value);
        var published = Regex.Match(text, @"interface PublishedEvents \{(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value;
        // "  OrderSubmittedEvent: Purchase & { totalPrice: number };", also over several lines.
        var members = Regex.Matches(published, @"^  (\w+Event): (.*?)(?=^  \w+Event: |\z)", RegexOptions.Singleline | RegexOptions.Multiline);

        purchase.Should().NotBeEmpty();
        members.Should().HaveCountGreaterThan(5);
        foreach (Match member in members)
        {
            var (name, shape) = (member.Groups[1].Value, member.Groups[2].Value);
            var omitted = Regex.Match(shape, "Omit<Purchase, \"(\\w+)\">").Groups[1].Value;
            var fields = TypeScriptFields(Regex.Match(shape, @"\{(.*)\}", RegexOptions.Singleline).Groups[1].Value)
                .Concat(shape.Contains("Purchase") ? purchase.Where(field => field != omitted) : []).ToList();

            fields.Should().BeSubsetOf(FieldsOf([name]).Select(Wire), name);
            FieldsOf([name], requiredOnly: true).Select(Wire).Should().BeSubsetOf(fields, name);
        }
    }

    private static string Describe(PropertyInfo field)
    {
        var type = field.PropertyType;
        if (Nullable.GetUnderlyingType(type) is { } value)
            return $"{value.Name}?";
        if (type.IsGenericType)
            return $"{type.GetGenericArguments()[0].Name}[]";
        return IsRequired(field) ? type.Name : $"{type.Name}?";
    }

    private static bool IsRequired(PropertyInfo field) =>
        new NullabilityInfoContext().Create(field).ReadState == NullabilityState.NotNull;

    /// <summary>The fields of these events, with those of the items inside them.</summary>
    private static IEnumerable<string> FieldsOf(IEnumerable<string> events, bool requiredOnly = false) => events
        .SelectMany(name => Events[name].GetProperties())
        .SelectMany(field => field.PropertyType is { IsGenericType: true } list && list.GetGenericArguments()[0].Namespace == Namespace
            ? list.GetGenericArguments()[0].GetProperties().Prepend(field)
            : [field])
        .Where(field => !requiredOnly || IsRequired(field))
        .Select(field => field.Name).Distinct();

    private static string Wire(string field) => JsonNamingPolicy.CamelCase.ConvertName(field);

    private static IEnumerable<string> EventsNamedIn(string text) =>
        Regex.Matches(text, "\"([A-Z]\\w*Event)\"").Select(match => match.Groups[1].Value).Distinct();

    private static List<string> TypeScriptFields(string body) =>
        Regex.Matches(body, @"(\w+)\??:").Select(match => match.Groups[1].Value).ToList();

    /// <summary>The production sources of another service, read from the repository this test was compiled in.</summary>
    private static List<(string Name, string Text)> SourcesIn(string folder, [CallerFilePath] string thisFile = "")
    {
        var repository = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", ".."));
        return Directory.EnumerateFiles(Path.Combine(repository, folder), "*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".java") || (file.EndsWith(".ts") && !file.EndsWith(".test.ts")))
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file).ReplaceLineEndings("\n")))
            .ToList();
    }
}

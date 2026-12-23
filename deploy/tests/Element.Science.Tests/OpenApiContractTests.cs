using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Element.Science.Catalog;
using Element.Science.Http;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Science.Tests;

/// <summary>
/// Fails when web-app/public/openapi.json and the running service disagree: routes, parameters, statuses, headers, media types
/// and bodies. Bodies are checked in both directions, so a field that is missing from the document fails as well.
/// </summary>
public sealed class OpenApiContractTests : IClassFixture<OpenApiContractTests.UnlimitedHost>
{
    private readonly UnlimitedHost _host;
    private readonly HttpClient _client;
    private readonly JsonObject _document;

    public OpenApiContractTests(UnlimitedHost host)
    {
        _host = host;
        _client = host.CreateClient();
        _document = JsonNode.Parse(host.Services.GetRequiredService<ScienceData>().OpenApi)!.AsObject();
    }

    [Fact]
    public void Every_v2_route_is_documented_and_every_documented_path_exists()
    {
        var routes = _host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(endpoint => "/" + endpoint.RoutePattern.RawText!.TrimStart('/'))
            .Where(route => route == "/api/v2" || route.StartsWith("/api/v2/", StringComparison.Ordinal))
            .Distinct();

        routes.Should().BeEquivalentTo(_document["paths"]!.AsObject().Select(path => path.Key));
    }

    [Fact]
    public void Property_keys_ranges_and_closed_value_lists_match_the_code()
    {
        var data = _host.Services.GetRequiredService<ScienceData>();
        var elementKeys = data.Elements.Properties.Select(property => property.Key).ToArray();
        var compoundKeys = data.Compounds.Properties.Select(property => property.Key).ToArray();

        Enum("schemas", "ElementProperty").Should().BeEquivalentTo(elementKeys);
        Enum("schemas", "CompoundProperty").Should().BeEquivalentTo(compoundKeys);
        foreach (var (path, keys) in new[]
        {
            ("/api/v2/elements", elementKeys),
            ("/api/v2/elements/random", elementKeys),
            ("/api/v2/compounds", compoundKeys),
            ("/api/v2/compounds/random", compoundKeys),
            ("/api/v2/elements/{identifier}/compounds", compoundKeys),
        })
        {
            var ranges = Parameters(path)
                .Select(parameter => parameter["name"]!.GetValue<string>())
                .Where(name => name.EndsWith("_min", StringComparison.Ordinal) || name.EndsWith("_max", StringComparison.Ordinal));
            ranges.Should().BeEquivalentTo(keys.SelectMany(key => new[] { key + "_min", key + "_max" }), because: path);
        }

        Strings(Parameter("/api/v2/properties/{key}", "group_by")["schema"]!["enum"]).Should().BeEquivalentTo(Classification.Dimensions);
        Strings(Parameter("/api/v2/elements", "state")["schema"]!["items"]!["enum"]).Should().BeEquivalentTo(Classification.States);
        Parameters("/api/v2/elements").Select(parameter => parameter["name"]!.GetValue<string>()).Should().Contain(Classification.Dimensions);
    }

    [Fact]
    public async Task Every_documented_operation_answers_its_own_examples()
    {
        var drift = new List<string>();
        foreach (var path in _document["paths"]!.AsObject().Select(path => path.Key))
        {
            var ok = Response(path, 200)!;
            var required = Parameters(path).Where(parameter => parameter["required"]?.GetValue<bool>() == true).ToArray();
            var optional = Parameters(path).Where(parameter => parameter["in"]!.GetValue<string>() == "query" && parameter["example"] != null).Except(required);

            // The bare request, then every optional parameter with its example, one at a time.
            var urls = optional.Select(parameter => Url(path, [.. required, parameter])).Prepend(Url(path, required));
            var seenMediaTypes = new HashSet<string>();
            foreach (var url in urls)
            {
                using var response = await _client.GetAsync(url);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    drift.Add($"{url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
                    continue;
                }

                var mediaType = response.Content.Headers.ContentType!.MediaType!;
                seenMediaTypes.Add(mediaType);
                CheckHeaders(ok, response, url, drift);
                if (ok["content"]![mediaType] is not { } content)
                    drift.Add($"{url} answered undocumented {mediaType}");
                else if (mediaType == "application/json")
                    Check(JsonNode.Parse(await response.Content.ReadAsStringAsync()), content["schema"]!.AsObject(), url, drift);
            }

            var documentedMediaTypes = ok["content"]!.AsObject().Select(content => content.Key);
            drift.AddRange(documentedMediaTypes.Except(seenMediaTypes).Select(mediaType => $"{path} never answered {mediaType}"));
            await CheckHeadAndCaching(path, Url(path, required), drift);
        }

        ShouldBeEmpty(drift);
    }

    [Fact]
    public async Task Csv_is_answered_exactly_where_the_document_offers_it()
    {
        var drift = new List<string>();
        foreach (var path in _document["paths"]!.AsObject().Select(path => path.Key))
        {
            var url = Url(path, Parameters(path).Where(parameter => parameter["required"]?.GetValue<bool>() == true));
            using var response = await _client.GetAsync(url + (url.Contains('?') ? "&" : "?") + "format=csv");
            var isOffered = Parameters(path).Any(parameter => parameter["name"]!.GetValue<string>() == "format");
            if (response.StatusCode != (isOffered ? HttpStatusCode.OK : HttpStatusCode.BadRequest))
                drift.Add($"{path} {(isOffered ? "offers" : "does not offer")} format=csv but answered {(int)response.StatusCode}");
        }

        ShouldBeEmpty(drift);
    }

    [Theory]
    [InlineData("/api/v2/elements?view=full&pageSize=250", "/api/v2/elements")]
    [InlineData("/api/v2/compounds?view=full&pageSize=250", "/api/v2/compounds")]
    public async Task Every_full_record_matches_the_documented_schema(string url, string path)
    {
        var drift = new List<string>();
        var body = JsonNode.Parse(await _client.GetStringAsync(url))!;

        Check(body, Response(path, 200)!["content"]!["application/json"]!["schema"]!.AsObject(), path, drift);

        body["results"]!.AsArray().Count.Should().Be(body["info"]!["count"]!.GetValue<int>());
        ShouldBeEmpty(drift);
    }

    [Theory]
    [InlineData("/api/v2/elements?fields=not_a_field", "/api/v2/elements", 400)]
    [InlineData("/api/v2/elements?weight_min=1", "/api/v2/elements", 400)]
    [InlineData("/api/v2/elements?pageSize=251", "/api/v2/elements", 400)]
    [InlineData("/api/v2/elements?contains=fe", "/api/v2/elements", 400)]
    [InlineData("/api/v2/elements/fe?view=everything", "/api/v2/elements/{identifier}", 400)]
    [InlineData("/api/v2/elements/xx", "/api/v2/elements/{identifier}", 404)]
    [InlineData("/api/v2/elements/xx/neighbors", "/api/v2/elements/{identifier}/neighbors", 404)]
    [InlineData("/api/v2/elements/fe/compounds?sort=weight", "/api/v2/elements/{identifier}/compounds", 400)]
    [InlineData("/api/v2/elements/xx/compounds", "/api/v2/elements/{identifier}/compounds", 404)]
    [InlineData("/api/v2/elements/random?state=plasma", "/api/v2/elements/random", 400)]
    [InlineData("/api/v2/elements/random?density_min=1000", "/api/v2/elements/random", 404)]
    [InlineData("/api/v2/elements/compare", "/api/v2/elements/compare", 400)]
    [InlineData("/api/v2/elements/compare?ids=fe", "/api/v2/elements/compare", 400)]
    [InlineData("/api/v2/compounds?block=d", "/api/v2/compounds", 400)]
    [InlineData("/api/v2/compounds/xx", "/api/v2/compounds/{identifier}", 404)]
    [InlineData("/api/v2/compounds/h2o?include=nope", "/api/v2/compounds/{identifier}", 400)]
    [InlineData("/api/v2/compounds/random?contains=zz", "/api/v2/compounds/random", 400)]
    [InlineData("/api/v2/compounds/random?made_of=he", "/api/v2/compounds/random", 404)]
    [InlineData("/api/v2/search", "/api/v2/search", 400)]
    [InlineData("/api/v2/search?q=fe&limit=51", "/api/v2/search", 400)]
    [InlineData("/api/v2/properties/density?group_by=colour", "/api/v2/properties/{key}", 400)]
    [InlineData("/api/v2/properties/colour", "/api/v2/properties/{key}", 404)]
    [InlineData("/api/v2/tools/molar-mass", "/api/v2/tools/molar-mass", 400)]
    [InlineData("/api/v2/tools/molar-mass?formula=Xx2", "/api/v2/tools/molar-mass", 400)]
    [InlineData("/api/v2/tools/molar-mass?formula=H2O&mass_g=1&moles=1", "/api/v2/tools/molar-mass", 400)]
    [InlineData("/api/v2/tools/balance?equation=Fe", "/api/v2/tools/balance", 400)]
    [InlineData("/api/v2/tools/balance?equation=H2O->CO2", "/api/v2/tools/balance", 422)]
    [InlineData("/api/v2/tools/balance?equation=H2O2%2BKMnO4->MnO2%2BKOH%2BO2%2BH2O", "/api/v2/tools/balance", 422)]
    public async Task Failures_use_the_documented_status_and_problem_body(string url, string path, int status)
    {
        using var response = await _client.GetAsync(url);

        ((int)response.StatusCode).Should().Be(status, because: await response.Content.ReadAsStringAsync());
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var documented = Response(path, status);
        documented.Should().NotBeNull("{0} must be documented for {1}", status, path);

        var drift = new List<string>();
        CheckHeaders(documented!, response, url, drift);
        var mediaType = response.Content.Headers.ContentType!.MediaType!;
        Check(JsonNode.Parse(await response.Content.ReadAsStringAsync()), documented!["content"]![mediaType]!["schema"]!.AsObject(), url, drift);
        ShouldBeEmpty(drift);
    }

    [Fact]
    public async Task A_full_service_answers_as_every_path_documents()
    {
        const string url = "/api/v2/compounds?view=full&pageSize=250";
        using var full = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new ServiceCapacity { AnswerBytes = 0 })));

        using var response = await full.CreateClient().GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var drift = _document["paths"]!.AsObject().Where(path => Response(path.Key, 503) == null).Select(path => $"{path.Key} has no 503").ToList();
        ShouldBeEmpty(drift);
        var documented = Response("/api/v2/compounds", 503)!;
        CheckHeaders(documented, response, url, drift);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var content = documented["content"]!["application/problem+json"]!;
        Check(problem, content["schema"]!.AsObject(), url, drift);
        ShouldBeEmpty(drift);
        foreach (var field in new[] { "title", "detail" })
            content["example"]![field]!.GetValue<string>().Should().Be(problem[field]!.GetValue<string>());
    }

    [Fact]
    public void Response_examples_in_the_document_match_their_own_schema()
    {
        var drift = new List<string>();
        foreach (var path in _document["paths"]!.AsObject().Select(path => path.Key))
        {
            foreach (var status in Get(path)["responses"]!.AsObject().Select(response => int.Parse(response.Key)))
            {
                foreach (var (mediaType, content) in Response(path, status)!["content"]?.AsObject() ?? [])
                {
                    if (mediaType.EndsWith("json", StringComparison.Ordinal) && content!["example"] is { } example)
                        Check(example, content["schema"]!.AsObject(), $"example of {path} {status}", drift);
                }
            }
        }

        ShouldBeEmpty(drift);
    }

    // HEAD works everywhere (the in-memory server keeps the body that Kestrel drops, so only the status counts here).
    // A cacheable answer revalidates; the others (random) must say no-store and have no tag.
    private async Task CheckHeadAndCaching(string path, string url, List<string> drift)
    {
        using var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        if (head.StatusCode != HttpStatusCode.OK)
            drift.Add($"HEAD {url} answered {(int)head.StatusCode}");

        if (Response(path, 304) == null)
        {
            if (head.Headers.ETag != null || head.Headers.CacheControl?.NoStore != true)
                drift.Add($"{url} is documented without 304 but can be cached");
            return;
        }

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (head.Headers.ETag is { } tag)
            request.Headers.IfNoneMatch.Add(tag);
        using var revalidated = await _client.SendAsync(request);
        if (revalidated.StatusCode != HttpStatusCode.NotModified)
            drift.Add($"{url} answered {(int)revalidated.StatusCode} to its own ETag");
    }

    private void CheckHeaders(JsonObject documented, HttpResponseMessage response, string url, List<string> drift)
    {
        foreach (var (name, header) in documented["headers"]!.AsObject())
        {
            if (Resolve(header!)["required"]?.GetValue<bool>() == true && !response.Headers.Contains(name))
                drift.Add($"{url} has no {name} header");
        }
    }

    /// <summary>
    /// Checks a value against the subset of OpenAPI 3.0 schemas the document uses. An object with listed properties is closed:
    /// a key the document does not mention is drift.
    /// </summary>
    private void Check(JsonNode? value, JsonObject unresolved, string at, List<string> drift)
    {
        var schema = Resolve(unresolved);
        if (value is null)
        {
            if (schema["nullable"]?.GetValue<bool>() != true)
                drift.Add($"{at} is null");
            return;
        }

        foreach (var part in schema["allOf"]?.AsArray() ?? [])
            Check(value, part!.AsObject(), at, drift);
        if (schema["oneOf"] is JsonArray choices && choices.Count(choice => Accepts(value, choice!.AsObject(), at)) != 1)
            drift.Add($"{at} does not match exactly one alternative");
        if (schema["enum"] is JsonArray allowed && !Strings(allowed).Contains(value.ToString()))
            drift.Add($"{at} has undocumented value {value}");

        var kind = value.GetValueKind();
        var isDocumentedType = schema["type"]?.GetValue<string>() switch
        {
            null => true,
            "object" => kind == JsonValueKind.Object,
            "array" => kind == JsonValueKind.Array,
            "string" => kind == JsonValueKind.String,
            "boolean" => kind is JsonValueKind.True or JsonValueKind.False,
            "integer" => kind == JsonValueKind.Number && double.IsInteger(value.GetValue<double>()),
            _ => kind == JsonValueKind.Number,
        };
        if (!isDocumentedType)
        {
            drift.Add($"{at} is {kind}, not {schema["type"]}");
            return;
        }

        if (value is JsonArray items && schema["items"] is JsonObject itemSchema)
        {
            foreach (var item in items)
                Check(item, itemSchema, at + "[]", drift);
        }

        if (value is JsonObject body && schema["properties"] is JsonObject properties)
        {
            drift.AddRange(Strings(schema["required"]).Where(name => !body.ContainsKey(name)).Select(name => $"{at}.{name} is missing"));
            foreach (var (name, child) in body)
            {
                if (properties[name] is JsonObject childSchema)
                    Check(child, childSchema, $"{at}.{name}", drift);
                else
                    drift.Add($"{at}.{name} is not documented");
            }
        }
    }

    private bool Accepts(JsonNode value, JsonObject schema, string at)
    {
        var drift = new List<string>();
        Check(value, schema, at, drift);
        return drift.Count == 0;
    }

    // As one text, so the failure message lists every difference and not only the first.
    private static void ShouldBeEmpty(IEnumerable<string> drift) => string.Join('\n', drift.Distinct()).Should().BeEmpty();

    private JsonObject Get(string path) => _document["paths"]![path]!["get"]!.AsObject();

    private JsonObject? Response(string path, int status) =>
        Get(path)["responses"]![status.ToString()] is { } response ? Resolve(response) : null;

    private IEnumerable<JsonObject> Parameters(string path) => Get(path)["parameters"]!.AsArray().Select(parameter => Resolve(parameter!));

    private JsonObject Parameter(string path, string name) => Parameters(path).Single(parameter => parameter["name"]!.GetValue<string>() == name);

    private string[] Enum(string section, string name) => Strings(_document["components"]![section]![name]!["enum"]);

    private static string[] Strings(JsonNode? list) => list?.AsArray().Select(item => item!.ToString()).ToArray() ?? [];

    // "#/components/schemas/Names" is a path of keys from the root.
    private JsonObject Resolve(JsonNode node)
    {
        while (node["$ref"] is { } reference)
            node = reference.GetValue<string>().Split('/').Skip(1).Aggregate((JsonNode)_document, (parent, key) => parent[key]!);
        return node.AsObject();
    }

    // Example values: lists are comma-separated (style form, explode false).
    private static string Url(string path, IEnumerable<JsonObject> parameters)
    {
        var query = new List<string>();
        foreach (var parameter in parameters)
        {
            var name = parameter["name"]!.GetValue<string>();
            var example = parameter["example"]!;
            var value = Uri.EscapeDataString(example is JsonArray list ? string.Join(',', Strings(list)) : example.ToString());
            if (parameter["in"]!.GetValue<string>() == "path")
                path = path.Replace("{" + name + "}", value, StringComparison.Ordinal);
            else
                query.Add($"{name}={value}");
        }

        return query.Count == 0 ? path : path + "?" + string.Join('&', query);
    }

    /// <summary>The real host without the per-IP limit: these tests send more requests than one client may in a minute.</summary>
    public sealed class UnlimitedHost : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("Api:RequestsPerMinute", "0");
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Element.Services.IntegrationTests.Infrastructure;

/// <summary>Checks that an error answer has the one shape every service promises: RFC 9457 problem+json.</summary>
internal static class ProblemAssert
{
    /// <summary>
    /// Fails unless <paramref name="response"/> has <paramref name="expectedStatus"/>, the
    /// <c>application/problem+json</c> content type and a body whose <c>status</c> and <c>title</c> are set.
    /// Returns the body so the caller can check <c>detail</c> or the service's extra members.
    /// </summary>
    public static async Task<JsonElement> IsProblemAsync(HttpResponseMessage response, HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)expectedStatus, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("title").GetString()));
        return body;
    }

    /// <summary>
    /// Same as <see cref="IsProblemAsync"/>, and the sentence in <c>detail</c> must be repeated in
    /// <paramref name="legacyMember"/> (<c>message</c> in identity, <c>error</c> in wallet and order),
    /// which is what clients written before problem+json read.
    /// </summary>
    public static async Task<JsonElement> IsProblemWithLegacyMemberAsync(
        HttpResponseMessage response, HttpStatusCode expectedStatus, string legacyMember)
    {
        var body = await IsProblemAsync(response, expectedStatus);
        var detail = body.GetProperty("detail").GetString();
        Assert.False(string.IsNullOrWhiteSpace(detail));
        Assert.Equal(detail, body.GetProperty(legacyMember).GetString());
        return body;
    }
}

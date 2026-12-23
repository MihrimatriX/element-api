using System.Runtime.CompilerServices;
using Element.Gateway.Callers;
using Element.Gateway.Middleware;
using FluentAssertions;

namespace Element.Gateway.Tests;

/// <summary>The HTTP answer of each refusal is part of the public contract: scripts and the web app act on the status and show the detail.</summary>
public class CallerRefusalTests
{
    public static TheoryData<CallerCheck, int, string> Contract => new()
    {
        { new CallerCheck.KeyMissing(), 401, "API Key is missing. Please provide it in the 'X-API-Key' header." },
        { new CallerCheck.KeyMalformed(), 400, "API Key format is invalid. It should start with 'ele_live_' followed by 32 characters." },
        { new CallerCheck.KeyInvalid(), 401, "API Key is invalid or inactive." },
        { new CallerCheck.SessionEnded(), 401, "Session expired. Sign in again." },
        { new CallerCheck.QuotaExceeded(new QuotaUsage(10, 11)), 429, "Rate limit exceeded. Too many requests." },
        { new CallerCheck.IdentityUnavailable(), 503, "The API key cannot be checked right now. Try again in a few seconds." },
        { new CallerCheck.CallerStoreUnavailable(), 503, "The gateway cannot check callers right now. Try again in a few seconds." },
    };

    [Theory]
    [MemberData(nameof(Contract))]
    public void EveryRefusal_KeepsItsStatusAndDetail(CallerCheck refusal, int status, string detail) =>
        ApiKeyValidationMiddleware.Describe(refusal).Should().Be((status, detail));

    [Fact]
    public void NoOutcome_IsWithoutAnAnswer()
    {
        // C# does not check a switch over a closed hierarchy, so this does: a new case without an answer fails here.
        var refusals = typeof(CallerCheck).GetNestedTypes()
            .Where(type => type.IsSubclassOf(typeof(CallerCheck)) && type != typeof(CallerCheck.Accepted)).ToList();

        refusals.Should().HaveCount(Contract.Count);
        foreach (var type in refusals)
        {
            var refusal = (CallerCheck)RuntimeHelpers.GetUninitializedObject(type);
            FluentActions.Invoking(() => ApiKeyValidationMiddleware.Describe(refusal)).Should().NotThrow(type.Name);
        }
    }
}

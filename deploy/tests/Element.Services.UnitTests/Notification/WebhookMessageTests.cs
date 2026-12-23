using System.Net;
using System.Security.Cryptography;
using System.Text;
using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Domain;

namespace Element.Services.UnitTests.Notification;

/// <summary>What a customer's server receives, and which URLs can receive anything.</summary>
public class WebhookMessageTests
{
    [Fact]
    public void Signature_IsTheHexHmacOfTheBody()
    {
        // From the RFC 4231 algorithm, computed outside this code base: openssl dgst -sha256 -hmac test-secret
        var message = new WebhookMessage("order.updated", new { OrderId = "o-1", Note = "ş" }, null);
        var hook = new WebhookSubscription(Guid.NewGuid(), "https://8.8.8.8/hook", "test-secret");

        Assert.Equal("""{"OrderId":"o-1","Note":"\u015F"}""", message.Body);
        Assert.Equal("35ac404e2e68c42b66ec063954776de9495fd557ad4acf607866535773da7018", message.SignatureFor(hook));
        Assert.NotEqual(message.SignatureFor(hook), message.SignatureFor(hook with { Secret = "other-secret" }));
    }

    [Fact]
    public async Task TheRequest_CarriesTheSignedBody_AndNamesTheEventAndTheDelivery()
    {
        HttpRequestMessage? sent = null;
        string? body = null;
        using var pipeline = new WebhookPipeline(StubHandler.Accepting, new StubHandler(async (request, ct) =>
        {
            sent = request;
            body = await request.Content!.ReadAsStringAsync(ct);
            return WebhookPipeline.Status(HttpStatusCode.NoContent);
        }));
        var message = new WebhookMessage("order.updated", new { Status = "Completed" }, Guid.NewGuid());
        var hook = new WebhookSubscription(Guid.NewGuid(), "https://hooks.example.test:8443/a?token=b", "test-secret");

        Assert.Equal(DeliveryOutcome.Delivered, await pipeline.Sender.SendAsync(hook, message, default));

        Assert.Equal((HttpMethod.Post, hook.Url), (sent!.Method, sent.RequestUri!.ToString()));
        Assert.Equal("""{"Status":"Completed"}""", body);
        Assert.Equal("application/json", sent.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("order.updated", sent.Headers.GetValues("X-Element-Event").Single());
        Assert.Equal(message.DeliveryId.ToString(), sent.Headers.GetValues("X-Element-Delivery").Single());
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes("test-secret"), Encoding.UTF8.GetBytes(body!));
        Assert.Equal(Convert.ToHexString(expected).ToLowerInvariant(), sent.Headers.GetValues("X-Element-Signature").Single());
    }

    [Theory]
    [InlineData("http://hooks.example.test/")]
    [InlineData("https://user:pass@hooks.example.test/")]
    [InlineData("https://user@hooks.example.test/")]
    [InlineData("ftp://hooks.example.test/")]
    [InlineData("/hook")]
    [InlineData("")]
    public async Task AUrlThatIsNotPlainHttps_NeverGetsARequest(string url)
    {
        using var pipeline = new WebhookPipeline(StubHandler.Accepting,
            new StubHandler(_ => throw new InvalidOperationException("must not be sent")));

        var outcome = await pipeline.Sender.SendAsync(new WebhookSubscription(Guid.NewGuid(), url, "s"), WebhookPipeline.OrderUpdate(), default);

        Assert.Equal(DeliveryOutcome.NotAllowed, outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, DeliveryOutcome.Delivered)]
    [InlineData(HttpStatusCode.Accepted, DeliveryOutcome.Delivered)]
    [InlineData(HttpStatusCode.Found, DeliveryOutcome.Failed)] // redirects are not followed
    [InlineData(HttpStatusCode.Gone, DeliveryOutcome.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, DeliveryOutcome.Failed)]
    public async Task OnlyA2xx_IsADelivery(HttpStatusCode status, DeliveryOutcome expected)
    {
        using var pipeline = new WebhookPipeline(StubHandler.Accepting, new StubHandler(_ => WebhookPipeline.Status(status)));

        Assert.Equal(expected, await pipeline.Sender.SendAsync(WebhookPipeline.Subscriptions(1)[0], WebhookPipeline.OrderUpdate(), default));
    }

    [Fact]
    public async Task TheAnswersBody_IsNeverRead()
    {
        // A receiver could answer without end and fill this service's memory.
        using var pipeline = new WebhookPipeline(StubHandler.Accepting,
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnreadableContent() }));

        Assert.Equal(DeliveryOutcome.Delivered, await pipeline.Sender.SendAsync(WebhookPipeline.Subscriptions(1)[0], WebhookPipeline.OrderUpdate(), default));
    }

    [Fact]
    public void ASubscription_DoesNotPrintItsUrlOrSecret()
    {
        var printed = new WebhookSubscription(Guid.NewGuid(), "https://hooks.example.test/t0ken", "s3cret").ToString();

        Assert.DoesNotContain("t0ken", printed);
        Assert.DoesNotContain("s3cret", printed);
    }

    private sealed class UnreadableContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new InvalidOperationException("The body was read.");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}

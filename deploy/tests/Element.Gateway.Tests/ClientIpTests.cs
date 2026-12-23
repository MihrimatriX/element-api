using System.Net;
using Element.Gateway;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Element.Gateway.Tests;

/// <summary>For tests that change an environment variable of the whole process: nothing else runs beside them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironment
{
    public const string Name = "Process environment";
}

/// <summary>Whose address the per-IP limits count, with proxies in between that may or may not be ours.</summary>
[Collection(ProcessEnvironment.Name)]
public class ClientIpTests
{
    [Fact]
    public void ResolveNetwork_UsesRemoteIp_WhenNotLoopback()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.1";

        ClientIp.ResolveNetwork(context).Should().Be("203.0.113.10");
    }

    [Theory]
    [InlineData("198.51.100.1", "198.51.100.1")]
    // The proxy added 203.0.113.10. What stands left of it is what that client sent along, and it could have
    // been a new address for every request.
    [InlineData("198.51.100.1, 203.0.113.10", "203.0.113.10")]
    // Two proxies of ours in a row.
    [InlineData("198.51.100.1, 203.0.113.10, 10.0.0.3", "203.0.113.10")]
    // A client on our own network: everything is trusted, so it is the first address.
    [InlineData("192.168.1.20, 10.0.0.3", "192.168.1.20")]
    [InlineData("203.0.113.10:51234", "203.0.113.10")]
    [InlineData("[2001:db8::7]:51234", "2001:db8::/64")]
    [InlineData("::ffff:203.0.113.10", "203.0.113.10")]
    // Not an address, so no proxy of ours wrote it.
    [InlineData("not-an-address", "127.0.0.1")]
    [InlineData("203.0.113.10, unknown", "127.0.0.1")]
    [InlineData(" , ", "127.0.0.1")]
    public void ResolveNetwork_UsesTheAddressTheLastTrustedProxySaw_WhenRemoteIsLoopback(string forwardedFor, string expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers["X-Forwarded-For"] = forwardedFor;

        ClientIp.ResolveNetwork(context).Should().Be(expected);
    }

    [Fact]
    public void ResolveNetwork_ReadsSeveralHeaderLinesAsOneList()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers["X-Forwarded-For"] = new[] { "198.51.100.1", "203.0.113.10" };

        ClientIp.ResolveNetwork(context).Should().Be("203.0.113.10");
    }

    [Fact]
    public void ResolveNetwork_KnowsAnIpv4ClientBehindADualStackSocket()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.10");
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.1";

        ClientIp.ResolveNetwork(context).Should().Be("203.0.113.10");
    }

    [Theory]
    [InlineData("203.0.113.10", "203.0.113.10")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff:1:2:99", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    public void ResolveNetwork_IsWhatOneSubscriberHas(string client, string expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(client);

        ClientIp.ResolveNetwork(context).Should().Be(expected);
    }

    [Fact]
    public void ResolveNetwork_FallsBackToLoopback_WhenNoForwardedHeader()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.IPv6Loopback;

        ClientIp.ResolveNetwork(context).Should().Be("::/64");
    }

    [Fact]
    public void ResolveNetwork_UsesFirstForwardedHop_WhenRemoteIsDockerPrivate()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("172.18.0.5");
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.1, 172.18.0.5";

        ClientIp.ResolveNetwork(context).Should().Be("198.51.100.1");
    }

    [Fact]
    public void IsTrustedProxy_AcceptsRfc1918_RejectsPublic()
    {
        var previous = Environment.GetEnvironmentVariable("TRUSTED_PROXY_CIDRS");
        try
        {
            Environment.SetEnvironmentVariable("TRUSTED_PROXY_CIDRS", null);
            ClientIp.IsTrustedProxy(IPAddress.Parse("10.0.0.3")).Should().BeTrue();
            ClientIp.IsTrustedProxy(IPAddress.Parse("192.168.1.1")).Should().BeTrue();
            ClientIp.IsTrustedProxy(IPAddress.Parse("172.16.0.1")).Should().BeTrue();
            ClientIp.IsTrustedProxy(IPAddress.Parse("172.31.255.254")).Should().BeTrue();
            ClientIp.IsTrustedProxy(IPAddress.Parse("172.32.0.1")).Should().BeFalse();
            ClientIp.IsTrustedProxy(IPAddress.Parse("fd00::1")).Should().BeTrue();
            ClientIp.IsTrustedProxy(IPAddress.Parse("::ffff:10.0.0.3")).Should().BeTrue();
            ClientIp.IsTrustedProxy(IPAddress.Parse("2001:db8::1")).Should().BeFalse();
            ClientIp.IsTrustedProxy(IPAddress.Parse("203.0.113.10")).Should().BeFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("TRUSTED_PROXY_CIDRS", previous);
        }
    }

    [Fact]
    public void IsTrustedProxy_UsesExplicitCidrs_WhenEnvSet()
    {
        var previous = Environment.GetEnvironmentVariable("TRUSTED_PROXY_CIDRS");
        try
        {
            Environment.SetEnvironmentVariable("TRUSTED_PROXY_CIDRS", "172.16.0.0/12");
            ClientIp.IsTrustedProxy(IPAddress.Parse("172.18.0.5")).Should().BeTrue();
            ClientIp.IsTrustedProxy(IPAddress.Parse("10.0.0.3")).Should().BeFalse();
            ClientIp.IsTrustedProxy(IPAddress.Loopback).Should().BeTrue();
        }
        finally
        {
            Environment.SetEnvironmentVariable("TRUSTED_PROXY_CIDRS", previous);
        }
    }

    [Theory]
    [InlineData("10.0.0.0/8;172.16.0.0/12")]
    [InlineData("10.0.0.0/8, 172.18.0.5")]
    public void AMalformedProxyList_StopsTheGatewayAtStartup(string configured)
    {
        var previous = Environment.GetEnvironmentVariable("TRUSTED_PROXY_CIDRS");
        try
        {
            Environment.SetEnvironmentVariable("TRUSTED_PROXY_CIDRS", configured);
            using var gateway = new WebApplicationFactory<Program>();

            gateway.Invoking(host => host.CreateClient()).Should().Throw<InvalidOperationException>().WithMessage("TRUSTED_PROXY_CIDRS*");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TRUSTED_PROXY_CIDRS", previous);
        }
    }
}

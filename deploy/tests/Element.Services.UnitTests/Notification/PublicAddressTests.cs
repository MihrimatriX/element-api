using System.Net;
using Element.Services.Notification.API.Domain;

namespace Element.Services.UnitTests.Notification;

/// <summary>Where a webhook may not go. Customers choose the destination, so this list is the SSRF protection.</summary>
public class PublicAddressTests
{
    [Theory]
    // IPv4, with both ends of the ranges that do not end on a byte
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]        // cloud metadata
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.0.170")]
    [InlineData("192.0.2.1")]              // documentation
    [InlineData("192.88.99.1")]            // 6to4 relay
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.255")]
    [InlineData("198.51.100.1")]           // documentation
    [InlineData("203.0.113.1")]            // documentation
    [InlineData("224.0.0.1")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    // IPv6
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fd00:ec2::254")]          // AWS metadata over IPv6
    [InlineData("fe80::1")]
    [InlineData("ff02::1")]
    [InlineData("2001:db8::1")]            // documentation
    [InlineData("3fff::1")]                // documentation
    // IPv4 inside IPv6
    [InlineData("::ffff:127.0.0.1")]       // mapped
    [InlineData("::ffff:10.0.0.1")]        // IPNetwork puts this one inside 2000::/3 when nobody unwraps it
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::169.254.169.254")]      // IPv4-compatible
    [InlineData("64:ff9b::a9fe:a9fe")]     // NAT64 → 169.254.169.254
    [InlineData("64:ff9b::a00:1")]         // NAT64 → 10.0.0.1
    [InlineData("2002:7f00:1::")]          // 6to4 → 127.0.0.1
    [InlineData("2002:a9fe:a9fe::")]       // 6to4 → 169.254.169.254
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")] // Teredo
    public void ANonPublicAddress_IsRefused(string address) =>
        Assert.False(PublicAddress.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("192.0.1.1")]
    [InlineData("198.17.255.255")]
    [InlineData("198.20.0.1")]
    [InlineData("223.255.255.255")]
    [InlineData("2001:200::1")]            // just after the IETF assignments
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("::ffff:142.250.0.1")]
    public void APublicAddress_IsAllowed(string address) =>
        Assert.True(PublicAddress.IsPublic(IPAddress.Parse(address)));
}

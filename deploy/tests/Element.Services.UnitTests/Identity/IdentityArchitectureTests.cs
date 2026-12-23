using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// The direction of dependencies in identity-service: API and Infrastructure know the use cases, the use cases
/// know the domain, and the domain knows nobody. A wrong <c>using</c> fails here and not in a review.
/// </summary>
public class IdentityArchitectureTests
{
    private const string Core = "Element.Services.Identity.Core";

    [Fact]
    public void Core_references_nothing_but_the_base_class_library()
    {
        var references = typeof(UserSession).Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name!);

        // No ASP.NET, EF Core, Npgsql, MassTransit, Redis, Microsoft.Extensions.* and no shared-lib.
        references.Should().OnlyContain(name => name.StartsWith("System."));
    }

    [Fact]
    public void The_domain_does_not_know_the_use_cases_or_the_wire_format()
    {
        ImportsOf("Element.Services.Identity.Core/Entities")
            .Should().NotContain(import => import.Contains(".Application") || import.Contains(".DTOs"));
        ImportsOf("Element.Services.Identity.Core/Application").Should().NotContain(import => import.Contains(".DTOs"));
    }

    [Fact]
    public void The_domain_and_the_use_cases_never_read_the_system_clock() =>
        LinesOf("Element.Services.Identity.Core").Should().NotContain(line => Regex.IsMatch(line, @"\bDateTime(Offset)?\.(Utc)?Now\b"));

    [Fact]
    public void A_controller_reaches_use_cases_and_nothing_behind_them()
    {
        ImportsOf("Element.Services.Identity.API/Controllers").Should().NotContain(import =>
            import.Contains(".Infrastructure") || import.Contains("EntityFrameworkCore") || import.Contains("AspNetCore.Identity")
            || import.Contains("StackExchange") || import.Contains("MassTransit"));

        // A port is for the use cases to call; a controller that takes one would be a use case of its own.
        LinesOf("Element.Services.Identity.API/Controllers").Should().NotContain(line =>
            Regex.IsMatch(line, @"\bI[A-Z]\w*(Repository|Accounts|Passwords|Confirmation|Mailer|Slots|Verifier|Cache|Tokens|Announcer|Transactions)\b"));
    }

    [Fact]
    public void A_controller_for_the_other_services_is_closed_to_everybody_else()
    {
        var forServices = FilesOf("Element.Services.Identity.API/Controllers").Select(File.ReadAllText)
            .Where(source => source.Contains("/internal/"))
            .ToList();

        forServices.Should().NotBeEmpty().And.OnlyContain(source => source.Contains("\n[RequireInternalApiKey]"));
    }

    [Fact]
    public void Entities_change_only_through_their_own_methods()
    {
        var openSetters = typeof(UserSession).Assembly.GetTypes()
            .Where(type => type.Namespace == $"{Core}.Entities")
            .SelectMany(type => type.GetProperties())
            .Where(property => property.SetMethod is { IsPublic: true } setter
                && !setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)))
            .Select(property => $"{property.DeclaringType!.Name}.{property.Name}");

        openSetters.Should().BeEmpty();
    }

    [Fact]
    public void Every_port_is_an_interface_that_core_uses_and_does_not_implement()
    {
        var core = typeof(SessionService).Assembly;
        var ports = core.GetTypes().Where(type => type is { IsInterface: true, IsPublic: true }).ToList();

        ports.Should().NotBeEmpty().And.OnlyContain(port => port.Namespace == $"{Core}.Application.Ports");
        core.GetTypes().Where(type => type.IsClass && ports.Any(port => port.IsAssignableFrom(type))).Should().BeEmpty();
    }

    private static IEnumerable<string> ImportsOf(string folder) => LinesOf(folder).Where(line => line.StartsWith("using ") && line.EndsWith(';'));

    private static List<string> LinesOf(string folder) =>
        FilesOf(folder).SelectMany(File.ReadLines).Select(line => line.Trim()).ToList();

    private static List<string> FilesOf(string folder)
    {
        var root = Path.Combine(IdentityServiceRoot(), folder);
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !Regex.IsMatch(Path.GetRelativePath(root, file), @"(^|[\\/])(obj|bin)[\\/]"))
            .ToList();
        // A renamed folder must fail the test, not empty it.
        files.Should().NotBeEmpty();
        return files;
    }

    // From this source file, because the build output may lie outside the repository.
    private static string IdentityServiceRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "..", "identity-service"));
}

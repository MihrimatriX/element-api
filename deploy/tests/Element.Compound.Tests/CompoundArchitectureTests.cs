using System.Runtime.CompilerServices;
using Element.Services.Compound.Infrastructure.Entities;
using Element.Services.Compound.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Element.Compound.Tests;

/// <summary>
/// The direction of the dependencies: the rules (Catalogue, Entities) know no database, the controller knows only the
/// rules and the port to the products, and a product cannot be changed. Checked on the source, because usings are what a reader breaks first.
/// </summary>
public class CompoundArchitectureTests
{
    [Theory]
    [InlineData("Element.Services.Compound.Infrastructure/Catalogue", "Persistence", "EntityFrameworkCore", "AspNetCore", "Npgsql")]
    [InlineData("Element.Services.Compound.Infrastructure/Entities", "Persistence", "EntityFrameworkCore", "AspNetCore", "Npgsql", "Catalogue")]
    [InlineData("Element.Services.Compound.API/Controllers", "Persistence", "EntityFrameworkCore", "Npgsql")]
    public void A_folder_does_not_use_what_lies_outside_it(string folder, params string[] forbidden)
    {
        var files = Directory.GetFiles(Path.Combine(ServiceRoot(), folder), "*.cs", SearchOption.AllDirectories);

        files.Should().NotBeEmpty();
        foreach (var file in files)
        {
            File.ReadAllText(file).Should().NotContainAny(forbidden, "of the rule for {0}", Path.GetFileName(file));
        }
    }

    [Fact]
    public void A_product_never_changes_after_it_was_made()
    {
        var changeable = typeof(ChemicalCompound).GetProperties()
            .Where(property => property.SetMethod is { IsPublic: true } setter
                && !setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)));

        changeable.Should().BeEmpty();
    }

    [Fact]
    public void The_migrations_match_the_model()
    {
        // Migrations here are hand-written SQL; the snapshot must still follow the model so the next scaffold is clean.
        using var db = new CompoundDbContext(new DbContextOptionsBuilder<CompoundDbContext>().UseNpgsql("Host=unused").Options);

        db.Database.HasPendingModelChanges().Should().BeFalse();
    }

    /// <summary>The compound-service folder of this checkout, found from the path of this file at compile time.</summary>
    private static string ServiceRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "../../../compound-service"));
}

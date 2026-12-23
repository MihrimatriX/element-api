using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Element.Services.Compound.Infrastructure.Persistence;

/// <summary>
/// Fills the compound table at startup from <see cref="CompoundSeed"/>. Only missing slugs are inserted, so restarts
/// are safe and hand-made rows are never overwritten.
/// </summary>
public static class CompoundSeeder
{
    private const string SeedFileName = "compounds.json";

    /// <summary>
    /// Inserts every seed product whose slug is not in the database yet. The table is locked against other writers
    /// from the look to the insert (readers go on): replicas that start together would otherwise all miss the same
    /// slugs, and every one but the first would stop on the unique index.
    /// </summary>
    public static async Task EnsureSeededAsync(IServiceProvider services, IHostEnvironment env)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CompoundDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("CompoundSeeder");

        var seedPath = FindSeedFile(env);
        var seedCompounds = CompoundSeed.Read(await File.ReadAllTextAsync(seedPath));

        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "Compounds" IN SHARE ROW EXCLUSIVE MODE""");
        var existingSlugs = (await db.Compounds.Select(compound => compound.Slug).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missingCompounds = seedCompounds.Where(compound => !existingSlugs.Contains(compound.Slug)).ToList();
        db.Compounds.AddRange(missingCompounds);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        logger.LogInformation("Added {Count} missing products of {Total} from {Path}.", missingCompounds.Count, seedCompounds.Count, seedPath);
    }

    /// <summary>Looks for compounds.json next to the content root first, then in the build output.</summary>
    private static string FindSeedFile(IHostEnvironment env)
    {
        var candidatePaths = new[]
        {
            Path.Combine(env.ContentRootPath, "Data", SeedFileName),
            Path.Combine(AppContext.BaseDirectory, "Data", SeedFileName),
            Path.Combine(AppContext.BaseDirectory, SeedFileName)
        };

        return candidatePaths.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("compounds.json seed file was not found.");
    }
}

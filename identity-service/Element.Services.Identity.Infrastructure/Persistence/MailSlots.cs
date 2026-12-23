using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// The time of the last account mail, one row per purpose in ASP.NET Identity's <c>AspNetUserTokens</c>.
/// Fixed-width tick strings compare correctly as text.
/// </summary>
public sealed class MailSlots(IdentityAppDbContext database) : IMailSlots
{
    private const string TokenProvider = "ElementMail.v1";

    /// <inheritdoc />
    public async Task<bool> TryClaimAsync(Guid userId, AccountMailPurpose purpose, DateTime now, DateTime unlessSentAfter)
    {
        var (name, sentAt, cutoff) = (NameOf(purpose), Stamp(now), Stamp(unlessSentAfter));
        try
        {
            // 0 rows: the row is there and its mail went out too recently.
            return await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "AspNetUserTokens" ("UserId", "LoginProvider", "Name", "Value") VALUES ({userId}, {TokenProvider}, {name}, {sentAt})
                ON CONFLICT ("UserId", "LoginProvider", "Name") DO UPDATE SET "Value" = EXCLUDED."Value" WHERE "AspNetUserTokens"."Value" < {cutoff}
                """) == 1;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            // The account was deleted a moment ago; there is nobody left to write to.
            return false;
        }
    }

    /// <inheritdoc />
    public async Task GiveBackAsync(Guid userId, AccountMailPurpose purpose, DateTime claimedAt)
    {
        // Only the claim of the mail that failed: a later one belongs to a mail that may have gone out.
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "AspNetUserTokens"
            WHERE "UserId" = {userId} AND "LoginProvider" = {TokenProvider} AND "Name" = {NameOf(purpose)} AND "Value" = {Stamp(claimedAt)}
            """);
    }

    private static string NameOf(AccountMailPurpose purpose) => purpose switch
    {
        AccountMailPurpose.PasswordReset => "reset",
        AccountMailPurpose.EmailVerification => "verify",
        _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, null),
    };

    private static string Stamp(DateTime time) => time.Ticks.ToString("D19");
}

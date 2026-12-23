using System.Linq.Expressions;
using Element.Services.Identity.Core.Application.Ports;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// ASP.NET Identity behind the three small ports the use cases see: accounts, their passwords and the proof of
/// their address. Hashing, lockout counting, security stamps and tokens stay the framework's job; this class
/// adds the row lock that makes them safe for requests that arrive at once.
/// </summary>
public sealed class IdentityAccounts(
    IdentityAppDbContext database,
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    IPasswordHasher<ApplicationUser> hasher) : IAccounts, IAccountPasswords, IEmailConfirmation
{
    private static readonly Expression<Func<ApplicationUser, Account>> ToAccount = user => new Account(
        user.Id, user.Email ?? string.Empty, user.FirstName, user.LastName, user.EmailConfirmed, user.CreatedAt, user.SecurityStamp);

    private static readonly Func<ApplicationUser, Account> MapAccount = ToAccount.Compile();

    // The hash of a password nobody has. Made once, with the same cost as every stored hash.
    private static string? _nobodysHash;

    /// <inheritdoc />
    public Task<Account?> FindAsync(Guid userId) =>
        database.Users.AsNoTracking().Where(user => user.Id == userId).Select(ToAccount).FirstOrDefaultAsync();

    /// <inheritdoc />
    public Task<Account?> FindByEmailAsync(string email)
    {
        var normalized = users.NormalizeEmail(email);
        return database.Users.AsNoTracking().Where(user => user.NormalizedEmail == normalized).Select(ToAccount).FirstOrDefaultAsync();
    }

    /// <inheritdoc />
    public async Task<Account?> LockAsync(Guid userId)
    {
        // EF keeps the first copy of a row it has seen, and what was read before the lock may be out of date.
        if (database.Users.Local.FindEntry(userId) is { } earlier)
        {
            earlier.State = EntityState.Detached;
        }

        var locked = await database.Users
            .FromSqlInterpolated($"""SELECT * FROM "AspNetUsers" WHERE "Id" = {userId} FOR UPDATE""")
            .ToListAsync();
        return locked.Select(MapAccount).SingleOrDefault();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AccountError>> CreateAsync(NewAccount account, string password)
    {
        var user = new ApplicationUser
        {
            UserName = account.Email,
            Email = account.Email,
            FirstName = account.FirstName,
            LastName = account.LastName,
            CreatedAt = account.CreatedAt,
        };
        IdentityResult result;
        try
        {
            result = await users.CreateAsync(user, password);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another sign-up with this address was stored between Identity's check and this insert; answer as
            // if the check had already seen it.
            result = IdentityResult.Failed(
                users.ErrorDescriber.DuplicateUserName(account.Email), users.ErrorDescriber.DuplicateEmail(account.Email));
        }

        return [.. result.Errors.Select(error => new AccountError(error.Code, error.Description))];
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid userId) => (await users.DeleteAsync(await UserAsync(userId))).Succeeded;

    /// <inheritdoc />
    public async Task CompareAheadAsync(Guid userId, string password)
    {
        var user = await database.Users.AsNoTracking().FirstOrDefaultAsync(user => user.Id == userId);
        if (user?.PasswordHash is not { } hash || await users.IsLockedOutAsync(user))
        {
            return;
        }

        users.PasswordHasher = new ComparedAhead(hasher, hash, password, hasher.VerifyHashedPassword(user, hash, password));
    }

    /// <inheritdoc />
    public async Task<PasswordCheck> CheckAsync(Guid userId, string password)
    {
        var check = await signIn.CheckPasswordSignInAsync(await UserAsync(userId), password, lockoutOnFailure: true);
        return check switch
        {
            { Succeeded: true } => PasswordCheck.Correct,
            { IsLockedOut: true } => PasswordCheck.LockedOut,
            _ => PasswordCheck.Wrong,
        };
    }

    /// <inheritdoc />
    public void CompareWithNothing(string password)
    {
        var nobody = new ApplicationUser();
        _nobodysHash ??= hasher.HashPassword(nobody, Guid.NewGuid().ToString());
        hasher.VerifyHashedPassword(nobody, _nobodysHash, password);
    }

    /// <inheritdoc />
    public async Task<bool> ChangeAsync(Guid userId, string currentPassword, string newPassword) =>
        (await users.ChangePasswordAsync(await UserAsync(userId), currentPassword, newPassword)).Succeeded;

    /// <inheritdoc />
    public async Task<bool> ResetAsync(Guid userId, string resetToken, string newPassword)
    {
        var user = await UserAsync(userId);
        return (await users.ResetPasswordAsync(user, resetToken, newPassword)).Succeeded
            && (await users.ResetAccessFailedCountAsync(user)).Succeeded
            && (await users.SetLockoutEndDateAsync(user, null)).Succeeded;
    }

    /// <inheritdoc />
    public async Task<string> NewResetTokenAsync(Guid userId) => await users.GeneratePasswordResetTokenAsync(await UserAsync(userId));

    /// <inheritdoc />
    public async Task<string> NewTokenAsync(Guid userId) => await users.GenerateEmailConfirmationTokenAsync(await UserAsync(userId));

    /// <inheritdoc />
    public async Task<bool> ConfirmAsync(Guid userId, string token) =>
        (await users.ConfirmEmailAsync(await UserAsync(userId), token)).Succeeded;

    /// <summary>
    /// The framework's hasher with one comparison already done. It answers from memory only for exactly that
    /// password and that stored hash; a password that was changed in the meantime has another hash and is
    /// compared for real.
    /// </summary>
    private sealed class ComparedAhead(
        IPasswordHasher<ApplicationUser> hasher, string comparedHash, string comparedPassword, PasswordVerificationResult result)
        : IPasswordHasher<ApplicationUser>
    {
        public string HashPassword(ApplicationUser user, string password) => hasher.HashPassword(user, password);

        public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword) =>
            hashedPassword == comparedHash && providedPassword == comparedPassword
                ? result
                : hasher.VerifyHashedPassword(user, hashedPassword, providedPassword);
    }

    // After LockAsync this is the locked row: the store asks EF, which already holds it.
    private async Task<ApplicationUser> UserAsync(Guid userId) =>
        await users.FindByIdAsync(userId.ToString())
        ?? throw new InvalidOperationException("The account no longer exists.");
}

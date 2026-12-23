namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>
/// An account as the use cases see it. The account itself is ASP.NET Identity's user row; it holds no rule of
/// this service, so there is no aggregate for it here.
/// </summary>
/// <param name="SecurityStamp">Changes with every new password. An access token carries the stamp it was issued under.</param>
public sealed record Account(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    bool EmailConfirmed,
    DateTime CreatedAt,
    string? SecurityStamp);

/// <summary>What someone enters to sign up.</summary>
public sealed record NewAccount(string Email, string FirstName, string LastName, DateTime CreatedAt);

/// <summary>Why ASP.NET Identity refused a sign-up, e.g. <c>DuplicateEmail</c>.</summary>
public sealed record AccountError(string Code, string Description);

/// <summary>The accounts of this service (ASP.NET Identity).</summary>
public interface IAccounts
{
    Task<Account?> FindAsync(Guid userId);

    Task<Account?> FindByEmailAsync(string email);

    /// <summary>
    /// Locks the account until the caller's transaction ends and returns it as it is now, or null when it is
    /// gone. Call it first: whatever is counted, opened or closed for an account (keys, webhooks, sessions,
    /// password attempts, progress) is decided under this lock, so requests that overlap take turns.
    /// </summary>
    Task<Account?> LockAsync(Guid userId);

    /// <summary>Creates the account; returns why not, or an empty list when it was created.</summary>
    Task<IReadOnlyList<AccountError>> CreateAsync(NewAccount account, string password);

    /// <summary>
    /// Deletes a locked account together with everything the caller's transaction has pending; keys, webhooks,
    /// sessions and progress go with it. False when it could not be deleted.
    /// </summary>
    Task<bool> DeleteAsync(Guid userId);
}

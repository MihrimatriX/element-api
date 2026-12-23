namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>What comparing a password came to.</summary>
public enum PasswordCheck
{
    Correct,
    Wrong,

    /// <summary>Five wrong passwords in a row; the account answers nothing else for 15 minutes.</summary>
    LockedOut,
}

/// <summary>The password of an account (ASP.NET Identity). The account has to be locked by the caller's transaction.</summary>
public interface IAccountPasswords
{
    /// <summary>
    /// Does the slow part of <see cref="CheckAsync"/> early. Call it before the transaction, so that neither the
    /// account nor a database connection is held while a password is hashed. It decides and counts nothing: that
    /// stays with <see cref="CheckAsync"/>, which compares again when the password was changed in between.
    /// </summary>
    Task CompareAheadAsync(Guid userId, string password);

    /// <summary>
    /// Compares a password and counts a wrong one toward the lockout. Commit also when the answer is no:
    /// a rolled back attempt is an attempt nobody counted.
    /// </summary>
    Task<PasswordCheck> CheckAsync(Guid userId, string password);

    /// <summary>
    /// Does the work of a comparison for an address without an account, so the time an answer takes does not
    /// tell which addresses have one. Needs no lock.
    /// </summary>
    void CompareWithNothing(string password);

    /// <summary>Sets a new password when the current one is right and the new one is acceptable.</summary>
    Task<bool> ChangeAsync(Guid userId, string currentPassword, string newPassword);

    /// <summary>Sets a new password with the token of a reset link and lifts a lockout.</summary>
    Task<bool> ResetAsync(Guid userId, string resetToken, string newPassword);

    /// <summary>The token of a reset link; works once and for one hour. Needs no lock.</summary>
    Task<string> NewResetTokenAsync(Guid userId);
}

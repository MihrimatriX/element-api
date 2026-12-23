namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>Proof that an account owns its e-mail address (ASP.NET Identity).</summary>
public interface IEmailConfirmation
{
    /// <summary>The token of a verification link; works for one hour.</summary>
    Task<string> NewTokenAsync(Guid userId);

    /// <summary>Marks the address of a locked account as verified; false when the token is not good for it.</summary>
    Task<bool> ConfirmAsync(Guid userId, string token);
}

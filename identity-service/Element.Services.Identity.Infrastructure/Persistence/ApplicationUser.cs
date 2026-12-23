using Microsoft.AspNetCore.Identity;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// The stored account: the standard ASP.NET Identity user plus first name, last name and creation time. The
/// use cases see it as <see cref="Core.Application.Ports.Account"/>.
/// </summary>
public class ApplicationUser : IdentityUser<Guid>
{
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

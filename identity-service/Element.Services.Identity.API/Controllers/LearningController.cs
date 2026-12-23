using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>
/// Stores a signed-in user's learning progress (discovered compounds, finished lessons) so it follows them across devices.
/// </summary>
[Authorize]
[ApiController]
[Route("api/v1/auth/learning")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LearningController(LearningService learning) : ControllerBase
{
    /// <summary>Learning progress as the web app sends and receives it.</summary>
    public sealed record Progress(string[] Discoveries, string[] Lessons)
    {
        internal static Progress From(LearningProgress progress) => new(progress.Discoveries, progress.Lessons);
    }

    /// <summary>Returns the caller's stored progress.</summary>
    [HttpGet]
    public async Task<Progress> Get(CancellationToken ct) => Progress.From(await learning.ReadAsync(User.RequireUserId(), ct));

    /// <summary>Adds the given discoveries and lessons to the stored progress (never removes anything) and returns the result.</summary>
    [HttpPut]
    public async Task<ActionResult<Progress>> Merge(Progress progress, CancellationToken ct) =>
        await learning.MergeAsync(User.RequireUserId(), progress.Discoveries, progress.Lessons, ct) switch
        {
            MergeProgressOutcome.Merged merged => Progress.From(merged.Progress),
            MergeProgressOutcome.AccountGone => Unauthorized(),
            _ => this.ProblemWithMessage(StatusCodes.Status400BadRequest, "İlerleme kaydı geçersiz."),
        };
}

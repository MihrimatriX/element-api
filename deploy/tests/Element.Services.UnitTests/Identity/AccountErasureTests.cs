using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

public class AccountErasureTests
{
    private static readonly DateTime DeletedAt = new(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan After = TimeSpan.FromMinutes(30);

    [Fact]
    public void FollowUp_IsDueOnceTheDelayHasPassed_AndOnlyUntilItIsSent()
    {
        var erasure = AccountErasure.For(Guid.NewGuid(), DeletedAt);

        erasure.IsFollowUpDue(DeletedAt + After - TimeSpan.FromSeconds(1), After).Should().BeFalse();
        erasure.IsFollowUpDue(DeletedAt + After, After).Should().BeTrue();

        erasure.MarkFollowUpSent(DeletedAt + After);

        erasure.FollowUpSentAt.Should().Be(DeletedAt + After);
        erasure.IsFollowUpDue(DeletedAt + After + After, After).Should().BeFalse();
    }

    [Fact]
    public void DeletionTime_IsCutToTheMicrosecond_SoBothAnnouncementsCarryTheSameValue()
    {
        // PostgreSQL keeps microseconds; .NET ticks are 100 ns. The follow-up is built from the stored row.
        var erasure = AccountErasure.For(Guid.NewGuid(), DeletedAt.AddTicks(1234567));

        erasure.DeletedAt.Should().Be(DeletedAt.AddTicks(1234560));
        erasure.DeletedAt.Kind.Should().Be(DateTimeKind.Utc);
    }
}

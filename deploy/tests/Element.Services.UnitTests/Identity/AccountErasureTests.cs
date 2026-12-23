using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

public class AccountErasureTests
{
    private static readonly DateTime DeletedAt = new(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void AnErasure_OwesItsFollowUp_UntilItIsSent()
    {
        var erasure = AccountErasure.For(Guid.NewGuid(), DeletedAt);
        erasure.FollowUpSentAt.Should().BeNull();

        erasure.MarkFollowUpSent(DeletedAt.AddMinutes(30));

        erasure.FollowUpSentAt.Should().Be(DeletedAt.AddMinutes(30));
    }

    [Theory]
    [InlineData("HESABIMI SİL", true)]
    [InlineData("HESABIMI SIL", false)]
    [InlineData("hesabımı sil", false)]
    [InlineData("Hesabimi Sİl", false)]
    [InlineData(" HESABIMI SİL", false)]
    [InlineData("", false)]
    public void Deleting_IsConfirmedByTheExactPhraseOnly(string typed, bool confirmed) =>
        AccountErasure.IsConfirmedBy(typed).Should().Be(confirmed);

    [Fact]
    public void DeletionTime_IsCutToTheMicrosecond_SoBothAnnouncementsCarryTheSameValue()
    {
        // PostgreSQL keeps microseconds; .NET ticks are 100 ns. The follow-up is built from the stored row.
        var erasure = AccountErasure.For(Guid.NewGuid(), DeletedAt.AddTicks(1234567));

        erasure.DeletedAt.Should().Be(DeletedAt.AddTicks(1234560));
        erasure.DeletedAt.Kind.Should().Be(DateTimeKind.Utc);
    }
}

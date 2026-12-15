using AwesomeAssertions;
using Domain.Entities;
using Domain.Enums;

namespace LAWMS.UnitTests.Domain;

/// <summary>R10a conditions C1, C2, C5 (09-revision-refresh-grace §2.1).</summary>
public sealed class RefreshGraceTests
{
    private static readonly DateTime T0 = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private static (RefreshToken Old, RefreshToken Next) Rotated()
    {
        var session = UserSession.Start(Guid.NewGuid(), TimeSpan.FromDays(7), null, "ua", T0);
        var old = RefreshToken.Issue(session, new string('a', 64), TimeSpan.FromHours(8), null, T0);
        old.Rotate(T0);
        var next = RefreshToken.Issue(session, new string('b', 64), TimeSpan.FromHours(8), null, T0);
        old.LinkReplacement(next.Id);
        return (old, next);
    }

    [Fact]
    public void Inside_the_window_once()
    {
        var (old, _) = Rotated();
        old.CanUseGrace(T0.AddSeconds(10), Window).Should().BeTrue();
        old.UseGrace(Guid.NewGuid(), T0.AddSeconds(2));
        old.CanUseGrace(T0.AddSeconds(3), Window).Should().BeFalse();
    }

    [Fact]
    public void Not_after_the_window_or_with_window_zero()
    {
        var (old, _) = Rotated();
        old.CanUseGrace(T0.AddSeconds(10.001), Window).Should().BeFalse();
        old.CanUseGrace(T0.AddSeconds(1), TimeSpan.Zero).Should().BeFalse();
    }

    [Fact]
    public void Only_rotated_tokens_with_a_successor()
    {
        var (_, next) = Rotated();
        next.Revoke(SessionRevokeReason.Logout, T0);
        next.CanUseGrace(T0.AddSeconds(1), Window).Should().BeFalse();

        var session = UserSession.Start(Guid.NewGuid(), TimeSpan.FromDays(7), null, "ua", T0);
        var lone = RefreshToken.Issue(session, new string('c', 64), TimeSpan.FromHours(8), null, T0);
        lone.Rotate(T0);
        lone.CanUseGrace(T0.AddSeconds(1), Window).Should().BeFalse();
    }
}

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using DotNetDeployNotify.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DotNetDeployNotify.Tests;

public class DeploymentTrackerTests
{
    [Fact]
    public void StartTracking_DuplicateId_Throws()
    {
        using var tracker = CreateTracker(new FakeTimeProvider(DateTimeOffset.UtcNow));
        tracker.StartTracking("dep-1", "prod", "1.0.0");

        var act = () => tracker.StartTracking("dep-1", "prod", "1.0.1");

        act.Should().Throw<InvalidOperationException>();
        tracker.GetDeployment("dep-1")!.Version.Should().Be("1.0.0");
    }

    [Fact]
    public void MarkRolledBack_FromInProgress_SetsStatusAndReason()
    {
        using var tracker = CreateTracker(new FakeTimeProvider(DateTimeOffset.UtcNow));
        tracker.StartTracking("dep-1", "prod", "1.0.0");

        var result = tracker.MarkRolledBack("dep-1", "health check failed");

        result.Should().BeTrue();
        var record = tracker.GetDeployment("dep-1")!;
        record.Status.Should().Be(DeploymentStatus.RolledBack);
        record.RollbackReason.Should().Be("health check failed");
        record.CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public void MarkRolledBack_FromFailed_SetsStatusAndKeepsError()
    {
        using var tracker = CreateTracker(new FakeTimeProvider(DateTimeOffset.UtcNow));
        tracker.StartTracking("dep-1", "prod", "1.0.0");
        tracker.MarkFailed("dep-1", "boom").Should().BeTrue();

        var result = tracker.MarkRolledBack("dep-1", null);

        result.Should().BeTrue();
        var record = tracker.GetDeployment("dep-1")!;
        record.Status.Should().Be(DeploymentStatus.RolledBack);
        record.ErrorMessage.Should().Be("boom");
        record.RollbackReason.Should().BeNull();
    }

    [Fact]
    public void MarkRolledBack_FromCompleted_ReturnsFalseAndKeepsStatus()
    {
        using var tracker = CreateTracker(new FakeTimeProvider(DateTimeOffset.UtcNow));
        tracker.StartTracking("dep-1", "prod", "1.0.0");
        tracker.MarkCompleted("dep-1").Should().BeTrue();

        var result = tracker.MarkRolledBack("dep-1", "too late");

        result.Should().BeFalse();
        var record = tracker.GetDeployment("dep-1")!;
        record.Status.Should().Be(DeploymentStatus.Completed);
        record.RollbackReason.Should().BeNull();
    }

    [Fact]
    public void MarkRolledBack_UnknownId_ReturnsFalse()
    {
        using var tracker = CreateTracker(new FakeTimeProvider(DateTimeOffset.UtcNow));

        tracker.MarkRolledBack("missing", "reason").Should().BeFalse();
        tracker.GetDeployment("missing").Should().BeNull();
    }

    [Fact]
    public void MarkCompleted_AlreadyCompleted_ReturnsFalse()
    {
        using var tracker = CreateTracker(new FakeTimeProvider(DateTimeOffset.UtcNow));
        tracker.StartTracking("dep-1", "prod", "1.0.0");
        tracker.MarkCompleted("dep-1");

        tracker.MarkFailed("dep-1", "late error").Should().BeFalse();
        tracker.GetDeployment("dep-1")!.Status.Should().Be(DeploymentStatus.Completed);
    }

    [Fact]
    public void PruneCompleted_RemovesFinishedRecordsOlderThanCutoff_KeepsRecentAndInProgress()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var tracker = CreateTracker(clock);

        tracker.StartTracking("old-done", "prod", "1.0.0");
        tracker.MarkCompleted("old-done");
        tracker.StartTracking("old-failed", "prod", "1.0.0");
        tracker.MarkFailed("old-failed", "boom");

        clock.Advance(TimeSpan.FromHours(2));

        tracker.StartTracking("recent-done", "prod", "1.0.1");
        tracker.MarkCompleted("recent-done");
        tracker.StartTracking("still-running", "prod", "1.0.2");

        clock.Advance(TimeSpan.FromHours(2));

        var removed = tracker.PruneCompleted(TimeSpan.FromHours(3));

        removed.Should().Be(2);
        tracker.GetDeployment("old-done").Should().BeNull();
        tracker.GetDeployment("old-failed").Should().BeNull();
        tracker.GetDeployment("recent-done").Should().NotBeNull();
        tracker.GetDeployment("still-running").Should().NotBeNull();
    }

    [Fact]
    public void PruneCompleted_NeverRemovesInProgressRecords_EvenWhenStartedLongAgo()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var tracker = CreateTracker(clock);
        tracker.StartTracking("running", "prod", "1.0.0");

        clock.Advance(TimeSpan.FromDays(30));

        tracker.PruneCompleted(TimeSpan.Zero).Should().Be(0);
        tracker.GetDeployment("running").Should().NotBeNull();
    }

    [Fact]
    public void PruneCompleted_NegativeAge_Throws()
    {
        using var tracker = CreateTracker(new FakeTimeProvider(DateTimeOffset.UtcNow));

        var act = () => tracker.PruneCompleted(TimeSpan.FromSeconds(-1));

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static DeploymentTracker CreateTracker(TimeProvider timeProvider) =>
        new(NullLogger<DeploymentTracker>.Instance, timeProvider);

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset start) => _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }
}

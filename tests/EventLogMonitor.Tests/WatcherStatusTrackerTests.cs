using EventLogMonitor;
using Xunit;

namespace EventLogMonitor.Tests;

public sealed class WatcherStatusTrackerTests
{
    [Fact]
    public void MarkReadFailure_IncrementsFailures_AndReadSuccessResetsThem()
    {
        var tracker = new WatcherStatusTracker();

        tracker.MarkSubscribed("Application");
        var firstFailures = tracker.MarkReadFailure("Application", "The handle is invalid.");
        tracker.MarkReadSuccess("Application");

        var state = Assert.Single(tracker.Snapshot());
        Assert.Equal(1, firstFailures);
        Assert.Equal("Application", state.LogName);
        Assert.True(state.Subscribed);
        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.Null(state.LastError);
        Assert.NotNull(state.LastFailureAtUtc);
        Assert.NotNull(state.LastEventReceivedAtUtc);
    }
}

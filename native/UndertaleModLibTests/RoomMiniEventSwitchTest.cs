using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class RoomMiniEventSwitchTest
{
    [Fact]
    public async Task donor_event_switch_checks()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int changes = 0;
        bool active = true;
        Task<bool> first = mini_event_switch.commit_async(
            pending.Task, () => active, () => changes++, TimeSpan.FromSeconds(5));
        Assert.True(changes == 0 && !first.IsCompleted, "selection changed before compilation completed");
        pending.SetResult(true);
        Assert.True(await first && changes == 1, "successful compile did not commit selection");

        Assert.True(!await mini_event_switch.commit_async(
            Task.FromResult(false), () => true, () => changes++, TimeSpan.FromSeconds(5)),
            "failed compile changed selection");
        Assert.True(changes == 1, "failed compile mutated selection");

        pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        active = true;
        Task<bool> stale = mini_event_switch.commit_async(
            pending.Task, () => active, () => changes++, TimeSpan.FromSeconds(5));
        active = false;
        pending.SetResult(true);
        Assert.True(!await stale && changes == 1, "stale room state changed selection");

        pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> timedOut = mini_event_switch.commit_async(
            pending.Task, () => true, () => changes++, TimeSpan.FromMilliseconds(15));
        Assert.True(!await timedOut && changes == 1, "stalled compilation changed selection");
        pending.SetResult(true);
        await Task.Yield();
        Assert.True(changes == 1, "late compilation result changed selection after timeout");

        Assert.True(!await mini_event_switch.commit_async(
            Task.FromResult(true), () => false, () => changes++, TimeSpan.FromSeconds(5)),
            "invalid editor context committed selection");
        Assert.True(changes == 1, "invalid context mutated selection");
    }

    [Fact]
    public async Task replacement_requires_actual_close()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int closeRequests = 0;
        bool closed = false;
        bool close()
        {
            closeRequests++;
            return closed;
        }
        var replacement = mini_event_switch.commit_async(pending.Task, () => true, close, TimeSpan.FromSeconds(5));
        Assert.False(replacement.IsCompleted);
        Assert.Equal(0, closeRequests);
        pending.SetResult(false);
        Assert.False(await replacement);
        Assert.Equal(0, closeRequests);
        Assert.False(await mini_event_switch.commit_async(Task.FromResult(true), () => true, close, TimeSpan.FromSeconds(5)));
        Assert.Equal(1, closeRequests);
        closed = true;
        Assert.True(await mini_event_switch.commit_async(Task.FromResult(true), () => true, close, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, closeRequests);
    }
}

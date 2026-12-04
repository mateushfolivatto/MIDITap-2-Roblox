// 验证关闭阶段在超时、待释放按键和并发请求下可安全续跑
// 使用受控异步操作，不启动 UI、MIDI 设备或真实键盘注入
//
// Verifies shutdown phases resume safely after timeouts, pending keys and concurrent requests
// Controlled asynchronous operations avoid starting the UI, MIDI devices or real keyboard injection

using MIDITap.Core.Concurrency;
using MIDITap.Core.Midi;
using Xunit;

namespace MIDITap.Core.Tests;

public class ResumableShutdownCoordinatorTests
{
    [Fact]
    public async Task Backend_fence_must_finish_before_bridge_stop_and_final_drain()
    {
        var fenceGate = NewCompletion<bool>();
        var fenceCalls = 0;
        var bridgeCalls = 0;
        var drainCalls = 0;
        var coordinator = new ResumableShutdownCoordinator(
            () => { fenceCalls++; return fenceGate.Task; },
            () => { bridgeCalls++; return Task.CompletedTask; },
            () => Task.CompletedTask,
            () => { drainCalls++; return Task.FromResult(new DrainResult([])); },
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            (_, _) => { });

        var timedOut = await coordinator.RunAttemptAsync(TimeSpan.FromMilliseconds(20));

        Assert.Equal(ShutdownAttemptStatus.TimedOut, timedOut.Status);
        Assert.Equal(ShutdownPhase.FenceMidiProducers, coordinator.Phase);
        Assert.Equal(0, bridgeCalls);
        Assert.Equal(0, drainCalls);

        fenceGate.SetResult(true);
        var completed = await coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(ShutdownAttemptStatus.Completed, completed.Status);
        Assert.Equal(1, fenceCalls);
        Assert.Equal(1, bridgeCalls);
        Assert.Equal(1, drainCalls);
    }

    [Fact]
    public async Task Timeout_retains_the_active_phase_and_retry_does_not_repeat_completed_work()
    {
        var bridgeGate = NewCompletion<bool>();
        var bridgeCalls = 0;
        var backendCalls = 0;
        var drainCalls = 0;
        var flushCalls = 0;
        var persistCalls = 0;
        var coordinator = new ResumableShutdownCoordinator(
            () => Task.CompletedTask,
            () =>
            {
                bridgeCalls++;
                return bridgeGate.Task;
            },
            () => { backendCalls++; return Task.CompletedTask; },
            () => { drainCalls++; return Task.FromResult(new DrainResult([])); },
            () => { flushCalls++; return Task.CompletedTask; },
            () => { persistCalls++; return Task.CompletedTask; },
            (_, _) => { });

        var timedOut = await coordinator.RunAttemptAsync(TimeSpan.FromMilliseconds(20));

        Assert.Equal(ShutdownAttemptStatus.TimedOut, timedOut.Status);
        Assert.Equal(ShutdownPhase.StopBridge, coordinator.Phase);
        Assert.Equal(0, backendCalls);

        bridgeGate.SetResult(true);
        var resumed = await coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(ShutdownAttemptStatus.Completed, resumed.Status);
        Assert.Equal(1, bridgeCalls);
        Assert.Equal(1, backendCalls);
        Assert.Equal(1, drainCalls);
        Assert.Equal(1, flushCalls);
        Assert.Equal(1, persistCalls);
    }

    [Fact]
    public async Task Concurrent_requests_share_one_shutdown_attempt()
    {
        var bridgeGate = NewCompletion<bool>();
        var bridgeCalls = 0;
        var coordinator = new ResumableShutdownCoordinator(
            () => Task.CompletedTask,
            () => { bridgeCalls++; return bridgeGate.Task; },
            () => Task.CompletedTask,
            () => Task.FromResult(new DrainResult([])),
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            (_, _) => { });

        var first = coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));
        var second = coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));
        Assert.Same(first, second);

        bridgeGate.SetResult(true);
        Assert.Equal(ShutdownAttemptStatus.Completed, (await first).Status);
        Assert.Equal(1, bridgeCalls);
    }

    [Fact]
    public async Task Pending_keys_retry_drain_without_repeating_source_shutdown()
    {
        var bridgeCalls = 0;
        var backendCalls = 0;
        var drainCalls = 0;
        var coordinator = new ResumableShutdownCoordinator(
            () => Task.CompletedTask,
            () => { bridgeCalls++; return Task.CompletedTask; },
            () => { backendCalls++; return Task.CompletedTask; },
            () =>
            {
                drainCalls++;
                return Task.FromResult(drainCalls == 1
                    ? new DrainResult([0x41])
                    : new DrainResult([]));
            },
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            (_, _) => { });

        var pending = await coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ShutdownAttemptStatus.KeysPending, pending.Status);
        Assert.Equal(new ushort[] { 0x41 }, pending.PendingVkCodes);
        Assert.Equal(ShutdownPhase.DrainKeys, coordinator.Phase);

        var completed = await coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ShutdownAttemptStatus.Completed, completed.Status);
        Assert.Equal(1, bridgeCalls);
        Assert.Equal(1, backendCalls);
        Assert.Equal(2, drainCalls);
    }

    [Fact]
    public async Task Failed_phase_can_be_retried_without_advancing_later_phases()
    {
        var bridgeCalls = 0;
        var backendCalls = 0;
        var reports = new List<ShutdownPhase>();
        var coordinator = new ResumableShutdownCoordinator(
            () => Task.CompletedTask,
            () =>
            {
                bridgeCalls++;
                return bridgeCalls == 1
                    ? Task.FromException(new InvalidOperationException("example stop failure"))
                    : Task.CompletedTask;
            },
            () => { backendCalls++; return Task.CompletedTask; },
            () => Task.FromResult(new DrainResult([])),
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            (phase, _) => reports.Add(phase));

        var failed = await coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ShutdownAttemptStatus.Failed, failed.Status);
        Assert.Equal(ShutdownPhase.StopBridge, coordinator.Phase);
        Assert.Equal(0, backendCalls);

        var completed = await coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ShutdownAttemptStatus.Completed, completed.Status);
        Assert.Equal(2, bridgeCalls);
        Assert.Equal(1, backendCalls);
        Assert.Equal([ShutdownPhase.StopBridge], reports);
    }

    [Fact]
    public async Task Failed_persistence_phase_is_retried_without_repeating_log_flush()
    {
        var flushCalls = 0;
        var persistCalls = 0;
        var coordinator = new ResumableShutdownCoordinator(
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            () => Task.FromResult(new DrainResult([])),
            () => { flushCalls++; return Task.CompletedTask; },
            () =>
            {
                persistCalls++;
                return persistCalls == 1
                    ? Task.FromException(new IOException("example write failure"))
                    : Task.CompletedTask;
            },
            (_, _) => { });

        var failed = await coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ShutdownAttemptStatus.Failed, failed.Status);
        Assert.Equal(ShutdownPhase.PersistLogs, coordinator.Phase);

        var completed = await coordinator.RunAttemptAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ShutdownAttemptStatus.Completed, completed.Status);
        Assert.Equal(1, flushCalls);
        Assert.Equal(2, persistCalls);
    }

    private static TaskCompletionSource<T> NewCompletion<T>()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

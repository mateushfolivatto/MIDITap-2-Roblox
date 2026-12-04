// AsyncOperationGateTests.cs — 验证关闭后拒绝新操作并等待现有租约
//
// 用受控任务验证并发时序，不启动应用、设备或输入注入
//
// Verifies that closing rejects new work and waits for active leases
// Controlled tasks exercise the race without starting the app, a device or input injection

using MIDITap.Core.Concurrency;
using Xunit;

namespace MIDITap.Core.Tests;

public sealed class AsyncOperationGateTests
{
    [Fact]
    public async Task Device_watcher_callback_cannot_start_after_shutdown_begins()
    {
        var gate = new AsyncOperationGate();
        var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = false;
        var callback = Task.Run(async () =>
        {
            using var lease = gate.TryEnter();
            if (lease is null)
            {
                return;
            }

            callbackEntered.TrySetResult();
            await continueCallback.Task;
            if (!gate.IsClosed)
            {
                started = true;
            }
        });

        await callbackEntered.Task;
        var shutdown = gate.CloseAndWaitAsync();
        continueCallback.TrySetResult();
        await Task.WhenAll(callback, shutdown);

        Assert.False(started);
    }

    [Fact]
    public async Task Restore_finishing_after_shutdown_cannot_enter_a_new_start()
    {
        var gate = new AsyncOperationGate();
        var restore = gate.TryEnter();

        var shutdown = gate.CloseAndWaitAsync();
        var lateStart = gate.TryEnter();

        Assert.Null(lateStart);
        Assert.False(shutdown.IsCompleted);
        restore!.Dispose();
        await shutdown;
    }

    [Fact]
    public async Task Connect_operation_competing_with_stop_is_joined_before_stop_completes()
    {
        var gate = new AsyncOperationGate();
        var connect = gate.TryEnter();

        var stop = gate.CloseAndWaitAsync();
        Assert.False(stop.IsCompleted);
        Assert.Null(gate.TryEnter());

        connect!.Dispose();
        await stop;
        Assert.True(stop.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Start_attempt_after_shutdown_is_rejected()
    {
        var gate = new AsyncOperationGate();
        await gate.CloseAndWaitAsync();

        Assert.Null(gate.TryEnter());
    }

    [Fact]
    public async Task Close_rejects_new_work_and_waits_for_active_work()
    {
        var gate = new AsyncOperationGate();
        using var lease = gate.TryEnter();
        Assert.NotNull(lease);

        var closed = gate.CloseAndWaitAsync();

        Assert.True(gate.IsClosed);
        Assert.Null(gate.TryEnter());
        Assert.False(closed.IsCompleted);

        lease!.Dispose();
        await closed;
    }

    [Fact]
    public async Task Concurrent_close_requests_share_quiescence()
    {
        var gate = new AsyncOperationGate();
        var lease = gate.TryEnter();

        var first = gate.CloseAndWaitAsync();
        var second = gate.CloseAndWaitAsync();

        Assert.Same(first, second);
        lease!.Dispose();
        await first;
    }

    [Fact]
    public async Task Repeated_close_after_quiescence_completes_immediately()
    {
        var gate = new AsyncOperationGate();
        await gate.CloseAndWaitAsync();

        Assert.True(gate.CloseAndWaitAsync().IsCompletedSuccessfully);
        Assert.Null(gate.TryEnter());
    }
}

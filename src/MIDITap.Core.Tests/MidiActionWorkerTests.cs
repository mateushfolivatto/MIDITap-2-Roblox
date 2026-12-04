// 验证队列继续执行、注入结果跟踪与 Drain 完成状态
// 使用模拟注入器覆盖拒绝、未知结果和异常，不调用真实键盘注入 API
//
// Verifies queue continuation, injection outcome tracking and drain completion
// A fake injector covers rejection, unknown outcomes and exceptions without calling the real keyboard injection API

using MIDITap.Core.Keys;
using MIDITap.Core.Midi;
using Xunit;

namespace MIDITap.Core.Tests;

public class MidiActionWorkerTests
{
    [Fact]
    public async Task Worker_continues_after_rejection_and_exception_and_releases_unknown_key_down()
    {
        var outcomes = new Queue<Func<KeyInjectionResult>>(
        [
            () => KeyInjectionResult.Rejected(0, 5),
            () => throw new InvalidOperationException("example injection failure"),
            () => KeyInjectionResult.Accepted(),
        ]);
        var calls = new List<(ushort VkCode, bool Up)>();
        var applied = new List<MidiAction>();
        var failures = new List<(MidiAction Action, Exception Error)>();
        var completion = NewCompletion();
        var worker = new MidiActionWorker(
            (vkCode, up) =>
            {
                calls.Add((vkCode, up));
                return outcomes.Dequeue()();
            },
            applied.Add,
            (action, error) => failures.Add((action, error)));

        worker.Run(
        [
            new MidiAction.KeyDown(0x41),
            new MidiAction.KeyDown(0x42),
            new MidiAction.Broadcast(BroadcastKind.NoteOn, 60),
            new MidiAction.DrainMarker(completion),
        ]);

        Assert.Equal([(0x41, false), (0x42, false), (0x42, true)], calls);
        Assert.Single(applied);
        Assert.Equal(2, failures.Count);
        Assert.Contains("Rejected", failures[0].Error.Message);
        Assert.Equal("example injection failure", failures[1].Error.InnerException?.Message);
        Assert.True((await completion.Task).IsComplete);
    }

    [Fact]
    public void Duplicate_key_down_and_key_up_without_confirmed_press_are_ignored()
    {
        var calls = new List<(ushort VkCode, bool Up)>();
        var worker = CreateWorker((vkCode, up) =>
        {
            calls.Add((vkCode, up));
            return KeyInjectionResult.Accepted();
        });

        worker.Run(
        [
            new MidiAction.KeyUp(0x41),
            new MidiAction.KeyDown(0x42),
            new MidiAction.KeyDown(0x42),
            new MidiAction.KeyUp(0x42),
            new MidiAction.KeyUp(0x42),
        ]);

        Assert.Equal([(0x42, false), (0x42, true)], calls);
    }

    [Fact]
    public async Task Unknown_key_down_is_included_in_drain_release_attempts()
    {
        var calls = new List<(ushort VkCode, bool Up)>();
        var completion = NewCompletion();
        var worker = CreateWorker((vkCode, up) =>
        {
            calls.Add((vkCode, up));
            return up
                ? KeyInjectionResult.Accepted()
                : KeyInjectionResult.Unknown(error: new InvalidOperationException("example unknown result"));
        });

        worker.Run([new MidiAction.KeyDown(0x41), new MidiAction.DrainMarker(completion)]);

        Assert.Equal([(0x41, false), (0x41, true)], calls);
        Assert.True((await completion.Task).IsComplete);
    }

    [Fact]
    public async Task Rejected_key_down_is_not_tracked_as_pressed()
    {
        var calls = new List<(ushort VkCode, bool Up)>();
        var completion = NewCompletion();
        var worker = CreateWorker((vkCode, up) =>
        {
            calls.Add((vkCode, up));
            return KeyInjectionResult.Rejected(0, 5);
        });

        worker.Run(
        [
            new MidiAction.KeyDown(0x41),
            new MidiAction.KeyUp(0x41),
            new MidiAction.DrainMarker(completion),
        ]);

        Assert.Equal([(0x41, false)], calls);
        Assert.True((await completion.Task).IsComplete);
    }

    [Fact]
    public async Task Unknown_or_rejected_key_up_stays_pending_until_a_confirmed_release()
    {
        var outcomes = new Queue<KeyInjectionResult>(
        [
            KeyInjectionResult.Accepted(),
            KeyInjectionResult.Rejected(0, 5),
            KeyInjectionResult.Unknown(error: new InvalidOperationException("example uncertain release")),
            KeyInjectionResult.Accepted(),
        ]);
        var calls = new List<(ushort VkCode, bool Up)>();
        var firstDrain = NewCompletion();
        var secondDrain = NewCompletion();
        var worker = CreateWorker((vkCode, up) =>
        {
            calls.Add((vkCode, up));
            return outcomes.Dequeue();
        });

        worker.Run(
        [
            new MidiAction.KeyDown(0x41),
            new MidiAction.KeyUp(0x41),
            new MidiAction.DrainMarker(firstDrain),
            new MidiAction.DrainMarker(secondDrain),
        ]);

        Assert.Equal([(0x41, false), (0x41, true), (0x41, true), (0x41, true)], calls);
        Assert.Equal(new ushort[] { 0x41 }, (await firstDrain.Task).PendingVkCodes);
        Assert.True((await secondDrain.Task).IsComplete);
    }

    [Fact]
    public async Task Drain_attempts_all_pending_keys_without_relying_on_hash_set_order()
    {
        var releaseAttempts = new Dictionary<ushort, int>();
        var pendingDrain = NewCompletion();
        var retryDrain = NewCompletion();
        var worker = CreateWorker((vkCode, up) =>
        {
            if (!up)
            {
                return KeyInjectionResult.Accepted();
            }

            releaseAttempts.TryGetValue(vkCode, out var attempt);
            releaseAttempts[vkCode] = attempt + 1;
            return attempt == 0
                ? KeyInjectionResult.Rejected(0, 5)
                : KeyInjectionResult.Accepted();
        });

        worker.Run(
        [
            new MidiAction.KeyDown(0x41),
            new MidiAction.KeyDown(0x42),
            new MidiAction.DrainMarker(pendingDrain),
            new MidiAction.DrainMarker(retryDrain),
        ]);

        Assert.Equal(new ushort[] { 0x41, 0x42 }, (await pendingDrain.Task).PendingVkCodes.Order().ToArray());
        Assert.True((await retryDrain.Task).IsComplete);
        Assert.Equal(2, releaseAttempts.Count);
        Assert.All(releaseAttempts.Values, attempts => Assert.Equal(2, attempts));
    }

    [Fact]
    public async Task Drain_signals_completion_after_an_exception_and_continues_with_other_keys()
    {
        var releaseCalls = new List<ushort>();
        var completion = NewCompletion();
        var worker = CreateWorker((vkCode, up) =>
        {
            if (!up)
            {
                return KeyInjectionResult.Accepted();
            }

            releaseCalls.Add(vkCode);
            return vkCode == 0x41
                ? throw new InvalidOperationException("example release failure")
                : KeyInjectionResult.Accepted();
        });

        worker.Run(
        [
            new MidiAction.KeyDown(0x41),
            new MidiAction.KeyDown(0x42),
            new MidiAction.DrainMarker(completion),
        ]);

        Assert.Equal(new ushort[] { 0x41, 0x42 }, releaseCalls.Order().ToArray());
        Assert.Equal(new ushort[] { 0x41 }, (await completion.Task).PendingVkCodes);
    }

    [Fact]
    public async Task Concurrent_worker_run_is_rejected_and_the_original_consumer_can_finish()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var worker = CreateWorker((_, _) =>
        {
            entered.Set();
            release.Wait();
            return KeyInjectionResult.Accepted();
        });

        var firstRun = Task.Run(() => worker.Run([new MidiAction.KeyDown(0x41)]));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        Assert.Throws<InvalidOperationException>(() => worker.Run(Array.Empty<MidiAction>()));
        release.Set();
        await firstRun;

        worker.Run(Array.Empty<MidiAction>());
    }

    private static MidiActionWorker CreateWorker(Func<ushort, bool, KeyInjectionResult> sendKey)
        => new(sendKey, _ => { }, (_, _) => { });

    private static TaskCompletionSource<DrainResult> NewCompletion()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

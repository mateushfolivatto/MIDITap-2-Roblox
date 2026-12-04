// ResumableShutdownCoordinator.cs — 先隔离 MIDI 生产者，再分阶段关闭并保留未完成阶段供重试
//
// 生产者 fence 完成后才停止 Bridge、Backend 并 Drain；每次只推进一个阶段，未完成任务会被复用
//
// Fences MIDI producers before stopping Bridge and Backend and draining keys
// Only one phase advances at a time; incomplete tasks are reused so retries do not duplicate completed work

using MIDITap.Core.Midi;

namespace MIDITap.Core.Concurrency;

public enum ShutdownPhase
{
    FenceMidiProducers,
    StopBridge,
    StopBackend,
    DrainKeys,
    FlushPendingLogs,
    PersistLogs,
    Complete,
}

public enum ShutdownAttemptStatus
{
    Completed,
    TimedOut,
    KeysPending,
    Failed,
}

public sealed record ShutdownAttemptResult(
    ShutdownAttemptStatus Status,
    ShutdownPhase Phase,
    IReadOnlyList<ushort>? PendingVkCodes = null,
    Exception? Error = null);

public sealed class ResumableShutdownCoordinator
{
    private readonly object _gate = new();
    private readonly Func<Task> _fenceMidiProducers;
    private readonly Func<Task> _stopBridge;
    private readonly Func<Task> _stopBackend;
    private readonly Func<Task<DrainResult>> _drainKeys;
    private readonly Func<Task> _flushPendingLogs;
    private readonly Func<Task> _persistLogs;
    private readonly Action<ShutdownPhase, Exception> _reportFailure;
    private Task<ShutdownAttemptResult>? _activeAttempt;
    private Task? _phaseTask;
    private int _phase;

    public ResumableShutdownCoordinator(
        Func<Task> fenceMidiProducers,
        Func<Task> stopBridge,
        Func<Task> stopBackend,
        Func<Task<DrainResult>> drainKeys,
        Func<Task> flushPendingLogs,
        Func<Task> persistLogs,
        Action<ShutdownPhase, Exception> reportFailure)
    {
        _fenceMidiProducers = fenceMidiProducers;
        _stopBridge = stopBridge;
        _stopBackend = stopBackend;
        _drainKeys = drainKeys;
        _flushPendingLogs = flushPendingLogs;
        _persistLogs = persistLogs;
        _reportFailure = reportFailure;
    }

    public ShutdownPhase Phase => (ShutdownPhase)Volatile.Read(ref _phase);

    public Task<ShutdownAttemptResult> RunAttemptAsync(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        lock (_gate)
        {
            if (_activeAttempt is { IsCompleted: false })
            {
                return _activeAttempt;
            }

            _activeAttempt = RunAttemptCoreAsync(timeout);
            return _activeAttempt;
        }
    }

    private async Task<ShutdownAttemptResult> RunAttemptCoreAsync(TimeSpan timeout)
    {
        await Task.Yield();
        while (Phase != ShutdownPhase.Complete)
        {
            var phase = Phase;
            var attempt = phase switch
            {
                ShutdownPhase.FenceMidiProducers => await RunTaskPhaseAsync(
                    phase, _fenceMidiProducers, ShutdownPhase.StopBridge, timeout),
                ShutdownPhase.StopBridge => await RunTaskPhaseAsync(phase, _stopBridge, ShutdownPhase.StopBackend, timeout),
                ShutdownPhase.StopBackend => await RunTaskPhaseAsync(phase, _stopBackend, ShutdownPhase.DrainKeys, timeout),
                ShutdownPhase.DrainKeys => await RunDrainPhaseAsync(timeout),
                ShutdownPhase.FlushPendingLogs => await RunTaskPhaseAsync(phase, _flushPendingLogs, ShutdownPhase.PersistLogs, timeout),
                ShutdownPhase.PersistLogs => await RunTaskPhaseAsync(phase, _persistLogs, ShutdownPhase.Complete, timeout),
                _ => new ShutdownAttemptResult(ShutdownAttemptStatus.Completed, ShutdownPhase.Complete),
            };

            if (attempt is not null)
            {
                return attempt;
            }
        }

        return new ShutdownAttemptResult(ShutdownAttemptStatus.Completed, ShutdownPhase.Complete);
    }

    private async Task<ShutdownAttemptResult?> RunTaskPhaseAsync(
        ShutdownPhase phase,
        Func<Task> operation,
        ShutdownPhase next,
        TimeSpan timeout)
    {
        if (_phaseTask is null)
        {
            try
            {
                _phaseTask = operation();
            }
            catch (Exception error)
            {
                ReportFailure(phase, error);
                return new ShutdownAttemptResult(ShutdownAttemptStatus.Failed, phase, Error: error);
            }
        }
        var wait = await WaitForPhaseAsync(_phaseTask, phase, timeout);
        if (wait is not null)
        {
            return wait;
        }

        _phaseTask = null;
        SetPhase(next);
        return null;
    }

    private async Task<ShutdownAttemptResult?> RunDrainPhaseAsync(TimeSpan timeout)
    {
        var drainTask = _phaseTask as Task<DrainResult>;
        if (drainTask is null)
        {
            try
            {
                drainTask = _drainKeys();
                _phaseTask = drainTask;
            }
            catch (Exception error)
            {
                ReportFailure(ShutdownPhase.DrainKeys, error);
                return new ShutdownAttemptResult(ShutdownAttemptStatus.Failed, ShutdownPhase.DrainKeys, Error: error);
            }
        }

        var wait = await WaitForPhaseAsync(drainTask, ShutdownPhase.DrainKeys, timeout);
        if (wait is not null)
        {
            return wait;
        }

        var result = await drainTask;
        _phaseTask = null;
        if (!result.IsComplete)
        {
            return new ShutdownAttemptResult(
                ShutdownAttemptStatus.KeysPending,
                ShutdownPhase.DrainKeys,
                result.PendingVkCodes.ToArray());
        }

        SetPhase(ShutdownPhase.FlushPendingLogs);
        return null;
    }

    private async Task<ShutdownAttemptResult?> WaitForPhaseAsync(Task task, ShutdownPhase phase, TimeSpan timeout)
    {
        if (await Task.WhenAny(task, Task.Delay(timeout)) != task)
        {
            return new ShutdownAttemptResult(ShutdownAttemptStatus.TimedOut, phase);
        }

        try
        {
            await task;
            return null;
        }
        catch (Exception error)
        {
            _phaseTask = null;
            ReportFailure(phase, error);
            return new ShutdownAttemptResult(ShutdownAttemptStatus.Failed, phase, Error: error);
        }
    }

    private void ReportFailure(ShutdownPhase phase, Exception error)
    {
        try
        {
            _reportFailure(phase, error);
        }
        catch (Exception reportError)
        {
            Console.Error.WriteLine($"[miditap.shutdown] Failure reporter threw: {reportError}");
        }
    }

    private void SetPhase(ShutdownPhase phase) => Volatile.Write(ref _phase, (int)phase);
}

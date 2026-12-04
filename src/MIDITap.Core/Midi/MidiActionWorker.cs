// MidiActionWorker.cs — 按队列顺序执行 MIDI 动作，并跟踪需要释放的按键
//
// 注入结果未知时保留按键状态；只有确认 KeyUp 成功后才清除此状态
// 同一实例只允许一个队列消费者运行
//
// Executes MIDI actions in queue order and tracks keys that still need release
// Unknown injection outcomes retain key state; only a confirmed KeyUp clears it
// One queue consumer may run on an instance at a time

using MIDITap.Core.Keys;

namespace MIDITap.Core.Midi;

public sealed class MidiActionWorker
{
    private readonly Func<ushort, bool, KeyInjectionResult> _sendKey;
    private readonly Action<MidiAction> _applyOtherAction;
    private readonly Action<MidiAction, Exception> _reportFailure;
    private readonly HashSet<ushort> _keysNeedingRelease = [];
    private int _isRunning;

    public MidiActionWorker(
        Func<ushort, bool, KeyInjectionResult> sendKey,
        Action<MidiAction> applyOtherAction,
        Action<MidiAction, Exception> reportFailure)
    {
        _sendKey = sendKey;
        _applyOtherAction = applyOtherAction;
        _reportFailure = reportFailure;
    }

    /// <summary>按顺序处理动作源，直到队列完成；同一实例不接受并行消费者
    /// Processes the action source in order until it completes; one instance rejects concurrent consumers</summary>
    public void Run(IEnumerable<MidiAction> actions)
    {
        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
        {
            throw new InvalidOperationException("MidiActionWorker already has an active consumer");
        }

        try
        {
            foreach (var action in actions)
            {
                try
                {
                    Process(action);
                }
                catch (Exception error)
                {
                    ReportFailure(action, error);
                }
            }
        }
        finally
        {
            Volatile.Write(ref _isRunning, 0);
        }
    }

    private void Process(MidiAction action)
    {
        switch (action)
        {
            case MidiAction.KeyDown keyDown:
                Press(keyDown);
                break;
            case MidiAction.KeyUp keyUp:
                Release(keyUp);
                break;
            case MidiAction.DrainMarker marker:
                Drain(marker);
                break;
            default:
                _applyOtherAction(action);
                break;
        }
    }

    private void Press(MidiAction.KeyDown action)
    {
        if (_keysNeedingRelease.Contains(action.VkCode))
        {
            return;
        }

        var result = TrySend(action, action.VkCode, up: false);
        if (result.Status is KeyInjectionStatus.Accepted or KeyInjectionStatus.Unknown)
        {
            _keysNeedingRelease.Add(action.VkCode);
        }
    }

    private void Release(MidiAction.KeyUp action)
    {
        if (!_keysNeedingRelease.Contains(action.VkCode))
        {
            return;
        }

        var result = TrySend(action, action.VkCode, up: true);
        if (result.Status == KeyInjectionStatus.Accepted)
        {
            _keysNeedingRelease.Remove(action.VkCode);
        }
    }

    private void Drain(MidiAction.DrainMarker marker)
    {
        try
        {
            foreach (var vkCode in _keysNeedingRelease.ToArray())
            {
                var result = TrySend(marker, vkCode, up: true);
                if (result.Status == KeyInjectionStatus.Accepted)
                {
                    _keysNeedingRelease.Remove(vkCode);
                }
            }
        }
        finally
        {
            try
            {
                marker.Completion.TrySetResult(new DrainResult(_keysNeedingRelease.ToArray()));
            }
            catch (Exception error)
            {
                ReportFailure(marker, error);
                marker.Completion.TrySetException(error);
            }
        }
    }

    private KeyInjectionResult TrySend(MidiAction action, ushort vkCode, bool up)
    {
        KeyInjectionResult result;
        try
        {
            result = _sendKey(vkCode, up);
        }
        catch (Exception error)
        {
            result = KeyInjectionResult.Unknown(error: error);
        }

        if (result.Status != KeyInjectionStatus.Accepted)
        {
            var detail = result.Error?.ToString()
                ?? $"SendInput returned {result.SentCount}; last error: {result.Win32ErrorCode?.ToString() ?? "unavailable"}";
            ReportFailure(action, new InvalidOperationException(
                $"Key {(up ? "release" : "press")} for VK 0x{vkCode:X2} was {result.Status}: {detail}",
                result.Error));
        }

        return result;
    }

    private void ReportFailure(MidiAction action, Exception error)
    {
        try
        {
            _reportFailure(action, error);
        }
        catch (Exception reportError)
        {
            Console.Error.WriteLine($"[miditap.keyboard] Failure reporter threw: {reportError}");
        }
    }
}

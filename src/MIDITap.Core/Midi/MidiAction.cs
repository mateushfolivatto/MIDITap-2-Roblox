// MidiAction.cs — 纯音符状态机产生的副作用
//
// 按键与广播事件不在这里直接执行，而是作为动作返回
// 这样状态机可以脱离 MIDI 设备与 Windows 输入栈做单测
// 返回的动作由调用方执行：发送按键、广播事件
//
// Side effects produced by the pure note state machine
// Keys and broadcast events are not sent from here
// They are returned as actions
// The state machine is therefore unit-testable without a MIDI device or the Windows input stack
// The caller applies them: sending keys, broadcasting events

namespace MIDITap.Core.Midi;

/// <summary>广播事件种类 / Broadcast event kinds</summary>
public enum BroadcastKind
{
    NoteOn,
    NoteOff,
    DuplicateOn,
    UnexpectedOff,
}

/// <summary>一次状态转移之后需要执行的副作用 / A side effect to perform after one state transition</summary>
public abstract record MidiAction
{
    /// <summary>按下虚拟键
    /// Send a key-down for the virtual-key code</summary>
    public sealed record KeyDown(ushort VkCode) : MidiAction;

    /// <summary>抬起虚拟键
    /// Send a key-up for the virtual-key code</summary>
    public sealed record KeyUp(ushort VkCode) : MidiAction;

    /// <summary>
    /// 向 UI 广播事件
    ///
    /// Broadcasts an event to the UI
    /// </summary>
    public sealed record Broadcast(BroadcastKind Kind, byte Note, byte Velocity = 0, string? Key = null) : MidiAction;

    /// <summary>
    /// 注入队列的清空标记：工作线程处理到它时已尝试释放所有待释放的按键
    /// 完成结果保留仍未确认释放的 VK，等待方可据此决定是否继续关闭
    ///
    /// A drain marker for the injection queue
    /// When the worker reaches it, every pending key has had a release attempt
    /// The result lists keys whose release is still unconfirmed so the caller can decide whether to continue closing
    /// </summary>
    public sealed record DrainMarker(TaskCompletionSource<DrainResult> Completion) : MidiAction;
}

/// <summary>一次 Drain 尝试后仍未确认释放的按键
/// Keys whose release is still unconfirmed after one drain attempt</summary>
public sealed record DrainResult(IReadOnlyList<ushort> PendingVkCodes)
{
    public bool IsComplete => PendingVkCodes.Count == 0;
}

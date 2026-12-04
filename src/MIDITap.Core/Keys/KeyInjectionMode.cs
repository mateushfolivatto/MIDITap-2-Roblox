// KeyInjectionMode.cs — 选择 MIDI 工作线程使用的键盘注入方式
// Virtual Key 是默认方式。选择器接收 sender 委托，因此路由测试不需要发送真实输入
//
// KeyInjectionMode.cs — selects the keyboard injection method used by the MIDI worker
// Virtual Key is the default. Sender delegates keep routing tests independent of real input injection

namespace MIDITap.Core.Keys;

public enum KeyInjectionMode
{
    VirtualKey,
    ScanCode,
}

public static class KeyInjectionSenderSelector
{
    public static Func<ushort, bool, KeyInjectionResult> Select(
        KeyInjectionMode mode,
        Func<ushort, bool, KeyInjectionResult> virtualKeySender,
        Func<ushort, bool, KeyInjectionResult> scanCodeSender)
    {
        ArgumentNullException.ThrowIfNull(virtualKeySender);
        ArgumentNullException.ThrowIfNull(scanCodeSender);

        return mode switch
        {
            KeyInjectionMode.VirtualKey => virtualKeySender,
            KeyInjectionMode.ScanCode => scanCodeSender,
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported keyboard injection mode"),
        };
    }
}

// ScanCodeKeyInjector.cs — 实验性地通过 Win32 SendInput 和扫描码模拟键盘输入
//
// 此实现与 KeyInjector 并存，供后续实验比较；当前 MIDI 工作线程仍调用 KeyInjector
// MapVirtualKey 的扩展映射会在返回值中携带 E0 或 E1 前缀
// SendInput 的扫描码模式只用 wScan 与扩展键标志表达单个扫描码，因此 E1 映射会明确拒绝
//
// Experimental keyboard input through Win32 SendInput using scan codes
// This implementation sits beside KeyInjector for comparison; the current MIDI worker still calls KeyInjector
// The extended MapVirtualKey mapping carries an E0 or E1 prefix in its result
// SendInput scan-code mode represents one scan code through wScan and the extended-key flag, so E1 mappings are rejected explicitly

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MIDITap.Core.Keys;

public static class ScanCodeKeyInjector
{
    private const uint InputKeyboard = 1;
    private const uint MapVkToVscEx = 4;
    private const uint KeyeventfExtendedKey = 0x0001;
    private const uint KeyeventfKeyup = 0x0002;
    private const uint KeyeventfScancode = 0x0008;

    /// <summary>
    /// 用于纯单元测试及注入调用的键盘输入字段
    ///
    /// Keyboard input fields used by unit tests and the injection call
    /// </summary>
    public readonly record struct KeyEventData(ushort VkCode, ushort ScanCode, uint Flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW", SetLastError = true)]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("kernel32.dll")]
    private static extern uint GetTickCount();

    /// <summary>
    /// 将 MapVirtualKey 的 MAPVK_VK_TO_VSC_EX 结果转换为可测试的键盘事件字段
    /// E1 前缀表示此键不适合由单个 KEYEVENTF_SCANCODE 事件表达
    ///
    /// Converts a MAPVK_VK_TO_VSC_EX result into testable keyboard event fields
    /// An E1 prefix identifies a key that cannot be represented by one KEYEVENTF_SCANCODE event
    /// </summary>
    public static KeyEventData CreateKeyEventData(ushort vkCode, bool up, uint mappedScanCode)
    {
        var prefix = (mappedScanCode >> 8) & 0xFF;
        var scanCode = (ushort)(mappedScanCode & 0xFF);

        if (scanCode == 0)
        {
            throw new InvalidOperationException($"Virtual key 0x{vkCode:X2} has no scan-code mapping");
        }

        if (prefix == 0xE1)
        {
            throw new NotSupportedException($"Virtual key 0x{vkCode:X2} maps to an E1 scan-code sequence");
        }

        if (prefix is not (0 or 0xE0))
        {
            throw new InvalidOperationException($"Virtual key 0x{vkCode:X2} returned an unknown scan-code prefix");
        }

        var flags = KeyeventfScancode;
        if (prefix == 0xE0)
        {
            flags |= KeyeventfExtendedKey;
        }

        if (up)
        {
            flags |= KeyeventfKeyup;
        }

        return new KeyEventData(0, scanCode, flags);
    }

    /// <summary>发送一个扫描码按下（up = false）或抬起（up = true）事件
    /// Send one scan-code key-down/up event</summary>
    public static void SendKey(ushort vkCode, bool up)
    {
        var mappedScanCode = MapVirtualKey(vkCode, MapVkToVscEx);
        var keyEvent = CreateKeyEventData(vkCode, up, mappedScanCode);
        var sent = SendInputEvent(keyEvent, out var lastError);
        if (sent == 0)
        {
            throw new Win32Exception(lastError, $"SendInput sent {sent} of 1 scan-code keyboard event");
        }

        if (sent != 1)
        {
            throw new InvalidOperationException($"SendInput sent {sent} of 1 scan-code keyboard event");
        }
    }

    /// <summary>
    /// 发送扫描码事件并按 worker 合同返回注入结果
    ///
    /// Sends a scan-code event using the worker's result contract
    /// </summary>
    public static KeyInjectionResult SendKeyWithResult(ushort vkCode, bool up)
    {
        KeyEventData keyEvent;
        try
        {
            var mappedScanCode = MapVirtualKey(vkCode, MapVkToVscEx);
            keyEvent = CreateKeyEventData(vkCode, up, mappedScanCode);
        }
        catch (InvalidOperationException)
        {
            return KeyInjectionResult.Rejected(0);
        }
        catch (NotSupportedException)
        {
            return KeyInjectionResult.Rejected(0);
        }
        catch (Exception error)
        {
            return KeyInjectionResult.Unknown(error: error);
        }

        try
        {
            var sent = SendInputEvent(keyEvent, out var lastError);
            if (sent == 1)
            {
                return KeyInjectionResult.Accepted();
            }

            return sent == 0
                ? KeyInjectionResult.Rejected(sent, lastError)
                : KeyInjectionResult.Unknown(sent);
        }
        catch (Exception error)
        {
            return KeyInjectionResult.Unknown(error: error);
        }
    }

    private static uint SendInputEvent(KeyEventData keyEvent, out int lastError)
    {
        var input = new INPUT
        {
            type = InputKeyboard,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = keyEvent.VkCode,
                    wScan = keyEvent.ScanCode,
                    dwFlags = keyEvent.Flags,
                    time = GetTickCount(),
                    dwExtraInfo = 0,
                },
            },
        };

        var sent = SendInput(1, [input], Marshal.SizeOf<INPUT>());
        lastError = sent == 0 ? Marshal.GetLastWin32Error() : 0;
        return sent;
    }
}

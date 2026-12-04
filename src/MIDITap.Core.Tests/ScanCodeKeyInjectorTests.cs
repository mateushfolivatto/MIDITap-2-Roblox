// 测试扫描码映射结果与 SendInput 键盘事件标志，不调用真实注入 API
// 覆盖普通键、E0 扩展键、E1 序列及无效映射
//
// Tests scan-code mapping results and SendInput keyboard event flags without calling the real injection API
// Covers ordinary keys, E0 extended keys, E1 sequences and invalid mappings

using MIDITap.Core.Keys;
using Xunit;

namespace MIDITap.Core.Tests;

public class ScanCodeKeyInjectorTests
{
    [Fact]
    public void Ordinary_key_uses_scan_code_and_scancode_flag()
    {
        var result = ScanCodeKeyInjector.CreateKeyEventData(0x41, up: false, mappedScanCode: 0x001E);

        Assert.Equal((ushort)0, result.VkCode);
        Assert.Equal((ushort)0x1E, result.ScanCode);
        Assert.Equal(0x0008u, result.Flags);
    }

    [Fact]
    public void E0_key_sets_extended_flag_for_key_down_and_up()
    {
        var down = ScanCodeKeyInjector.CreateKeyEventData(0x25, up: false, mappedScanCode: 0xE04B);
        var up = ScanCodeKeyInjector.CreateKeyEventData(0x25, up: true, mappedScanCode: 0xE04B);

        Assert.Equal((ushort)0, down.VkCode);
        Assert.Equal((ushort)0x4B, down.ScanCode);
        Assert.Equal(0x0009u, down.Flags);
        Assert.Equal(0x000Bu, up.Flags);
    }

    [Fact]
    public void E1_mapping_is_rejected_as_a_sequence()
    {
        Assert.Throws<NotSupportedException>(() =>
            ScanCodeKeyInjector.CreateKeyEventData(0x13, up: false, mappedScanCode: 0xE11D));
    }

    [Fact]
    public void Missing_scan_code_mapping_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ScanCodeKeyInjector.CreateKeyEventData(0x41, up: false, mappedScanCode: 0));
    }
}

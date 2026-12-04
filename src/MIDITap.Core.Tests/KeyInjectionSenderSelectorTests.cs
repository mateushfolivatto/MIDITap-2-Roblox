// 测试注入方式选择只路由到对应 sender，不调用真实 SendInput
//
// Tests verify mode routing with fake senders and do not call real SendInput

using MIDITap.Core.Keys;
using Xunit;

namespace MIDITap.Core.Tests;

public sealed class KeyInjectionSenderSelectorTests
{
    [Theory]
    [InlineData(KeyInjectionMode.VirtualKey)]
    [InlineData(KeyInjectionMode.ScanCode)]
    public void Select_returns_the_sender_for_the_requested_mode(KeyInjectionMode mode)
    {
        Func<ushort, bool, KeyInjectionResult> virtualKeySender = (_, _) => KeyInjectionResult.Accepted();
        Func<ushort, bool, KeyInjectionResult> scanCodeSender = (_, _) => KeyInjectionResult.Rejected(0);

        var selected = KeyInjectionSenderSelector.Select(mode, virtualKeySender, scanCodeSender);

        Assert.Same(mode == KeyInjectionMode.VirtualKey ? virtualKeySender : scanCodeSender, selected);
    }

    [Fact]
    public void Select_rejects_an_unknown_mode()
    {
        Func<ushort, bool, KeyInjectionResult> sender = (_, _) => KeyInjectionResult.Accepted();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            KeyInjectionSenderSelector.Select((KeyInjectionMode)99, sender, sender));
    }
}

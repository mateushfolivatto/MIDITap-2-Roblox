// KeyInjectionResult.cs — 明确描述按键事件是否被接受或结果是否未知
//
// 未知结果必须保留为可能按下，以便后续释放路径进行协调
//
// Describes whether a key event was accepted or its outcome is unknown
// An unknown result stays potentially pressed so a later release path can reconcile it

namespace MIDITap.Core.Keys;

public enum KeyInjectionStatus
{
    Unknown,
    Accepted,
    Rejected,
}

public readonly record struct KeyInjectionResult(
    KeyInjectionStatus Status,
    uint SentCount = 0,
    int? Win32ErrorCode = null,
    Exception? Error = null)
{
    public static KeyInjectionResult Accepted() => new(KeyInjectionStatus.Accepted, 1);

    public static KeyInjectionResult Rejected(uint sentCount, int? win32ErrorCode = null)
        => new(KeyInjectionStatus.Rejected, sentCount, win32ErrorCode);

    public static KeyInjectionResult Unknown(
        uint sentCount = 0,
        int? win32ErrorCode = null,
        Exception? error = null)
        => new(KeyInjectionStatus.Unknown, sentCount, win32ErrorCode, error);
}

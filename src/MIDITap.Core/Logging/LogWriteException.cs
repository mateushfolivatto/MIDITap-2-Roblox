// LogWriteException.cs — 把尚未成功落盘的日志写入失败传给关闭协调器
//
// 该异常包含底层写入错误，使调用方可以报告失败并在下一次关闭尝试中重试
//
// Carries log write failures that have not reached disk to the shutdown coordinator
// The inner error supports reporting the failure and retrying it during a later shutdown attempt

namespace MIDITap.Core.Logging;

public sealed class LogWriteException(string message, Exception innerException)
    : IOException(message, innerException)
{
}

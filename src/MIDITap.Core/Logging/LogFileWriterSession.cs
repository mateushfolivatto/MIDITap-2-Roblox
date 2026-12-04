// LogFileWriterSession.cs — 关闭日志生产入口后再完成文件写入
//
// Append 与完成操作通过租约同步，已接受的日志行会先入写入队列，再结束写入器
//
// Closes log producer admission before completing file writes
// Leases serialize append acceptance with completion so accepted lines enter the writer queue first

using MIDITap.Core.Concurrency;

namespace MIDITap.Core.Logging;

public sealed class LogFileWriterSession : IDisposable, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly AsyncOperationGate _appendOperations = new();
    private readonly LogFileWriter _writer;
    private Task? _persistTask;

    public LogFileWriterSession(LogFileWriter writer) => _writer = writer;

    /// <summary>若尚未开始完成，则接受日志行 / Accepts a line until completion starts</summary>
    public bool Append(string line)
    {
        using var operation = _appendOperations.TryEnter();
        return operation is not null && _writer.TryAppend(line);
    }

    /// <summary>完成队列写入；失败后再次调用会重试未成功写入的行 / Completes queued writes and retries pending lines on a later call after failure</summary>
    public Task PersistAsync()
    {
        lock (_gate)
        {
            if (_persistTask is { IsCompleted: false })
            {
                return _persistTask;
            }
            if (_persistTask is { IsFaulted: true } or { IsCanceled: true })
            {
                _persistTask = _writer.RetryFailedWritesAsync();
                return _persistTask;
            }

            _persistTask ??= CompleteAsyncCore();
            return _persistTask;
        }
    }

    private async Task CompleteAsyncCore()
    {
        await _appendOperations.CloseAndWaitAsync().ConfigureAwait(false);
        await _writer.CompleteAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        try
        {
            PersistAsync().Wait(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // 写入失败或超时后保留未完成行，供异步关闭路径重试
            //
            // A failed or timed-out write remains available for an explicit later retry
        }
    }

    public ValueTask DisposeAsync() => new(PersistAsync());
}

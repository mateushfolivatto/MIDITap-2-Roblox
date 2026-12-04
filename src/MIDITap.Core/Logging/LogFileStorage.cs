// LogFileStorage.cs — 把文件操作集中到可验证的追加与回滚边界
//
// 每个会话文件由单个 writer 使用；测试可替换存储以注入写入和截断失败
//
// Keeps file operations behind a verifiable append and rollback boundary
// Each session file has one writer, and tests can replace storage to inject write and truncate failures

namespace MIDITap.Core.Logging;

internal interface ILogFileStorage
{
    long GetLength(string path);

    void Append(string path, long expectedLength, byte[] bytes);

    void SetLength(string path, long length);
}

internal sealed class LogFileLengthChangedException : IOException
{
    public LogFileLengthChangedException()
        : base("The log file length changed before the append")
    {
    }
}

internal sealed class PhysicalLogFileStorage : ILogFileStorage
{
    public long GetLength(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    public void Append(string path, long expectedLength, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        if (stream.Length != expectedLength)
        {
            throw new LogFileLengthChangedException();
        }

        stream.Position = expectedLength;
        stream.Write(bytes);
        stream.Flush();
    }

    public void SetLength(string path, long length)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        stream.SetLength(length);
        stream.Flush();
    }
}

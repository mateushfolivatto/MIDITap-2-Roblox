// AsyncOperationGate.cs — 阻止新操作并等待已登记的异步操作结束
//
// 关闭先拒绝新租约，再等待已有租约释放，使拥有者能够在最终清理前停止其生产者
//
// Closes admission to new operations and waits for already registered work to finish
// Owners can stop their producers before running final cleanup

namespace MIDITap.Core.Concurrency;

public sealed class AsyncOperationGate
{
    private readonly object _gate = new();
    private TaskCompletionSource? _quiesced;
    private int _activeOperations;
    private bool _isClosed;

    public bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _isClosed;
            }
        }
    }

    public IDisposable? TryEnter()
    {
        lock (_gate)
        {
            if (_isClosed)
            {
                return null;
            }

            _activeOperations++;
            return new Lease(this);
        }
    }

    public Task CloseAndWaitAsync()
    {
        lock (_gate)
        {
            _isClosed = true;
            if (_activeOperations == 0)
            {
                return Task.CompletedTask;
            }

            _quiesced ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _quiesced.Task;
        }
    }

    private void Exit()
    {
        TaskCompletionSource? quiesced = null;
        lock (_gate)
        {
            _activeOperations--;
            if (_isClosed && _activeOperations == 0)
            {
                quiesced = _quiesced;
            }
        }

        quiesced?.TrySetResult();
    }

    private sealed class Lease(AsyncOperationGate owner) : IDisposable
    {
        private AsyncOperationGate? _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Exit();
    }
}

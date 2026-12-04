// BridgeSessionIdentity.cs — distingue a sessão atual de finalizações atrasadas
//
// O watcher pode terminar depois de uma reconexão; só a identidade atual pode limpar seu estado
//
// Distinguishes the current session from delayed finalization
// A watcher can finish after reconnecting, and only the current identity may clear its state

namespace MIDITap.Core.Bridge;

public sealed class BridgeSessionIdentity
{
    private readonly object _gate = new();
    private object? _current;

    public void SetCurrent(object session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            _current = session;
        }
    }

    public bool IsCurrent(object session)
    {
        lock (_gate)
        {
            return ReferenceEquals(_current, session);
        }
    }

    public bool TryFinish(object session)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_current, session))
            {
                return false;
            }

            _current = null;
            return true;
        }
    }
}

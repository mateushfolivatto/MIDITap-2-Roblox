// BridgeSessionIdentityTests.cs — verifica que uma sessão atrasada não finaliza a atual
//
// Verifies that a delayed session cannot finish the current one

using MIDITap.Core.Bridge;
using Xunit;

namespace MIDITap.Core.Tests;

public sealed class BridgeSessionIdentityTests
{
    [Fact]
    public async Task Older_session_finishing_after_new_session_started_is_ignored()
    {
        var identity = new BridgeSessionIdentity();
        var oldSession = new object();
        var newSession = new object();
        var finishOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        identity.SetCurrent(oldSession);

        var oldCompletion = Task.Run(async () =>
        {
            await finishOld.Task;
            return identity.TryFinish(oldSession);
        });

        identity.SetCurrent(newSession);
        finishOld.SetResult();

        Assert.False(await oldCompletion);
        Assert.True(identity.IsCurrent(newSession));
        Assert.True(identity.TryFinish(newSession));
        Assert.False(identity.IsCurrent(newSession));
    }
}

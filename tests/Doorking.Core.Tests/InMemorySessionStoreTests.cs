using Doorking.Core.Auth;
using Xunit;

namespace Doorking.Core.Tests;

public sealed class InMemorySessionStoreTests
{
    [Fact]
    public async Task UpdateAsync_ConcurrentUpdatesAreAtomicAndPreserveAllChanges()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            CachedUserName: ""));

        const int workers = 64;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, workers).Select(async _ =>
        {
            await start.Task;
            await store.UpdateAsync(current => current with
            {
                CachedUserName = (current.CachedUserName ?? string.Empty) + "x",
            });
        }).ToArray();

        start.SetResult();
        await Task.WhenAll(tasks);

        Assert.Equal(workers, store.Current.CachedUserName?.Length);
    }

    [Fact]
    public async Task ClearAuthAsync_ClearsAuthTokensAndCachedSummaryFields()
    {
        var store = new InMemorySessionStore(new SessionState(
            ServerUrl: "https://gate.example.com",
            Token: "dks_secret_token",
            LastGatePhone: "5550100",
            Theme: AppThemePreference.Dark,
            WindowsHelloLockEnabled: true,
            BiometricKeyId: "bio-key-1",
            CachedUserEmail: "user@example.com",
            CachedUserName: "Alice",
            CachedUserIsResidentOnly: false,
            CachedUserHasPortalUnit: true,
            CachedGateName: "Main Gate",
            CachedGateSiteName: "Oakridge",
            CachedGateRole: "admin",
            CachedGatePortalOnly: false));

        await store.ClearAuthAsync();

        var state = store.Current;
        Assert.Equal("https://gate.example.com", state.ServerUrl);
        Assert.Equal(AppThemePreference.Dark, state.Theme);
        Assert.True(state.WindowsHelloLockEnabled);

        Assert.Null(state.Token);
        Assert.Null(state.LastGatePhone);
        Assert.Null(state.BiometricKeyId);
        Assert.Null(state.CachedUserEmail);
        Assert.Null(state.CachedUserName);
        Assert.Null(state.CachedUserIsResidentOnly);
        Assert.Null(state.CachedUserHasPortalUnit);
        Assert.Null(state.CachedGateName);
        Assert.Null(state.CachedGateSiteName);
        Assert.Null(state.CachedGateRole);
        Assert.Null(state.CachedGatePortalOnly);
    }
}

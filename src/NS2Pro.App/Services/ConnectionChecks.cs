using NS2Pro.Core;

namespace NS2Pro.App.Services;

// Both startup and the isolated WinUI tests pass through the same selection and error routing.
internal sealed record ConnectionChecks(
    Func<CancellationToken, Task> Platform,
    Func<CancellationToken, Task<bool>> Enhanced,
    Func<CancellationToken, Task<EnvironmentItem>> Common)
{
    internal async Task<GameOutputMode> SelectAsync(GameOutputMode requested, CancellationToken token)
    {
        var enhanced = await ConnectionPreparation.RunAsync(requested == GameOutputMode.DualSenseExperimental,
            Platform, Enhanced, ct => RequireCommonAsync(Common, ct), token);
        return enhanced ? GameOutputMode.DualSenseExperimental : GameOutputMode.Xbox;
    }

    internal static async Task RequireCommonAsync(Func<CancellationToken, Task<EnvironmentItem>> check, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var driver = await check(token);
        token.ThrowIfCancellationRequested();
        if (!driver.Ready) throw new ConnectionFailure(driver.Detail, driver.Remedy);
    }
}

internal sealed class ConnectionFailure(string message, ConnectionRemedy remedy, Exception? cause = null) : IOException(message, cause)
{
    public ConnectionRemedy Remedy { get; } = remedy;
}

internal sealed class GameOutputSession(GameOutputMode mode, IGameOutput output, EnhancedAudioGuard? audio = null) : IAsyncDisposable
{
    public GameOutputMode Mode => mode;
    public IGameOutput Output => output;
    public EnhancedAudioGuard? Audio => audio;

    public async ValueTask DisposeAsync()
    {
        // Windows may change defaults as the virtual device is unplugged.
        try { output.Dispose(); }
        finally { if (audio is not null) await audio.DisposeAsync(); }
    }
}

internal sealed record GameOutputFactory(Func<IGameOutput> Common, Func<CancellationToken, Task<GameOutputSession>> Enhanced)
{
    // Limit fallback to opening an output. Once returned, this session owns the same
    // device for all input, feedback and teardown, even if the backend later fails.
    public async Task<GameOutputSession> OpenAsync(GameOutputMode mode, Func<CancellationToken, Task<EnvironmentItem>> checkCommon,
        CancellationToken token)
    {
        try { return await CreateAsync(mode, token); }
        catch (ConnectionFailure) when (mode == GameOutputMode.DualSenseExperimental) {
            await ConnectionChecks.RequireCommonAsync(checkCommon, token);
            return await CreateAsync(GameOutputMode.Xbox, token);
        }
    }

    public async Task<GameOutputSession> CreateAsync(GameOutputMode mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool enhanced = mode == GameOutputMode.DualSenseExperimental;
        try {
            var session = enhanced ? await Enhanced(token) : new GameOutputSession(GameOutputMode.Xbox, Common());
            if (token.IsCancellationRequested) {
                await session.DisposeAsync();
                token.ThrowIfCancellationRequested();
            }
            return session;
        }
        catch (Exception error) {
            token.ThrowIfCancellationRequested();
            var remedy = enhanced ? ConnectionRemedy.Enhancement :
                error is MissingDriverException ? ConnectionRemedy.Driver : ConnectionRemedy.Diagnostics;
            var detail = error is TimeoutException or OperationCanceledException ? "虚拟手柄初始化超时。" : error.Message;
            throw new ConnectionFailure(detail, remedy, error);
        }
    }
}

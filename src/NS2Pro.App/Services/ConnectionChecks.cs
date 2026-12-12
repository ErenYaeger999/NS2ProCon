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
            Platform, Enhanced, async ct => {
                var driver = await Common(ct);
                if (!driver.Ready) throw new ConnectionFailure(driver.Detail, driver.Remedy);
            }, token);
        return enhanced ? GameOutputMode.DualSenseExperimental : GameOutputMode.Xbox;
    }
}

internal sealed class ConnectionFailure(string message, ConnectionRemedy remedy, Exception? cause = null) : IOException(message, cause)
{
    public ConnectionRemedy Remedy { get; } = remedy;
}

internal sealed record GameOutputFactory(Func<IGameOutput> Common, Func<CancellationToken, Task<IGameOutput>> Enhanced)
{
    public async Task<IGameOutput> CreateAsync(GameOutputMode mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool enhanced = mode == GameOutputMode.DualSenseExperimental;
        try { return enhanced ? await Enhanced(token) : Common(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) {
            var remedy = enhanced ? ConnectionRemedy.Enhancement :
                error is MissingDriverException ? ConnectionRemedy.Driver : ConnectionRemedy.Diagnostics;
            var detail = error is TimeoutException or OperationCanceledException ? "虚拟手柄初始化超时。" : error.Message;
            throw new ConnectionFailure(detail, remedy, error);
        }
    }
}

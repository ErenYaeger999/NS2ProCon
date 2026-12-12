using NS2Pro.Core;

namespace NS2Pro.App.Services;

/// <summary>One physical press and release, observed under the owning input pump's lock.</summary>
internal sealed class RearButtonCapture(Action<RearButtonCapture> cancel) : IDisposable
{
    private readonly TaskCompletionSource<RearButtonTarget> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action<RearButtonCapture>? cancelPending = cancel;
    private bool armed;
    private RearButtonTarget candidate;
    public Task<RearButtonTarget> Result => result.Task;

    internal static bool Released(ControllerInput input) =>
        input.RightButtons == 0 && input.LeftButtons == 0 && (input.ExtraButtons & 0x1f) == 0;

    internal RearButtonTarget Observe(ControllerInput input)
    {
        if (Released(input)) {
            armed = true;
            return candidate;
        }
        if (!armed) return RearButtonTarget.None;
        var key = ControllerProtocol.SingleButton(input);
        if (key == RearButtonTarget.None || (candidate != RearButtonTarget.None && candidate != key)) {
            // Ignore a chord in its entirety, including its last held key.
            armed = false;
            candidate = RearButtonTarget.None;
        } else candidate = key;
        return RearButtonTarget.None;
    }

    internal void Complete(RearButtonTarget key)
    {
        result.TrySetResult(key);
        Interlocked.Exchange(ref cancelPending, null);
    }

    public void Dispose() => Interlocked.Exchange(ref cancelPending, null)?.Invoke(this);
}

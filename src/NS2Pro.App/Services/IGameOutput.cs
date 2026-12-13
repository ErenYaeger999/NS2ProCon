using NS2Pro.Core;

namespace NS2Pro.App.Services;

public interface IGameOutput : IDisposable
{
    bool FeedbackAvailable { get; }
    event Action<byte, byte>? RumbleChanged;
    event Action<long>? InputForwarded;
    void Update(XboxReport report, long receivedAt = 0);
    void UpdateInput(ControllerInput input, MotionState? sample, long receivedAt) => UpdateFrame(input.Xbox, sample, receivedAt);
    void UpdateMotion(MotionState? state);
    // A shared FD2 notification is one input. Buffered outputs must publish both
    // parts together. A missing sample leaves the last motion on its own deadline.
    void UpdateFrame(XboxReport report, MotionState? sample, long receivedAt)
    {
        Update(report, receivedAt);
        if (sample is not null) UpdateMotion(sample);
    }
    // Discard buffered transitions and motion. The next output must be neutral,
    // even if another real input arrives before the writer can run.
    void Reset();
}

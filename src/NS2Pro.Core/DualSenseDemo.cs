namespace NS2Pro.Core;

// Synthetic tactile calibration data only. Use the same PCM renderer as a
// game, with a separate state so the preview cannot leak into live feedback.
internal static class DualSenseDemo
{
    private const int BlockCount = 195;
    internal static readonly TimeSpan Duration = At(BlockCount);
    private static readonly HapticFrame[] Frames = Render();

    // 15 source blocks = 160 ms. Each packet covers two or three 5 ms slots.
    internal static TimeSpan At(int block) => TimeSpan.FromMilliseconds(block * 32 / 15 * 5);
    internal static (HapticFrame Frame, TimeSpan UntilChange) Step(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero || elapsed >= Duration) return default;
        int slot = (int)(elapsed.Ticks / (5 * TimeSpan.TicksPerMillisecond));
        int block = ((slot + 1) * 15 - 1) / 32;
        return (Frames[block], At(block + 1) - elapsed);
    }

    private static HapticFrame[] Render()
    {
        var renderer = new DualSenseHaptics();
        var frames = new HapticFrame[BlockCount];
        Span<byte> pcm = stackalloc byte[64];
        for (int b = 0; b < frames.Length; b++) {
            for (int i = 0; i < 32; i++) {
                double t = (b * 32 + i) / 3000d;
                // Left low pulse, right high pulse, then a shared 80–320 Hz sweep.
                double left = 0, right = 0;
                if (t < .32) left = Pulse(t, .32, 100);
                else if (t is >= .44 and < .76) right = Pulse(t - .44, .32, 280);
                else if (t is >= .9 and < 1.9) {
                    double s = t - .9;
                    left = right = Pulse(s, 1, 80 + 120 * s);
                }
                pcm[2 * i] = unchecked((byte)(sbyte)Math.Round(left * 76));
                pcm[2 * i + 1] = unchecked((byte)(sbyte)Math.Round(right * 76));
            }
            frames[b] = renderer.Process(pcm);
        }
        return frames;

        static double Pulse(double t, double duration, double cyclesPerSecond) =>
            Math.Sin(Math.Tau * t * cyclesPerSecond) * Math.Min(1, Math.Min(t, duration - t) / .04);
    }
}

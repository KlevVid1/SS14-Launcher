using System;
using System.Diagnostics;

namespace Content.Android;

/// <summary>
///     Per-frame hook that <see cref="EnginePatcher"/> injects into downloaded engine builds.
/// </summary>
/// <remarks>
///     The patched <c>Clyde.Render()</c> calls <see cref="OnFrame"/> once per frame. That gives the
///     host an FPS/frame-time counter even on engines that do not have our <c>perf.log_interval</c>
///     cvar. Logging is off unless the launcher enables it (the "Log Frame Timings" toggle), and the
///     hook itself is a single static call, so the idle cost is one bool check per frame.
/// </remarks>
public static class EngineFrameBridge
{
    private static readonly bool Enabled = EngineGfxBridge.ReadFlag("SS14_PERF");
    private static readonly double Interval = Math.Max(1.0, EngineGfxBridge.ReadFloat("SS14_PERF_INTERVAL", 5f));

    private static double _accumulated;
    private static long _frames;
    private static long _lastTimestamp;

    /// <summary>
    ///     Called from the patched <c>Clyde.Render()</c>.
    /// </summary>
    public static void OnFrame()
    {
        if (!Enabled)
            return;

        var now = Stopwatch.GetTimestamp();
        if (_lastTimestamp != 0)
            _accumulated += (now - _lastTimestamp) / (double) Stopwatch.Frequency;

        _lastTimestamp = now;
        _frames++;

        if (_accumulated < Interval)
            return;

        var fps = _frames / _accumulated;
        var frameMs = 1000.0 * _accumulated / _frames;
        Console.WriteLine($"[EngineFrames] fps={fps:F1} frame={frameMs:F1}ms");

        _accumulated = 0;
        _frames = 0;
    }
}

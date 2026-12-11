using System;
using System.Globalization;
using System.Numerics;

namespace Content.Android;

/// <summary>
///     Runtime half of the camera zoom patch that <see cref="EnginePatcher"/> injects into
///     downloaded engine builds.
/// </summary>
/// <remarks>
///     The patched <c>Robust.Shared.Graphics.Eye.GetViewMatrix*</c> methods multiply their
///     <c>renderScale</c> argument by <see cref="Factor"/>, so the world is drawn larger and fewer
///     tiles are visible - the cheapest frame time win on a phone. Camera zoom also has to be
///     applied there (and not only in the viewport control) because the culling bounds and the
///     screen&lt;-&gt;world conversions go through the same matrices, which keeps input accurate.
///
///     The value comes from the launcher through the <c>SS14_ZOOM</c> environment variable: the
///     downloaded engine has none of our cvars, and environment variables are the simplest channel
///     that does not require touching the foreign assembly's configuration system.
/// </remarks>
public static class EngineZoomBridge
{
    private static readonly float ZoomFactor = ReadFactor();

    public static float Factor => ZoomFactor;

    /// <summary>
    ///     Called from the patched eye matrices.
    /// </summary>
    public static Vector2 Scale(Vector2 renderScale)
        => ZoomFactor == 1f ? renderScale : renderScale * ZoomFactor;

    private static float ReadFactor()
    {
        var raw = Environment.GetEnvironmentVariable("SS14_ZOOM");
        if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
            value > 0.1f)
        {
            return Math.Clamp(value, 0.5f, 3f);
        }

        return 1f;
    }
}

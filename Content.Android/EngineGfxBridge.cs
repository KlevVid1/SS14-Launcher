using System;
using System.Globalization;

namespace Content.Android;

/// <summary>
///     Runtime half of the graphics patches that <see cref="EnginePatcher"/> injects into downloaded
///     engine builds.
/// </summary>
/// <remarks>
///     A foreign engine has none of our cvars, so the launcher settings reach it through environment
///     variables (<see cref="MainActivity"/> copies them from the launch cvars before the engine is
///     loaded). The patched <c>Clyde.DrawLightsAndFov</c> returns early when lighting is disabled,
///     which removes the light buffer passes entirely - the biggest single frame time win, at the
///     cost of losing darkness and the field of view cone, so it is opt-in.
/// </remarks>
public static class EngineGfxBridge
{
    private static readonly bool Disabled = ReadFlag("SS14_LIGHTS");

    /// <summary>
    ///     Called from the patched <c>Clyde.DrawLightsAndFov</c>.
    /// </summary>
    public static bool LightsDisabled() => Disabled;

    internal static bool ReadFlag(string name)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        return raw.Trim().ToLowerInvariant() switch
        {
            "0" => false,
            "false" => false,
            "off" => false,
            "no" => false,
            _ => true,
        };
    }

    internal static float ReadFloat(string name, float fallback)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }
}

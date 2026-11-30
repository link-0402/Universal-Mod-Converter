using System.Numerics;
using UniversalModConverter.Session;
using Dalamud.Interface.Utility;

namespace UniversalModConverter.Windows.Ui;

/// <summary>
/// Semantic colours and spacing. The colours come from LinkUi's palette, which the plugin's
/// <see cref="LinkUi.LinkUiHost"/> builds from <see cref="AccentColour"/>; read outside a draw they
/// fall back to LinkUi's default palette.
/// </summary>
internal static class Theme
{
    /// <summary>The plugin's accent, from which LinkUi derives its palette.</summary>
    public static readonly Vector4 AccentColour = new(0.62f, 0.50f, 1.00f, 1f);

    private static LinkUi.Palette P => LinkUi.Theme.Current.Palette;

    public static Vector4 Success => P.Success;
    public static Vector4 Danger  => P.Error;
    public static Vector4 Warning => P.Warning;
    public static Vector4 Info    => P.Info;
    public static Vector4 Accent  => P.Accent;

    /// <summary>Old values in diffs.</summary>
    public static Vector4 From => Danger;

    /// <summary>New values in diffs.</summary>
    public static Vector4 To => Success;

    public static Vector4 Muted => P.Muted;
    public static Vector4 Text => P.Text;

    public static Vector4 CardBackground => P.Panel;

    public static float Scale => ImGuiHelpers.GlobalScale;
    public static float Gap => 8f * Scale;
    public static float Rounding => LinkUi.Theme.Current.Metrics.FrameRounding;

    public static Vector4 For(LogLevel level) => level switch
    {
        LogLevel.Success => Success,
        LogLevel.Warning => Warning,
        LogLevel.Error   => Danger,
        _                => Text,
    };

    public static Vector4 For(BannerKind kind) => kind switch
    {
        BannerKind.Success => Success,
        BannerKind.Warning => Warning,
        BannerKind.Error   => Danger,
        _                  => Info,
    };
}

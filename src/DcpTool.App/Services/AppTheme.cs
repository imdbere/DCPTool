using Avalonia;
using Avalonia.Styling;

namespace DcpTool.App.Services;

/// <summary>
/// Light and dark (design board "Themes"): <c>AppSettings.Theme</c> → the application's <see cref="ThemeVariant"/>. Every
/// colour is a token of Themes/DcpTheme.axaml with a light and a dark value, so switching needs no restart.
/// </summary>
public static class AppTheme
{
    public const string System = "";
    public const string Light = "light";
    public const string Dark = "dark";

    /// <summary>System follows the operating system live (<see cref="ThemeVariant.Default"/>).</summary>
    public static ThemeVariant Variant(string? setting) => setting switch
    {
        Light => ThemeVariant.Light,
        Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    public static void Apply(Application? app, string? setting)
    {
        if (app is not null)
        {
            app.RequestedThemeVariant = Variant(setting);
        }
    }
}

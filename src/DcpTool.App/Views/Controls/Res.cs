using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DcpTool.App.Views.Controls;

/// <summary>The app's colour tokens and icons (Themes/DcpTheme.axaml, App.axaml), for controls built in code.</summary>
public static class Res
{
    /// <summary>
    /// Takes a colour token such as <c>Dcp.Text3</c> for <paramref name="property"/>, like <c>{DynamicResource}</c> in
    /// XAML: the value follows the light or dark theme. Never use a colour value in code.
    /// </summary>
    public static T Themed<T>(this T control, AvaloniaProperty property, string token)
        where T : Control
    {
        control.Bind(property, control.GetResourceObservable(token));
        return control;
    }

    public static Geometry? Geometry(string key) =>
        Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value as Geometry : null;
}

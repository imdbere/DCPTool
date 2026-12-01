using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using DcpTool.App.Services;
using DcpTool.App.ViewModels;
using DcpTool.App.Views;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// Light and dark (design board "Themes"): one set of tokens with a light and a dark value, every view colours itself
/// with them only, and Einstellungen › Erscheinungsbild switches at once.
/// </summary>
public class ThemeTests
{
    private static string AppFolder => Path.Combine(TestPaths.RepositoryRoot(), "src", "DcpTool.App");

    /// <summary>The designer's file: token name → light and dark value.</summary>
    private static Dictionary<string, (string Light, string Dark)> Tokens()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppFolder, "Themes", "dcp-theme-tokens.json")));
        var resolved = json.RootElement.GetProperty("resolved");
        return json.RootElement.GetProperty("tokens").EnumerateObject().ToDictionary(
            t => t.Name,
            t => (resolved.GetProperty("light").GetProperty(t.Name).GetString()!, resolved.GetProperty("dark").GetProperty(t.Name).GetString()!),
            StringComparer.Ordinal);
    }

    private static string Key(string token) => "Dcp." + char.ToUpperInvariant(token[0]) + token[1..];

    [Fact]
    public Task EveryTokenHasItsLightAndDarkValue() => Ui.Run(() =>
    {
        var theme = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DcpTool/Themes/DcpTheme.axaml"));
        var light = (ResourceDictionary)theme.ThemeDictionaries[ThemeVariant.Light];
        var dark = (ResourceDictionary)theme.ThemeDictionaries[ThemeVariant.Dark];

        Assert.Equal(light.Keys.Cast<object>().Select(k => k.ToString()).Order(), dark.Keys.Cast<object>().Select(k => k.ToString()).Order());
        foreach (var (token, (lightValue, darkValue)) in Tokens())
        {
            Assert.Equal(Color.Parse(lightValue), ((ISolidColorBrush)light[Key(token)]!).Color);
            Assert.Equal(Color.Parse(darkValue), ((ISolidColorBrush)dark[Key(token)]!).Color);
        }
    });

    /// <summary>"Never write a hex in a view": a colour is a token, used as DynamicResource so it follows the theme.</summary>
    [Fact]
    public void ViewsUseTokensOnly()
    {
        var hex = new Regex("#[0-9A-Fa-f]{6,8}\\b", RegexOptions.None, TimeSpan.FromSeconds(1));
        var staticColour = new Regex(@"StaticResource (?!Icon\.|MonoFont)\w", RegexOptions.None, TimeSpan.FromSeconds(1));
        var named = new Regex("(Foreground|Background|Fill|Stroke|BorderBrush|Color)=\"(White|Black|Gray|LightGray)\"", RegexOptions.None, TimeSpan.FromSeconds(1));
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(AppFolder, "*.axaml", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Themes{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                // Fluent's own palettes (App.axaml) are the one place with values: they recolour what Fluent draws itself
                var palette = line.Contains("ColorPaletteResources", StringComparison.Ordinal) || line.TrimStart().StartsWith("Base", StringComparison.Ordinal)
                    || line.TrimStart().StartsWith("Alt", StringComparison.Ordinal) || line.TrimStart().StartsWith("Chrome", StringComparison.Ordinal)
                    || line.TrimStart().StartsWith("List", StringComparison.Ordinal);
                if ((hex.IsMatch(line) && !palette) || staticColour.IsMatch(line) || named.IsMatch(line))
                {
                    problems.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
                }
            }
        }

        Assert.Empty(problems);
    }

    /// <summary>The window's own pixels: the content area is sheet and the drawer ground, in each theme.</summary>
    [Theory]
    [InlineData("light", "#FFFFFF", "#E6EAEE")]
    [InlineData("dark", "#1C2127", "#0F1217")]
    public Task TheWindowIsDrawnInTheTheme(string setting, string sheet, string ground) => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await h.StartWith(h.WriteDcp(Harness.UploadableDcp(lines: 3), "elsewhere/Kompass 12.dcp"));
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        AppTheme.Apply(Application.Current, setting);
        try
        {
            window.Show();
            Ui.Flush();
            using var frame = window.CaptureRenderedFrame()!;

            // Top right: the programme strip (sheet); far left, halfway down: the drawer (ground)
            Assert.Equal(Color.Parse(sheet), Pixel(frame, 1270, 4));
            Assert.Equal(Color.Parse(ground), Pixel(frame, 8, 400));

            // DCPTOOL_SCREENSHOTS=<folder> keeps the pictures for a look by eye
            if (Environment.GetEnvironmentVariable("DCPTOOL_SCREENSHOTS") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                foreach (var page in new[] { AppPage.Songs, AppPage.Guide, AppPage.Export, AppPage.Settings })
                {
                    vm.Page = page;
                    Ui.Flush();
                    using var shot = window.CaptureRenderedFrame()!;
                    shot.Save(Path.Combine(folder, $"{setting}-{page}.png"), new PngBitmapEncoderOptions());
                }
            }
        }
        finally
        {
            window.Close();
            AppTheme.Apply(Application.Current, AppTheme.Light);
        }
    });

    [Fact]
    public Task AppearanceAppliesAtOnceAndIsSaved() => Ui.Run(async () =>
    {
        using var h = new Harness();
        await h.Vm.InitializeAsync([]);
        var settings = h.Vm.Settings;
        try
        {
            Assert.True(settings.Appearances.Single(a => a.Code == AppTheme.System).IsSelected); // new installs follow the system

            settings.SelectAppearanceCommand.Execute(settings.Appearances.Single(a => a.Code == AppTheme.Dark));

            Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
            Assert.Equal("dark", h.Settings.Theme);
            Assert.Equal("dark", new DcpTool.Core.Settings.SettingsStore(h.Paths).Load().Theme);
            Assert.Equal([false, true, false], settings.Appearances.Select(a => a.IsSelected));
        }
        finally
        {
            AppTheme.Apply(Application.Current, AppTheme.Light);
        }
    });

    private static Color Pixel(WriteableBitmap frame, int x, int y)
    {
        using var buffer = frame.Lock();
        var bytes = new byte[4];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address + (y * buffer.RowBytes) + (x * 4), bytes, 0, 4);
        // Opaque pixels, so premultiplying changes nothing
        return buffer.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? Color.FromArgb(bytes[3], bytes[0], bytes[1], bytes[2])
            : Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }
}

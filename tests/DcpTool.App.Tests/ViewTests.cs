using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DcpTool.App.Localisation;
using DcpTool.App.ViewModels;
using DcpTool.App.Views;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The window and every page build and lay out in each UI language. Compiled bindings catch wrong binding paths at
/// build time, but not a missing resource, XAML that throws when it loads, or a text key that is missing (which shows
/// as the key itself).
/// </summary>
public class ViewTests
{
    public static TheoryData<string> Languages => ["en", "de", "it"];

    private static readonly Regex LooksLikeAKey = new(@"^[A-Z][A-Za-z]*_[A-Za-z0-9_]+$", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static List<Visual> Tree(Visual root) => [.. root.GetVisualDescendants()];

    private static IEnumerable<string> Texts(Visual root) =>
        Tree(root).OfType<TextBlock>().Select(t => t.Text).OfType<string>().Where(t => t.Length > 0);

    [Theory]
    [MemberData(nameof(Languages))]
    public Task MainWindowShowsEveryPage(string language) => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await h.StartWith(h.WriteDcp(Harness.UploadableDcp(lines: 3), "elsewhere/Kompass 12.dcp"));
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            foreach (var (page, view) in new (AppPage, Type)[]
                     {
                         (AppPage.Songs, typeof(SongsView)), (AppPage.Guide, typeof(GuideView)),
                         (AppPage.Export, typeof(ExportView)), (AppPage.Settings, typeof(SettingsView)),
                     })
            {
                vm.Page = page;
                Ui.Flush();
                window.UpdateLayout();

                Assert.Contains(Tree(window), v => v.GetType() == view && v.IsEffectivelyVisible);
                Assert.Contains(Tree(window), v => v is DrawerView);
                var texts = Texts(window).ToList();
                Assert.NotEmpty(texts);
                Assert.Empty(texts.Where(t => LooksLikeAKey.IsMatch(t)).Select(t => $"{page}: the key {t} has no text"));
            }

            // The texts are those of the language (the drawer's "Settings" entry), not English everywhere
            Assert.Contains(Loc.GetIn(CultureInfo.GetCultureInfo(language), "Drawer_Settings"), Texts(window));

            // A song in the table
            vm.Page = AppPage.Songs;
            Ui.Flush();
            window.UpdateLayout();
            Assert.Contains("Song 2", Texts(window));
        }
        finally
        {
            window.Close();
            Ui.Flush();
        }
    }, language);
}

using System.Globalization;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using DcpTool.App.Localisation;
using DcpTool.App.ViewModels;
using DcpTool.App.Views;
using DcpTool.Core.Export;
using DcpTool.Core.Model;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The round after the user's check of Milestones 1–3 (doc/roadmap-after-user-test.md, "After the user's check"): one
/// name per document, the fold-out closes for a new DCP, the songs of a preset in view mode are blurred.
/// </summary>
public sealed class UserCheckTests
{
    private static Dcp Preset() => new()
    {
        TitoloItaliano = "Kompass",
        Uorg = 9016,
        Matricola = 1,
        Lines = [new DcpLine { Titolo = "Sigla", Autori = [new Autore("Anna", "Rossi")], Durata = TimeSpan.FromSeconds(15) }],
    };

    private static Dcp Episode(int puntata) => new()
    {
        Sendung = "Kompass",
        TitoloItaliano = "Kompass",
        Puntata = puntata,
        DataTrasmissione = new DateOnly(2026, 1, 1).AddDays(puntata),
        Durata = TimeSpan.FromMinutes(25),
    };

    /// <summary>A library with the preset "Kompass" and episode 18; the app started with nothing open.</summary>
    private static async Task<MainViewModel> Start(Harness h)
    {
        h.WriteDcp(Preset(), "library/Presets/Kompass.dcp");
        h.WriteDcp(Episode(18), "library/Kompass/2026/Kompass 18.dcp");
        var vm = h.Vm;
        await vm.InitializeAsync([]);
        await Ui.Until(() => vm.Presets.Count == 1 && vm.Recent.Any(r => r.Path is not null && !r.IsCurrent), "the library scan");
        return vm;
    }

    /// <summary>Each document has one name per language, and its section in the fold-out is named after it.</summary>
    [Theory]
    [InlineData("de", "Musikliste", "Felder für die Musikliste", "Abnahmeprotokoll", "Felder für das Abnahmeprotokoll")]
    [InlineData("en", "Music list", "Fields for the music list", "Acceptance report", "Fields for the acceptance report")]
    [InlineData("it", "Elenco musiche", "Campi per l'elenco musiche", "Verbale di accettazione", "Campi per il verbale di accettazione")]
    public void EachDocumentHasOneNamePerLanguage(string language, string musicList, string musicListFields, string abnahme, string abnahmeFields)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        Assert.Equal(
            [musicList, musicListFields, abnahme, abnahmeFields],
            new[]
            {
                DocumentCatalog.DcpForm.NameKey, DocumentCatalog.DcpForm.SectionKey,
                DocumentCatalog.Abnahmeprotokoll.NameKey, DocumentCatalog.Abnahmeprotokoll.SectionKey,
            }.Select(k => Loc.GetIn(culture, k)));
    }

    /// <summary>
    /// The old names are gone from the texts: the Word document is the music list. "DCP form" is left only where it
    /// means RAI's web form, which the upload fills.
    /// </summary>
    [Fact]
    public void NoTextCallsTheMusicListTheDcpForm()
    {
        string[] rai = ["Rai_FormChanged", "Rai_UnexpectedPage"];
        var folder = Path.Combine(TestPaths.RepositoryRoot(), "src", "DcpTool.App", "Localisation");
        foreach (var file in new[] { "Strings.resx", "Strings.de.resx", "Strings.it.resx" })
        {
            foreach (var data in XDocument.Load(Path.Combine(folder, file)).Root!.Elements("data"))
            {
                var (key, text) = ((string)data.Attribute("name")!, (string?)data.Element("value") ?? "");
                foreach (var old in new[] { "DCP-Formular", "DCP form", "modulo DCP", "Abnahmeprotokoll (" })
                {
                    Assert.False(text.Contains(old, StringComparison.Ordinal) && !rai.Contains(key), $"{file} {key}: {text}");
                }

                Assert.False(text.Contains("Allegato B", StringComparison.Ordinal) && key != "Docs_DcpFormMeta", $"{file} {key}: {text}");
                Assert.False(file != "Strings.de.resx" && text.Contains("Abnahmeprotokoll", StringComparison.Ordinal), $"{file} {key}: {text}");
            }
        }
    }

    /// <summary>
    /// The fold-out ("Alle Felder") closes when a new DCP is created and when a click opens a preset; switching between
    /// existing DCPs leaves it as the user left it.
    /// </summary>
    [Fact]
    public Task TheFoldOutClosesForANewDcpAndStaysWhenAnotherDcpOpens() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        var episode = vm.Recent.First(r => r.Path is not null && !r.IsCurrent);
        var other = h.WriteDcp(Episode(17), "elsewhere/Kompass 17.dcp");
        var dropped = h.WriteDcp(Episode(16), "elsewhere/Kompass 16.dcp");

        // Existing DCPs: open stays open, closed stays closed
        vm.IsStripExpanded = true;
        await vm.OpenRecentCommand.ExecuteAsync(episode);
        Assert.Equal(episode.Path, vm.FilePath);
        Assert.True(vm.IsStripExpanded);
        await vm.OpenFileAsync(other);
        Assert.Equal(other, vm.FilePath);
        Assert.True(vm.IsStripExpanded);
        vm.IsStripExpanded = false;
        await vm.OpenFileAsync(dropped);
        Assert.Equal(dropped, vm.FilePath);
        Assert.False(vm.IsStripExpanded);

        // A new DCP of every kind closes it
        vm.IsStripExpanded = true;
        await vm.NewDcpCommand.ExecuteAsync(null);
        Assert.Null(vm.FilePath);
        Assert.False(vm.IsStripExpanded);

        vm.IsStripExpanded = true;
        await vm.StartNextEpisodeCommand.ExecuteAsync(vm.Recent.First(r => r.Path == episode.Path));
        Assert.Equal("19", vm.Header.Puntata);
        Assert.False(vm.IsStripExpanded);

        // A click on a preset closes it too, and so does a new episode from it
        vm.IsStripExpanded = true;
        await vm.OpenPresetCommand.ExecuteAsync(vm.Presets[0]);
        Assert.True(vm.IsPresetView);
        Assert.False(vm.IsStripExpanded);

        vm.IsStripExpanded = true;
        await vm.NewEpisodeFromPresetCommand.ExecuteAsync(null);
        Assert.False(vm.IsPreset);
        Assert.Equal("Sigla", Assert.Single(vm.Lines).Titolo);
        Assert.False(vm.IsStripExpanded);
    });

    /// <summary>A preset in view mode: the songs are blurred a little behind the dim. In edit mode and in a DCP they never are.</summary>
    [Fact]
    public Task ThePresetsSongsAreBlurredOnlyInViewMode() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            var songs = window.GetVisualDescendants().OfType<SongsView>().Single();
            void Refresh()
            {
                Ui.Flush();
                window.UpdateLayout();
            }

            Refresh();
            Assert.Null(songs.Effect);

            await vm.OpenPresetCommand.ExecuteAsync(vm.Presets[0]);
            Refresh();
            var blur = Assert.IsType<IBlurEffect>(songs.Effect, exactMatch: false);
            Assert.InRange(blur.Radius, 4, 6);
            Assert.True(window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PresetOverlay").IsEffectivelyVisible);

            vm.EditPresetCommand.Execute(null);
            Refresh();
            Assert.Null(songs.Effect);

            await vm.FinishPresetEditCommand.ExecuteAsync(null);
            Refresh();
            Assert.NotNull(songs.Effect);

            await vm.OpenRecentCommand.ExecuteAsync(vm.Recent.First(r => r.Path is not null && !r.IsCurrent));
            Refresh();
            Assert.False(vm.IsPreset);
            Assert.Null(songs.Effect);
        }
        finally
        {
            window.Close();
            Ui.Flush();
        }
    });
}

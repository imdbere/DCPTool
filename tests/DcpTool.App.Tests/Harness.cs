using DcpTool.App.Services;
using DcpTool.App.ViewModels;
using DcpTool.Core.Export;
using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Core.Settings;
using DcpTool.Tests.Shared;

namespace DcpTool.App.Tests;

/// <summary>
/// A <see cref="MainViewModel"/> with everything around it in a temporary folder: the app's data folder (settings,
/// recovery snapshot) and, unless switched off, a library. RAI, the dialogs, the updates and the clock are fakes.
/// </summary>
internal sealed class Harness : IDisposable
{
    private MainViewModel? _vm;

    public Harness(bool library = true)
    {
        Paths = new AppPaths(Dir.File("appdata"));
        LibraryFolder = library ? Dir.File("library") : null;
        if (LibraryFolder is not null)
        {
            Directory.CreateDirectory(LibraryFolder);
        }

        Settings = new AppSettings { LibraryFolder = LibraryFolder, RaiUsername = "tester", CheckForUpdates = false };
        Credentials.SavePassword("tester", "secret");
        Recovery = new RecoveryStore(Paths, Clock);
    }

    public TempFolder Dir { get; } = new();
    public AppPaths Paths { get; }
    public string? LibraryFolder { get; }
    public AppSettings Settings { get; }
    public MemoryCredentialStore Credentials { get; } = new();
    public ScriptedDialogs Dialogs { get; } = new();
    public FakeRai Rai { get; } = new();
    public FakeUpdates Updates { get; } = new();
    public ManualClock Clock { get; } = new();
    public RecoveryStore Recovery { get; }

    /// <summary>What adding songs does; set it before the view model is created.</summary>
    public IImportService Import { get; set; } = new NoImport();

    /// <summary>Created on first use, so a test can prepare files, the snapshot and the settings first.</summary>
    public MainViewModel Vm => _vm ??= Create();

    /// <summary>The export of the music list (Allegato B); it fails the test unless <see cref="NoExport.Allowed"/>.</summary>
    public NoExport Exporter { get; } = new(DocumentCatalog.DcpForm);

    /// <summary>The export of the Abnahmeprotokoll; it fails the test unless <see cref="NoExport.Allowed"/>.</summary>
    public NoExport AbnahmeExporter { get; } = new(DocumentCatalog.Abnahmeprotokoll);

    /// <summary>The documents the app opened in their default app: never Word itself in a test.</summary>
    public List<string> OpenedDocuments { get; } = [];

    /// <summary>False: opening a document fails, as when nothing is registered for .docx.</summary>
    public bool DocumentsOpen { get; set; } = true;

    private MainViewModel Create()
    {
        var vm = new MainViewModel(Settings, new SettingsStore(Paths), Recovery, Import, Rai, [AbnahmeExporter, Exporter], Credentials, Updates, Dialogs, Clock);
        vm.OpenDocument = path =>
        {
            OpenedDocuments.Add(path);
            return DocumentsOpen;
        };
        return vm;
    }

    /// <summary>A DCP that passes the upload check: header complete, <paramref name="lines"/> complete songs.</summary>
    public static Dcp UploadableDcp(int lines = 5, string titolo = "Kompass", int? puntata = 12) => new()
    {
        TitoloItaliano = titolo,
        Puntata = puntata,
        DataTrasmissione = new DateOnly(2026, 3, 14),
        Sede = "BZ/16",
        Rete = "TV1",
        Uorg = 9016,
        Matricola = 1,
        Durata = TimeSpan.FromMinutes(25),
        Lines = [.. Enumerable.Range(1, lines).Select(i => new DcpLine
        {
            Titolo = $"Song {i}",
            Autori = [new Autore("Anna", "Rossi")],
            Durata = TimeSpan.FromSeconds(60 + i),
            Marca = "Sonoton",
        })],
    };

    /// <summary>Writes <paramref name="dcp"/> to <paramref name="relativePath"/> below the temporary folder and returns the full path.</summary>
    public string WriteDcp(Dcp dcp, string relativePath)
    {
        var path = Dir.File(relativePath.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        DcpFile.Save(path, dcp);
        return path;
    }

    /// <summary>Starts the view model (no command-line file) and opens <paramref name="path"/>, as a double-click would.</summary>
    public async Task<MainViewModel> StartWith(string path)
    {
        await Vm.InitializeAsync([path]);
        Ui.Flush();
        return Vm;
    }

    /// <summary>A new episode from the first preset of the drawer: a click on it, then "Neue Folge aus dieser Vorlage".</summary>
    public static async Task StartFromPreset(MainViewModel vm)
    {
        await vm.OpenPresetCommand.ExecuteAsync(vm.Presets[0]);
        await vm.NewEpisodeFromPresetCommand.ExecuteAsync(null);
    }

    /// <summary>What the console of the export page says, one line per entry, without the times.</summary>
    public string Console => string.Join("\n", Vm.ConsoleLines.Select(l => $"{l.Level}: {l.Message}"));

    /// <summary>Lets the recovery timer fire.</summary>
    public void LetRecoveryRun()
    {
        Clock.Advance(MainViewModel.RecoveryDelay);
        Ui.Flush();
    }

    public void Dispose() => Dir.Dispose();
}

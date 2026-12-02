using System.Net;
using DcpTool.App.Services;
using DcpTool.App.Views;
using DcpTool.Core.Export;
using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Core.Rai;

namespace DcpTool.App.Tests;

/// <summary>
/// Answers the view model's questions from a script and records what was asked. A question without a scripted
/// answer fails the test, so nothing is asked that the test didn't expect.
/// </summary>
internal sealed class ScriptedDialogs : IDialogs
{
    private readonly Queue<SaveChoice> _saveChoices = new();
    private readonly Queue<bool> _confirms = new();
    private readonly Queue<string?> _savePaths = new();
    private readonly Queue<string?> _files = new();

    /// <summary>Every question and message, in order: "Message: title", "Confirm: title", "AskToSave: text", "PickSave: name".</summary>
    public List<string> Asked { get; } = [];

    public ScriptedDialogs AnswerSave(SaveChoice choice)
    {
        _saveChoices.Enqueue(choice);
        return this;
    }

    public ScriptedDialogs AnswerConfirm(bool yes)
    {
        _confirms.Enqueue(yes);
        return this;
    }

    /// <param name="path">The file the user picks in "Speichern unter…"; null for cancel.</param>
    public ScriptedDialogs AnswerPickSave(string? path)
    {
        _savePaths.Enqueue(path);
        return this;
    }

    public bool BrowserShown { get; private set; }

    public Task Message(string title, string text)
    {
        Asked.Add("Message: " + title + ": " + text);
        return Task.CompletedTask;
    }

    public Task<bool> Confirm(string title, string text, string yes, string no)
    {
        Asked.Add("Confirm: " + title);
        return Task.FromResult(_confirms.Count > 0 ? _confirms.Dequeue() : throw new InvalidOperationException("Unexpected Confirm: " + title + ": " + text));
    }

    public Task<SaveChoice> AskToSave(string title, string text, string save, string dontSave, string cancel)
    {
        Asked.Add("AskToSave: " + text);
        return Task.FromResult(_saveChoices.Count > 0 ? _saveChoices.Dequeue() : throw new InvalidOperationException("Unexpected AskToSave: " + text));
    }

    public Task<bool> ShowBrowser(Uri uri, IRaiClient client)
    {
        BrowserShown = true;
        return Task.FromResult(true);
    }

    public Task<string?> PickSave(string title, string suggestedName, string extension, string typeName, string? folder)
    {
        Asked.Add("PickSave: " + suggestedName);
        return Task.FromResult(_savePaths.Count > 0 ? _savePaths.Dequeue() : throw new InvalidOperationException("Unexpected PickSave: " + suggestedName));
    }

    public Task<string?> PickOpenDcp(string? folder) => throw new InvalidOperationException("Unexpected PickOpenDcp");

    public Task<IReadOnlyList<string>> PickMusicFiles(string? folder, IReadOnlyList<string> patterns) =>
        throw new InvalidOperationException("Unexpected PickMusicFiles");

    /// <param name="path">The file the user picks (e.g. a template for "Vorlage ersetzen…"); null for cancel.</param>
    public ScriptedDialogs AnswerPickFile(string? path)
    {
        _files.Enqueue(path);
        return this;
    }

    public Task<string?> PickFile(string title, string typeName, string pattern, string? folder)
    {
        Asked.Add("PickFile: " + title);
        return Task.FromResult(_files.Count > 0 ? _files.Dequeue() : throw new InvalidOperationException("Unexpected PickFile: " + title));
    }

    public Task<string?> PickFolder(string title) => throw new InvalidOperationException("Unexpected PickFolder");

    /// <summary>The system clipboard: null = it can't be read (as in a headless run), so the app's own copy counts.</summary>
    public string? Clipboard { get; set; }

    /// <summary>True: copying writes <see cref="Clipboard"/>, as a real clipboard would.</summary>
    public bool ClipboardWorks { get; set; }

    public Task CopyText(string text)
    {
        if (ClipboardWorks)
        {
            Clipboard = text;
        }

        return Task.CompletedTask;
    }

    public Task<string?> ReadText() => Task.FromResult(Clipboard);
}

/// <summary>An RAI client that never touches the network: the upload's outcome is set by the test.</summary>
internal sealed class FakeRai : IRaiClient
{
    /// <summary>What <see cref="UploadAsync"/> does; by default a complete upload of every line.</summary>
    public Func<Dcp, CancellationToken, Task<UploadResult>> Upload { get; set; } = (dcp, _) =>
        Task.FromResult(new UploadResult(Record(dcp.Lines.Count, complete: true), Verified: true, []));

    public int Uploads { get; private set; }

    public static UploadRecord Record(int linesSaved, bool complete, string codice = "178811100") => new()
    {
        UploadedAt = new DateTimeOffset(2026, 3, 14, 10, 0, 0, TimeSpan.Zero),
        Url = "https://portal.invalid/DettaglioDCP.aspx?codice_dcp=" + codice,
        LinesSaved = linesSaved,
        Complete = complete,
        Codice = codice,
    };

    public bool IsLoggedIn { get; private set; }
    public string? Username { get; private set; }
    public Uri PortalUri { get; } = new("https://portal.invalid/");

    public Task LoginAsync(RaiCredentials credentials, CancellationToken cancellationToken = default)
    {
        IsLoggedIn = true;
        Username = credentials.Username;
        return Task.CompletedTask;
    }

    public Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        IsLoggedIn = false;
        return Task.CompletedTask;
    }

    public async Task<UploadResult> UploadAsync(Dcp dcp, IProgress<UploadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Uploads++;
        return await Upload(dcp, cancellationToken);
    }

    public string DescribeUpload(Dcp dcp) => "";
    public Uri GetPageUri(RaiPage page) => PortalUri;
    public IReadOnlyList<Cookie> GetSessionCookies() => [];
    public Task<string> SaveDiagnosticsAsync(string directory, CancellationToken cancellationToken = default) => Task.FromResult("");
}

internal sealed class FakeUpdates : IUpdateService
{
    public UpdateCheckOutcome Outcome { get; set; } = UpdateCheckOutcome.UpToDate;
    public string? ReadyVersion { get; set; }
    public string? LastError { get; set; }
    public int Restarts { get; private set; }

    /// <summary>Called by <see cref="ApplyAndRestart"/>, to see what was true at that moment.</summary>
    public Action? OnRestart { get; set; }

    public Task<UpdateCheckOutcome> CheckAndDownloadAsync() => Task.FromResult(Outcome);

    public void ApplyAndRestart()
    {
        Restarts++;
        OnRestart?.Invoke();
    }
}

internal sealed class NoImport : IImportService
{
    public IReadOnlyList<IMusicSource> Sources { get; } = [];
    public IReadOnlyList<string> FilePatterns { get; } = ["*.wav"];
    public bool CanImport(string path) => false;

    public ImportResult Import(ImportRequest request, IProgress<ImportProgress>? progress = null, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Unexpected import");
}

/// <summary>An import that returns a prepared result, whatever was added.</summary>
internal sealed class ScriptedImport(ImportResult result) : IImportService
{
    public IReadOnlyList<IMusicSource> Sources { get; } = [];
    public IReadOnlyList<string> FilePatterns { get; } = ["*.wav", "*.drt"];
    public bool CanImport(string path) => true;

    public ImportResult Import(ImportRequest request, IProgress<ImportProgress>? progress = null, CancellationToken cancellationToken = default) =>
        result;
}

/// <summary>The export of one document: it fails the test unless <see cref="Allowed"/>, and writes a few bytes.</summary>
internal sealed class NoExport(DocumentDescriptor document) : IDocumentExporter
{
    /// <summary>True: the export writes a few bytes instead of failing the test.</summary>
    public bool Allowed { get; set; }

    public DocumentDescriptor Document { get; } = document;
    public string FileExtension => ".docx";

    /// <summary>A copy of each DCP exported, and the text of the template it was given (null: the built-in one).</summary>
    public List<(Dcp Dcp, string? Template)> Exports { get; } = [];

    /// <summary>The labels the template lacks, as a user's reworked template would.</summary>
    public List<string> MissingLabels { get; } = [];

    /// <summary>Set: the template is refused, as one that is not a Word document.</summary>
    public string? Refuse { get; set; }

    public DocumentExportResult Export(Dcp dcp, Stream output, Stream? template = null)
    {
        if (!Allowed)
        {
            throw new InvalidOperationException("Unexpected export");
        }

        string? text = null;
        if (template is not null)
        {
            using var reader = new StreamReader(template);
            text = reader.ReadToEnd();
        }

        if (Refuse is { } reason && template is not null)
        {
            throw new ExportException(reason);
        }

        Exports.Add((DcpTool.Core.Persistence.DcpFile.Clone(dcp), text));
        output.Write("not a real document"u8);
        return new DocumentExportResult([.. MissingLabels]);
    }
}

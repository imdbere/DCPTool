using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using DcpTool.App.Localisation;
using DcpTool.Core.Rai;

namespace DcpTool.App.Views;

/// <summary>The answer to "save the changes?" before leaving a DCP.</summary>
public enum SaveChoice
{
    Save,
    DontSave,
    Cancel,
}

/// <summary>
/// Everything the view model asks the user or hands to the system: message boxes, file pickers, the clipboard and the
/// browser window. <see cref="Dialogs"/> in the app; tests answer with a script.
/// </summary>
public interface IDialogs
{
    Task Message(string title, string text);

    /// <summary>True for <paramref name="yes"/>; false for <paramref name="no"/> and for a closed window.</summary>
    Task<bool> Confirm(string title, string text, string yes, string no);

    /// <summary>Before leaving a DCP with unsaved changes: Speichern / Nicht speichern / Abbrechen. Closing the window cancels.</summary>
    Task<SaveChoice> AskToSave(string title, string text, string save, string dontSave, string cancel);

    /// <summary>False when the built-in browser could not be created.</summary>
    Task<bool> ShowBrowser(Uri uri, IRaiClient client);

    /// <summary>The .dcp to open, or null when the user cancelled.</summary>
    Task<string?> PickOpenDcp(string? folder);

    Task<IReadOnlyList<string>> PickMusicFiles(string? folder, IReadOnlyList<string> patterns);

    /// <summary>The file to write, with <paramref name="extension"/> added when the user typed none; null when cancelled.</summary>
    Task<string?> PickSave(string title, string suggestedName, string extension, string typeName, string? folder);

    /// <param name="title">Title of the picker.</param>
    /// <param name="typeName">Name of the file type in the picker.</param>
    /// <param name="pattern">E.g. <c>*.docx</c>.</param>
    /// <param name="folder">Where the picker starts.</param>
    Task<string?> PickFile(string title, string typeName, string pattern, string? folder);

    Task<string?> PickFolder(string title);

    Task CopyText(string text);

    /// <summary>The text on the system clipboard; null when it can't be read (no clipboard, or not text).</summary>
    Task<string?> ReadText();
}

/// <summary>Message boxes, file pickers and the dialog windows, all owned by the main window.</summary>
public sealed class Dialogs : IDialogs
{
    public Window? Owner { get; set; }

    private async Task<T?> Show<T>(Window dialog)
    {
        if (Owner is null)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var tcs = new TaskCompletionSource<T?>();
            dialog.Closed += (_, _) => tcs.TrySetResult(default);
            dialog.Show();
            return await tcs.Task;
        }

        return await dialog.ShowDialog<T?>(Owner);
    }

    public async Task Message(string title, string text) => await Show<int?>(new MessageWindow(title, text, [Loc.Get("Common_Ok")]));

    public async Task<bool> Confirm(string title, string text, string yes, string no) =>
        await Show<int?>(new MessageWindow(title, text, [yes, no])) == 0;

    public async Task<SaveChoice> AskToSave(string title, string text, string save, string dontSave, string cancel) =>
        await Show<int?>(new MessageWindow(title, text, [save, dontSave, cancel])) switch
        {
            0 => SaveChoice.Save,
            1 => SaveChoice.DontSave,
            _ => SaveChoice.Cancel,
        };

    public async Task<bool> ShowBrowser(Uri uri, IRaiClient client)
    {
        BrowserWindow window;
        try
        {
            window = new BrowserWindow(uri, client);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex, "webview");
            return false;
        }

        window.Show(Owner!);
        await Task.CompletedTask;
        return true;
    }

    private IStorageProvider? Storage => (Owner ?? throw new InvalidOperationException("No window")).StorageProvider;

    private async Task<IStorageFolder?> FolderAsync(string? path) =>
        string.IsNullOrEmpty(path) || Storage is null ? null : await Storage.TryGetFolderFromPathAsync(path);

    public async Task<string?> PickOpenDcp(string? folder)
    {
        var files = await Storage!.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Get("Picker_OpenDcp"),
            AllowMultiple = false,
            SuggestedStartLocation = await FolderAsync(folder),
            FileTypeFilter = [new FilePickerFileType(Loc.Get("Picker_DcpFiles")) { Patterns = ["*.dcp"] }, FilePickerFileTypes.All],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    public async Task<IReadOnlyList<string>> PickMusicFiles(string? folder, IReadOnlyList<string> patterns)
    {
        var files = await Storage!.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Get("Picker_AddMusicFiles"),
            AllowMultiple = true,
            SuggestedStartLocation = await FolderAsync(folder),
            FileTypeFilter = [new FilePickerFileType(Loc.Get("Picker_MusicAndCueSheets")) { Patterns = [.. patterns] }, FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickSave(string title, string suggestedName, string extension, string typeName, string? folder)
    {
        var file = await Storage!.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            SuggestedStartLocation = await FolderAsync(folder),
            FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = ["*" + extension] }],
        });
        var path = file?.TryGetLocalPath();
        return path is not null && Path.GetExtension(path).Length == 0 ? path + extension : path;
    }

    public async Task<string?> PickFile(string title, string typeName, string pattern, string? folder)
    {
        var files = await Storage!.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = await FolderAsync(folder),
            FileTypeFilter = [new FilePickerFileType(typeName) { Patterns = [pattern] }],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    public async Task CopyText(string text)
    {
        if (Owner?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    public async Task<string?> ReadText()
    {
        try
        {
            return Owner?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            return null; // another program holds the clipboard
        }
    }

    public async Task<string?> PickFolder(string title)
    {
        var folders = await Storage!.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DcpTool.App.Localisation;
using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;

namespace DcpTool.App.ViewModels;

/// <summary>
/// The open document as a preset (doc/roadmap-after-user-test.md, Milestone 2). A file in the library's presets folder
/// is a preset, however it was opened; nothing in the file says so. It opens in view mode: the songs area is dimmed and
/// offers "Vorlage bearbeiten" and "Neue Folge aus dieser Vorlage", nothing can be changed. In edit mode it is edited
/// like a DCP, except for Puntata, Data trasmissione and Durata, which belong to an episode; its songs are the
/// programme's signature tunes, which every new episode starts with. A preset is never uploaded or exported, has no
/// "Speichern unter…" and is not listed among the recent DCPs.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The open preset is in edit mode; false in view mode. Means nothing while a DCP is open.</summary>
    [ObservableProperty] private bool _isPresetEditing;

    /// <summary>The open document is a preset: a file in the library's presets folder.</summary>
    public bool IsPreset => IsPresetPath(FilePath);

    public bool IsPresetView => IsPreset && !IsPresetEditing;
    public bool IsPresetEdit => IsPreset && IsPresetEditing;

    /// <summary>The songs and the programme's fields can be changed: a DCP, or a preset in edit mode.</summary>
    public bool CanEditDocument => !IsPresetView;

    /// <summary>Puntata, Data trasmissione and Durata belong to one episode: disabled (and empty) in a preset.</summary>
    public bool CanEditEpisodeFields => !IsPreset;

    /// <summary>The dimmed songs area of a preset in view mode, with its two buttons.</summary>
    public bool ShowPresetOverlay => IsPresetView && IsSongsPage;

    /// <summary>"Vorlage: ZIPP TV", the strip at the top of the content area while a preset is open.</summary>
    public string PresetBannerText => IsPreset ? Loc.Format("Preset_Banner", Path.GetFileNameWithoutExtension(FilePath)) : "";

    private bool IsPresetPath(string? path) => path is not null && _library?.IsPreset(path) == true;

    partial void OnIsPresetEditingChanged(bool value) => OnFileStateChanged();

    private void OnDocumentKindChanged()
    {
        OnPropertyChanged(nameof(IsPreset));
        OnPropertyChanged(nameof(IsPresetView));
        OnPropertyChanged(nameof(IsPresetEdit));
        OnPropertyChanged(nameof(CanEditDocument));
        OnPropertyChanged(nameof(CanEditEpisodeFields));
        OnPropertyChanged(nameof(ShowPresetOverlay));
        OnPropertyChanged(nameof(PresetBannerText));
        OnPropertyChanged(nameof(ExportAreaSubtitle));
        UpdatePresetHighlight();
    }

    /// <summary>The open preset is highlighted in the drawer, like the open DCP among the recent ones.</summary>
    private void UpdatePresetHighlight()
    {
        foreach (var preset in Presets)
        {
            preset.IsCurrent = SamePath(preset.Path, FilePath);
        }
    }

    /// <summary>A click on a preset: the preset itself, in view mode, with the fold-out closed. Nothing is created.</summary>
    [RelayCommand]
    private async Task OpenPreset(PresetItem? preset)
    {
        if (preset is null || IsBusy)
        {
            return;
        }

        // The open preset again: it stays as it is, in its mode
        if (SamePath(preset.Path, FilePath))
        {
            Page = AppPage.Songs;
            return;
        }

        if (await LeaveDocumentAsync() && await TryOpenAsync(preset.Path, quiet: true))
        {
            Page = AppPage.Songs;
            IsStripExpanded = false;
        }
    }

    /// <summary>"Bearbeiten" in the banner, "Vorlage bearbeiten" in the dimmed songs area.</summary>
    [RelayCommand]
    private void EditPreset()
    {
        if (!IsPreset || IsBusy)
        {
            return;
        }

        IsPresetEditing = true;
        Page = AppPage.Songs;
    }

    /// <summary>"Fertig" in the banner: back to view mode, after the unsaved changes were saved or discarded.</summary>
    [RelayCommand]
    private async Task FinishPresetEdit()
    {
        if (!IsPresetEdit || IsBusy || FilePath is not { } path || !await LeaveDocumentAsync())
        {
            return;
        }

        // "Nicht speichern": view mode shows the file
        if (IsDirty)
        {
            await TryOpenAsync(path, quiet: true);
        }

        IsPresetEditing = false;
    }

    /// <summary>
    /// "Neue Folge" in the banner, "Neue Folge aus dieser Vorlage" in the dimmed songs area: a new episode with the
    /// preset's programme information and a copy of its signature tunes, numbered after the programme's last episode.
    /// Unsaved changes of the preset are asked about first.
    /// </summary>
    [RelayCommand]
    private async Task NewEpisodeFromPreset()
    {
        if (!IsPreset || IsBusy || FilePath is not { } path || !await LeaveDocumentAsync())
        {
            return;
        }

        Dcp dcp;
        try
        {
            dcp = DcpLibrary.CreateFromPreset(path);
        }
        catch (DcpFileException ex)
        {
            Report(ConsoleLevel.Warning, "Status_FileProblem", ex.Message);
            return;
        }

        dcp.Puntata = NextPuntataAfterLeaving(Programme.Of(dcp));
        StartNewDocument(dcp, dirty: false, "Status_NewFromPreset", Path.GetFileNameWithoutExtension(path));
        Page = AppPage.Songs;
        FocusBroadcastDate?.Invoke();
    }

    /// <summary>Saving a preset leaves out what belongs to an episode, in case an older preset still has it.</summary>
    private void ClearEpisodeFields()
    {
        if (_dcp.Puntata is null && _dcp.DataTrasmissione is null && _dcp.Durata == TimeSpan.Zero)
        {
            return;
        }

        _dcp.Puntata = null;
        _dcp.DataTrasmissione = null;
        _dcp.Durata = TimeSpan.Zero;
        Header.Refresh(nameof(DcpHeader.Puntata), nameof(DcpHeader.DataTrasmissione), nameof(DcpHeader.Durata));
    }
}

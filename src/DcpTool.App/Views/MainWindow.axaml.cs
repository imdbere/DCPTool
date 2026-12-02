using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DcpTool.App.Localisation;
using DcpTool.App.ViewModels;
using DcpTool.App.Views.Controls;
using DcpTool.Core.Persistence;

namespace DcpTool.App.Views;

/// <summary>
/// The window is the workflow (design "DCP Tool · plan and wireframes"): drawer, programme strip, the middle, and the
/// two areas at the bottom. Files can be dropped anywhere: songs are added, a .dcp is opened.
/// </summary>
public partial class MainWindow : Window
{
    private const double FieldMinWidth = 180;
    private const double FieldSpacing = 16;

    /// <summary>The width of each field in the fold-out, the same for the general fields and the documents' sections.</summary>
    public static readonly StyledProperty<double> FieldWidthProperty = AvaloniaProperty.Register<MainWindow, double>(nameof(FieldWidth), double.NaN);

    private Button _saveMoreButton = null!;
    private TextBox _broadcastDateBox = null!;
    private WrapPanel _fieldsPanel = null!;
    private ScrollViewer _fieldsScroll = null!;
    private ItemsControl _documentSections = null!;
    private SongsView _songs = null!;
    private readonly DispatcherTimer _dragLeave = new() { Interval = TimeSpan.FromMilliseconds(120) };

    // The user answered the prompt about unsaved changes (or there were none): the next Closing goes through
    private bool _closeAllowed;
    private bool _askingToClose;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        _saveMoreButton = this.FindControl<Button>("SaveMoreButton")!;
        _broadcastDateBox = this.FindControl<TextBox>("BroadcastDateBox")!;
        _fieldsPanel = this.FindControl<WrapPanel>("FieldsPanel")!;
        _fieldsScroll = this.FindControl<ScrollViewer>("FieldsScroll")!;
        _documentSections = this.FindControl<ItemsControl>("DocumentSectionList")!;
        _songs = this.FindControl<SongsView>("Songs")!;
    }

    public double FieldWidth
    {
        get => GetValue(FieldWidthProperty);
        set => SetValue(FieldWidthProperty, value);
    }

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => _dragLeave.Start());
        AddHandler(DragDrop.DropEvent, OnDrop);
        _dragLeave.Tick += (_, _) =>
        {
            // Leaving one element raises DragLeave even when the pointer is still over the window; a DragOver right after cancels this
            _dragLeave.Stop();
            if (Vm is { } vm)
            {
                vm.Drag = DragKind.None;
            }
        };
        Closing += OnClosing;
        Activated += (_, _) => Vm?.OnWindowActivated();
        _saveMoreButton.Click += (_, _) => ShowSaveMenu();

        // The programme's fields fill the width in columns of at least 180 px; the fold-out takes at most half the window
        _fieldsPanel.SizeChanged += (_, _) => LayOutFields();
        SizeChanged += (_, e) => _fieldsScroll.MaxHeight = Math.Max(160, Math.Floor(e.NewSize.Height / 2));
        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm)
            {
                return;
            }

            vm.CommitPendingEdits = () =>
            {
                _songs.CommitEdit();
                // Text boxes write their value when they lose the focus
                if (FocusManager?.GetFocusedElement() is TextBox box)
                {
                    BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
                }
            };
            vm.FocusBroadcastDate = () => Dispatcher.UIThread.Post(() =>
            {
                _broadcastDateBox.Focus();
                _broadcastDateBox.SelectAll();
            }, DispatcherPriority.Background);

            // After the fold-out has opened and laid out: its section at the top, the cursor in its first marked field
            vm.ShowDocumentSection = section => Dispatcher.UIThread.Post(() => ShowSection(section), DispatcherPriority.Background);
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void LayOutFields()
    {
        var width = _fieldsPanel.Bounds.Width;
        if (width <= 0)
        {
            return;
        }

        var columns = Math.Max(1, (int)((width + FieldSpacing) / (FieldMinWidth + FieldSpacing)));
        var itemWidth = Math.Floor((width - (columns - 1) * FieldSpacing) / columns);
        if (double.IsNaN(FieldWidth) || Math.Abs(FieldWidth - itemWidth) > 0.5)
        {
            FieldWidth = itemWidth;
        }
    }

    /// <summary>"Konfigurieren": scrolls the fold-out so the document's section starts at its top and focuses its first marked field.</summary>
    private void ShowSection(DocumentSection section)
    {
        UpdateLayout();
        if (_documentSections.ContainerFromItem(section) is not { } container
            || container.TranslatePoint(default, _fieldsScroll.Content as Visual ?? _fieldsScroll) is not { } at)
        {
            return;
        }

        _fieldsScroll.Offset = new Vector(_fieldsScroll.Offset.X, Math.Max(0, at.Y));
        var marked = container.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Classes.Contains("missing") && t.IsEffectivelyVisible);
        marked?.Focus();
    }

    /// <summary>
    /// Before the window closes: unsaved changes are asked about (Speichern / Nicht speichern / Abbrechen). When Windows
    /// shuts down nobody can answer, so the recovery snapshot keeps the work for the next start.
    /// </summary>
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        if (e.CloseReason == WindowCloseReason.OSShutdown)
        {
            vm.Shutdown(normal: false);
            return;
        }

        vm.CommitPendingEdits?.Invoke();
        if (_closeAllowed || !vm.IsDirty)
        {
            vm.Shutdown(normal: true);
            return;
        }

        e.Cancel = true;
        if (_askingToClose)
        {
            return;
        }

        _askingToClose = true;
        try
        {
            if (await vm.ConfirmCloseAsync())
            {
                _closeAllowed = true;
                Dispatcher.UIThread.Post(Close);
            }
        }
        finally
        {
            _askingToClose = false;
        }
    }

    /// <summary>
    /// The ▾ of the save button: Speichern unter…, Kopie als neuer DCP, Als Vorlage speichern, Löschen…. Hidden while a
    /// preset is open: it is renamed and deleted in the drawer.
    /// </summary>
    private void ShowSaveMenu()
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var saveAs = new MenuItem { Header = MenuHeader.WithKey(Loc.Get("Save_As"), Loc.Get("Save_AsKey")), Command = vm.SaveAsCommand };
        var copy = new MenuItem { Header = Loc.Get("Save_CopyAsNew"), Command = vm.CopyAsNewCommand };
        var preset = new MenuItem { Header = Loc.Get("Save_AsPreset"), Command = vm.SaveAsPresetCommand, IsEnabled = vm.HasLibrary };
        var delete = new MenuItem { Header = Loc.Get("Dcp_Delete"), Command = vm.DeleteDocumentCommand, IsEnabled = vm.FilePath is not null };
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight, Items = { saveAs, copy, new Separator(), preset, new Separator(), delete } };
        menu.ShowAt(_saveMoreButton);
    }

    // ---------------------------------------------------------------- drop anywhere

    private static List<string> DroppedPaths(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];

    private static bool IsDcp(string path) => path.EndsWith(DcpFile.Extension, StringComparison.OrdinalIgnoreCase);

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        _dragLeave.Stop();
        e.Handled = true;
        if (Vm is not { } vm || vm.IsBusy)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        var paths = DroppedPaths(e);
        if (paths.FirstOrDefault(IsDcp) is { } dcp)
        {
            // A .dcp opens; the rest of the drop is ignored then
            vm.DraggedDcpName = Path.GetFileName(dcp);
            vm.Drag = DragKind.Dcp;
            e.DragEffects = DragDropEffects.Copy;
        }
        else if (vm.CanEditDocument && paths.Any(vm.CanImportPath))
        {
            vm.Drag = DragKind.Songs;
            e.DragEffects = DragDropEffects.Copy;
        }
        else
        {
            vm.Drag = DragKind.None;
            e.DragEffects = DragDropEffects.None;
        }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        _dragLeave.Stop();
        if (Vm is not { } vm)
        {
            return;
        }

        vm.Drag = DragKind.None;
        var paths = DroppedPaths(e);
        if (paths.FirstOrDefault(IsDcp) is { } dcp)
        {
            await vm.OpenFileAsync(dcp);
            return;
        }

        var songs = paths.Where(vm.CanImportPath).ToList();
        if (songs.Count > 0)
        {
            await vm.ImportAsync(songs);
        }
    }
}

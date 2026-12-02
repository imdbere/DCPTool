using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DcpTool.App.Localisation;
using DcpTool.App.ViewModels;

namespace DcpTool.App.Views;

/// <summary>
/// The drawer (step 1): "Vorlagen" (presets), "Zuletzt bearbeitet" (with a right-click menu), the library folder and the
/// settings.
/// </summary>
public partial class DrawerView : UserControl
{
    private TextBox _presetEditorBox = null!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        _presetEditorBox = this.FindControl<TextBox>("PresetEditorBox")!;
    }

    public DrawerView()
    {
        InitializeComponent();

        // The ⋯ of a preset: update with the open DCP's programme information, rename, delete
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            // Made on the first click; from then on the button opens it itself (and shows it as open)
            if (e.Source is Button { DataContext: PresetItem preset, Flyout: null } button && button.Classes.Contains("presetMore") && Vm is { } vm)
            {
                var update = new MenuItem { Header = Loc.Get("Presets_Update"), Command = vm.UpdatePresetCommand, CommandParameter = preset };
                var rename = new MenuItem { Header = Loc.Get("Presets_Rename"), Command = vm.BeginRenamePresetCommand, CommandParameter = preset };
                var delete = new MenuItem { Header = Loc.Get("Presets_Delete"), Command = vm.DeletePresetCommand, CommandParameter = preset };
                var menu = new MenuFlyout { Placement = PlacementMode.RightEdgeAlignedTop, Items = { update, rename, new Separator(), delete } };
                button.Flyout = menu;
                menu.ShowAt(button);
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble);

        // Right-click on a recent DCP: the actions of the ▾ of Speichern, for that DCP (see MainViewModel.Library)
        AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (e.Source is Control { DataContext: RecentItem item } control && Vm is { } vm && !vm.IsBusy)
            {
                var hasFile = item.Path is not null;
                var menu = new MenuFlyout
                {
                    Items =
                    {
                        new MenuItem { Header = Loc.Get("Recent_ShowInFolder"), Command = vm.RevealRecentCommand, CommandParameter = item, IsEnabled = hasFile },
                        new MenuItem { Header = Loc.Get("Save_CopyAsNew"), Command = vm.CopyRecentAsNewCommand, CommandParameter = item },
                        new MenuItem { Header = Loc.Get("Save_AsPreset"), Command = vm.SaveRecentAsPresetCommand, CommandParameter = item, IsEnabled = vm.HasLibrary },
                        new Separator(),
                        new MenuItem { Header = Loc.Get("Dcp_Delete"), Command = vm.DeleteRecentCommand, CommandParameter = item, IsEnabled = hasFile },
                    },
                };
                menu.ShowAt(control, showAtPointer: true);
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble);

        // Leaving the rename box cancels, like Escape
        AddHandler(LostFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox box && box.Classes.Contains("presetRename") && box.IsVisible && Vm is { IsPresetEditorOpen: true } vm)
            {
                vm.CancelPresetEditorCommand.Execute(null);
            }
        }, RoutingStrategies.Bubble);

        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm)
            {
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.IsPresetEditorOpen) && vm.IsPresetEditorOpen)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            // Renaming: the box in the preset's row; a new preset: the box below the list
                            var box = this.GetVisualDescendants().OfType<TextBox>()
                                .FirstOrDefault(t => t.Classes.Contains("presetRename") && t.IsEffectivelyVisible) ?? _presetEditorBox;
                            box.Focus();
                            box.SelectAll();
                        }, DispatcherPriority.Background);
                    }
                };
            }
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;
}

using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CohConverter.App.ViewModels;

namespace CohConverter.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // The selected-tab line spans the header text instead of the theme's short stub.
        TemplateAppliedEvent.AddClassHandler<TabItem>((tab, e) =>
        {
            if (e.NameScope.Find<Avalonia.Controls.Shapes.Rectangle>("PART_SelectedPipe") is not { } pipe) return;
            pipe.Width = double.NaN;
            pipe.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            pipe.Margin = new Avalonia.Thickness(tab.Padding.Left, 0, tab.Padding.Right, 0);
            void Sync() => pipe.Opacity = tab.IsSelected ? 1 : 0; // opacity, so the tab height never jumps
            Sync();
            tab.PropertyChanged += (_, a) => { if (a.Property == TabItem.IsSelectedProperty) Sync(); };
        });
        Opened += async (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.Settings.PickFolder = async () =>
            {
                var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Choose your Homecoming install folder",
                    AllowMultiple = false,
                });
                return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
            };
            vm.CopyText = async text =>
            {
                if (Clipboard is { } cb) await cb.SetTextAsync(text);
            };
            vm.Sim.CopyText = vm.CopyText;
            vm.Sim.SaveText = async (name, text) =>
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save the simulation report",
                    SuggestedFileName = name,
                    DefaultExtension = "txt",
                    FileTypeChoices = new[] { new FilePickerFileType("Text") { Patterns = new[] { "*.txt" } } },
                });
                if (file is null) return false;
                await using var stream = await file.OpenWriteAsync();
                await using var writer = new System.IO.StreamWriter(stream);
                await writer.WriteAsync(text);
                return true;
            };
            await vm.InitializeAsync();
        };
    }
}

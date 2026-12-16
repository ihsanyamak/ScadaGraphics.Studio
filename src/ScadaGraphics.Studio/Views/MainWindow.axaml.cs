using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ScadaGraphics.Cad;
using ScadaGraphics.Studio.ViewModels;

namespace ScadaGraphics.Studio.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        CadViewport.CropSelected += OnCadViewportCropSelected;
        CadViewport.BlockPicked += OnCadViewportBlockPicked;
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.TryGetFiles() is { Length: > 0 }
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is null) return;
        IStorageItem[]? items = e.DataTransfer.TryGetFiles();
        if (items is null || items.Length == 0) return;

        var paths = items
            .Select(i => i.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (paths.Count > 0)
            ViewModel.ImportExternalFiles(paths);
    }

    private async void OnOpenVaultClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Existing SCADA Symbol Vault Folder",
            AllowMultiple = false
        });
        string? path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { ViewModel.LoadVaultDirectory(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Open vault failed: {ex.Message}"; }
        }
    }

    private async void OnNewVaultClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Folder to Initialize New SCADA Symbol Vault",
            AllowMultiple = false
        });
        string? path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { ViewModel.InitializeNewVaultDirectory(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Init vault failed: {ex.Message}"; }
        }
    }

    private async void OnImportFileClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import External .svg, .svghmi, or AutoCAD .dwg/.dxf Graphics",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("SVG / SVGHMI / AutoCAD DWG & DXF") { Patterns = ["*.svg", "*.svghmi", "*.dwg", "*.dxf"] },
                new FilePickerFileType("AutoCAD Drawing (.dwg, .dxf)") { Patterns = ["*.dwg", "*.dxf"] },
                new FilePickerFileType("SVG / WinCC SVGHMI") { Patterns = ["*.svg", "*.svghmi"] },
                FilePickerFileTypes.All
            ]
        });

        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
        if (paths.Count > 0)
            ViewModel.ImportExternalFiles(paths);
    }

    private async void OnOpenCadClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open AutoCAD .dwg or .dxf Drawing for SCADA Optimization",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("AutoCAD Drawing (.dwg, .dxf)") { Patterns = ["*.dwg", "*.dxf"] },
                FilePickerFileTypes.All
            ]
        });

        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            ViewModel.LoadCadFile(path);
            ViewModel.SelectedCenterTabIndex = 2;
        }
    }

    private async void OnLoadThemeClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load Custom SCADA Theme (theme.json)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("SCADA Theme JSON") { Patterns = ["*.json"] }
            ]
        });

        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { ViewModel.LoadCustomThemeFile(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Theme load failed: {ex.Message}"; }
        }
    }

    private async void OnLoadStateMapClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load Custom State-Color Map (state-map.json)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("State-Color Map JSON") { Patterns = ["*.json"] }
            ]
        });

        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { ViewModel.LoadCustomStateMapFile(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"State map load failed: {ex.Message}"; }
        }
    }

    private async void OnSaveStateMapClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Active State-Color Map Template (state-map.json)",
            SuggestedFileName = $"{ViewModel.SelectedStateMap.Id}.json",
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("State-Color Map JSON") { Patterns = ["*.json"] }
            ]
        });

        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { ViewModel.SaveCurrentStateMapFile(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"State map save failed: {ex.Message}"; }
        }
    }

    private async void OnExportSymbolClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Target SCADA Export / TIA Portal Project Folder",
            AllowMultiple = false
        });
        string? path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { await ViewModel.ExportCurrentSymbolAsync(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Export failed: {ex.Message}"; }
        }
    }

    private async void OnExportOpennessVectorsClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Folder for TIA Portal V20 Openness Native Vector Screen (.xml + Importer)",
            AllowMultiple = false
        });
        string? path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { await ViewModel.ExportNativeVectorsToFolderAsync(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Openness vector export failed: {ex.Message}"; }
        }
    }

    private async void OnExportPackClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Target Folder to Deploy SCADA Project Pack",
            AllowMultiple = false
        });
        string? path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { await ViewModel.ExportSelectedPackAsync(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Deploy failed: {ex.Message}"; }
        }
    }

    private async void OnCopyXmlClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || Clipboard is null) return;
        await Clipboard.SetTextAsync(ViewModel.SvgHmiXml);
        ViewModel.StatusMessage = "Copied .svghmi XML to clipboard.";
    }

    private void OnCadViewportCropSelected(CadWorldBounds bounds, CadCropMode mode)
    {
        ViewModel?.ApplyCadCrop(bounds, mode);
    }

    private void OnCadViewportBlockPicked(CadBlockInstanceBox block)
    {
        ViewModel?.SelectPickedCadBlock(block);
    }

    private void OnCadZoomInClick(object? sender, RoutedEventArgs e) => CadViewport.ZoomByStep(1.35);
    private void OnCadZoomOutClick(object? sender, RoutedEventArgs e) => CadViewport.ZoomByStep(1.0 / 1.35);
    private void OnCadFitViewClick(object? sender, RoutedEventArgs e) => CadViewport.FitToDrawing();
    private void OnCadZoomToCropClick(object? sender, RoutedEventArgs e) => CadViewport.ZoomToActiveCrop();
}

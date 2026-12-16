using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Xml.Linq;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScadaGraphics.Cad;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Export.Citect;
using ScadaGraphics.Core.Export.TiaPortal;
using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;
using ScadaGraphics.Studio.Controls;
using ScadaGraphics.Studio.Services;

namespace ScadaGraphics.Studio.ViewModels;

public sealed partial class EditableParamItem : ObservableObject
{
    private readonly Action<EditableParamItem>? _onChanged;

    public string Name { get; }
    public string Type { get; }
    public string DefaultValue { get; }

    [ObservableProperty]
    private string _overrideValue;

    public bool HasCustomOverride => !string.Equals(OverrideValue, DefaultValue, StringComparison.Ordinal);

    public EditableParamItem(string name, string type, string defaultValue, string overrideValue, Action<EditableParamItem>? onChanged = null)
    {
        Name = name;
        Type = type;
        DefaultValue = defaultValue;
        _overrideValue = overrideValue;
        _onChanged = onChanged;
    }

    partial void OnOverrideValueChanged(string value) => _onChanged?.Invoke(this);
}

public sealed record MatrixTileItem(string Caption, WriteableBitmap Bitmap);

public sealed record ScadaTargetOption(ScadaTarget Target, string Label, string DeployHint);

public sealed record CadAutoBindOption(string Label, DynamicBindMode? Mode, bool AddBadges);

public sealed class StateChipItem
{
    public StateColorRule Rule { get; }
    public int Value => Rule.Value;
    public string ChipLabel => Rule.Flashes ? $"{Rule.Value} {Rule.Name} *" : $"{Rule.Value} {Rule.Name}";
    public string TooltipText => Rule.Flashes
        ? $"{Rule.Value}: {Rule.Name} — {Rule.NormalizedFillHex} (WinCC BGR {Rule.WinCcColorRefBgr}, Flashes ↔ {Rule.FlashAltColorHex})"
        : $"{Rule.Value}: {Rule.Name} — {Rule.NormalizedFillHex} (WinCC BGR {Rule.WinCcColorRefBgr})";
    public IBrush SwatchBrush { get; }

    public StateChipItem(StateColorRule rule)
    {
        Rule = rule;
        SwatchBrush = Color.TryParse(rule.NormalizedFillHex, out Color c)
            ? new SolidColorBrush(c)
            : new SolidColorBrush(Color.Parse("#C0C0C0"));
    }
}

public sealed class BindableTargetItem
{
    public BindableTargetInfo Info { get; }
    public string Label => Info.Label;
    public string KindBadge => Info.Kind switch
    {
        BindTargetKind.AllShapes => "ALL",
        BindTargetKind.LayerOrGroup => "LAYER",
        BindTargetKind.FillColor => "FILL",
        BindTargetKind.StrokeColor => "STROKE",
        BindTargetKind.ElementId => "SHAPE",
        _ => "TARGET"
    };
    public string StatusBadge => Info.IsAlreadyBound ? "BOUND" : (Info.HasClosedShapes ? "CLOSED" : "OPEN");
    public IBrush SwatchBrush { get; }

    public BindableTargetItem(BindableTargetInfo info)
    {
        Info = info;
        SwatchBrush = !string.IsNullOrWhiteSpace(info.SampleColorHex) && Color.TryParse(info.SampleColorHex, out Color c)
            ? new SolidColorBrush(c)
            : new SolidColorBrush(Color.Parse("#64748B"));
    }
}

public sealed partial class CadLayerToggleItem : ObservableObject
{
    private readonly Action _onChanged;

    public CadLayerInfo Info { get; }
    public string Name => Info.Name;
    public int EntityCount => Info.EntityCount;
    public string BadgeText => Info.IsNoisyByDefault ? "NOISY" : (Info.IsFrozen || !Info.IsOn ? "HIDDEN" : string.Empty);
    public IBrush ColorBrush { get; }

    [ObservableProperty]
    private bool _isIncluded;

    public CadLayerToggleItem(CadLayerInfo info, bool isIncluded, Action onChanged)
    {
        Info = info;
        _isIncluded = isIncluded;
        _onChanged = onChanged;
        ColorBrush = Color.TryParse(info.ColorHex, out Color c)
            ? new SolidColorBrush(c)
            : new SolidColorBrush(Color.Parse("#94A3B8"));
    }

    partial void OnIsIncludedChanged(bool value) => _onChanged();
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SkiaSvgRenderer _renderer = new();
    private SymbolVault _vault = null!;
    private RtpuScope _lastEvalScope = new();
    private bool _suppressRefresh;
    private CadLoadedDocument? _loadedCad;
    private CadImportResult? _lastCadResult;
    private bool _suppressCadRefresh;

    public ObservableCollection<VaultSymbolEntry> FilteredSymbols { get; } = [];
    public ObservableCollection<ProjectExportPack> VaultPacks { get; } = [];
    public ObservableCollection<ScadaTheme> AvailableThemes { get; } = [];
    public ObservableCollection<StateColorMap> AvailableStateMaps { get; } = [];
    public ObservableCollection<StateChipItem> QuickStateChips { get; } = [];
    public ObservableCollection<EditableParamItem> Parameters { get; } = [];
    public ObservableCollection<LintDiagnostic> LintDiagnostics { get; } = [];
    public ObservableCollection<MatrixTileItem> MatrixTiles { get; } = [];
    public ObservableCollection<BindableTargetItem> BindableTargets { get; } = [];
    private readonly List<CadLayerToggleItem> _allCadLayers = [];
    public ObservableCollection<CadBlockInfo> CadBlocks { get; } = [];
    public ObservableCollection<CadLayerToggleItem> CadLayers { get; } = [];

    public IReadOnlyList<string> Categories { get; } =
    [
        "All", "BulkProcess", "FluidMechanical", "ThermalProcess", "ElectricalPiping", "CAD", "Imported"
    ];

    public IReadOnlyList<ScadaTargetOption> ScadaTargets { get; } =
    [
        new(ScadaTarget.WinCcUnified, "WinCC Unified (TIA V16-V20+)", "UserFiles/SvgControls/<Category>/*.svghmi"),
        new(ScadaTarget.WinCcRtProfV20, "WinCC RT Prof V20 (Dynamic + Faceplates)", "Portal V20\\Data\\Hmi\\RTProfSvgHmiControls\\IndustryGraphicLibrary\\Custom\\*.svghmi + Faceplates"),
        new(ScadaTarget.WinCcRtProfLegacy, "WinCC RT Prof V15-18 / Comfort", "MyGraphics/* (.svg/.emf/.png + Graphic List CSV/JSON/MD)"),
        new(ScadaTarget.WinCcClassic, "WinCC Classic (V7.5 SP2 / V8.0)", "GraCS/SVGLibrary/*.svghmi + GraCS/Symbols/*.emf/.png"),
        new(ScadaTarget.WinCcOa, "WinCC OA (Native XML Panels + CTRL)", "panels/objects/*.xml + scripts/libs/*_dpConnect.ctl + pictures/svg/*.svg"),
        new(ScadaTarget.CitectClassic, "Classic Citect SCADA (7.10-2016) — Native Vector + BMP", "CitectNativeVectors/*.vbs + CitectSymbols/*.bmp/.emf"),
        new(ScadaTarget.IgnitionWeb, "Ignition Perspective / Web SCADA", "Clean semantic-ID .svg")
    ];

    public IReadOnlyList<CadAutoBindOption> CadAutoBindOptions { get; } =
    [
        new("Static Optimized SVG/Widget", null, false),
        new("1-Click BodyColor (WinCC Square BackColor)", DynamicBindMode.DirectBodyColor, false),
        new("1-Click StrokeColor (CAD Wireframe Color)", DynamicBindMode.DirectStrokeColor, false),
        new("1-Click Active State Map (Fill)", DynamicBindMode.StateColorFill, false),
        new("1-Click Active State Map (Fill + ISA-101 Badges)", DynamicBindMode.StateColorFill, true),
        new("1-Click Active State Map (Stroke + ISA-101 Badges)", DynamicBindMode.StateColorStroke, true)
    ];

    public IReadOnlyList<int> CadDecimalOptions { get; } = [0, 1, 2, 3];

    public IReadOnlyList<EquipmentState> States { get; } = EquipmentStateInfo.AllStates;
    public IReadOnlyList<SvgHmiDtdVersion> DtdVersions { get; } = [SvgHmiDtdVersion.Svg14, SvgHmiDtdVersion.Svg18, SvgHmiDtdVersion.Svg19];

    [ObservableProperty] private string _vaultPath = string.Empty;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedCategory = "All";
    [ObservableProperty] private VaultSymbolEntry? _selectedSymbol;
    [ObservableProperty] private ProjectExportPack? _selectedPack;

    [ObservableProperty] private ScadaTheme _selectedTheme = ScadaThemeRegistry.Isa101;
    [ObservableProperty] private StateColorMap _selectedStateMap = null!;
    [ObservableProperty] private int _selectedStateValue = 1;
    [ObservableProperty] private string _selectedStateBadgeText = "1 Running";
    [ObservableProperty] private string _stateMapSummaryText = string.Empty;
    [ObservableProperty] private string _binderStateFillLabel = "State 0..5 Fill";
    [ObservableProperty] private string _binderStateStrokeLabel = "State 0..5 Stroke";
    [ObservableProperty] private ScadaTargetOption _selectedTarget;
    [ObservableProperty] private SvgHmiDtdVersion _selectedDtdVersion = SvgHmiDtdVersion.Svg14;

    [ObservableProperty] private EquipmentState _selectedState = EquipmentState.Running;
    [ObservableProperty] private double _fillLevel = 65;
    [ObservableProperty] private double _position = 50;
    [ObservableProperty] private int _activePath;
    [ObservableProperty] private int _selectedRotation;
    [ObservableProperty] private string _equipmentLabel = "EQ-101";
    [ObservableProperty] private string _processValue = "42.5";

    [ObservableProperty] private string _canvasBgHex = "#D6DCE2";
    [ObservableProperty] private IBrush _canvasBackgroundBrush = new SolidColorBrush(Color.Parse("#D6DCE2"));
    [ObservableProperty] private int _previewZoom = 2;
    [ObservableProperty] private bool _previewCitectNonAaBmp;
    [ObservableProperty] private int _selectedCenterTabIndex;

    [ObservableProperty] private WriteableBitmap? _previewBitmap;
    [ObservableProperty] private string _svgHmiXml = string.Empty;
    [ObservableProperty] private string _evaluatedSvgXml = string.Empty;
    [ObservableProperty] private string _lintSummaryText = "XSD Clean";
    [ObservableProperty] private IBrush _lintBadgeBrush = new SolidColorBrush(Color.Parse("#16A34A"));
    [ObservableProperty] private string _statusMessage = "Ready.";
    [ObservableProperty] private string _renderTimingText = "0 ms";

    [ObservableProperty] private string _rtpuTestExpression = "{{ Converter.RGBA(Converter.Darker(LocalProps.StateColor, 0.25)) }}";
    [ObservableProperty] private string _rtpuTestResult = string.Empty;

    [ObservableProperty] private string _newParamName = string.Empty;
    [ObservableProperty] private string _newParamType = "number";
    [ObservableProperty] private string _newParamDefault = "0";

    // 1-Click Dynamic Color & State Binder state
    [ObservableProperty] private BindableTargetItem? _selectedBindTarget;
    [ObservableProperty] private bool _binderAddIsaBadges = true;
    [ObservableProperty] private string _binderStatusText = "Select a layer, group, or color and bind in 1 click.";
    [ObservableProperty] private string _quickBodyColorHex = "#22C55E";
    [ObservableProperty] private string _opennessAppearanceTagName = "Status";
    [ObservableProperty] private bool _opennessGroupShapes;

    // AutoCAD .DWG / .DXF Importer & Size Optimizer state
    [ObservableProperty] private string _cadLoadedTitle = "No CAD file loaded — drop or open any .dwg / .dxf drawing.";
    [ObservableProperty] private bool _hasLoadedCad;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveCadSelection))]
    private CadBlockInfo? _selectedCadBlock;
    [ObservableProperty] private CadViewportScene? _cadViewportScene;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCadToolBoxCrop), nameof(IsCadToolPickBlock), nameof(IsCadToolPan))]
    private CadViewportToolMode _cadToolMode = CadViewportToolMode.BoxCrop;
    [ObservableProperty] private bool _cadDarkCanvas = true;
    [ObservableProperty] private bool _cadPreviewIsolatedOutput;
    [ObservableProperty] private bool _cadHideEmptyLayers = true;
    [ObservableProperty] private string _cadHideEmptyLabel = "Hide empty layers (0)";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveCadCrop), nameof(HasActiveCadSelection))]
    private CadWorldBounds? _activeCadCropBounds;
    [ObservableProperty] private CadCropMode _activeCadCropMode = CadCropMode.WindowInside;
    [ObservableProperty] private string _cadSelectionBadge = "Full Drawing";
    [ObservableProperty] private string _cadImportSymbolName = string.Empty;
    [ObservableProperty] private bool _cadFilterNoisyLayers = true;
    [ObservableProperty] private double _cadSimplifyTolerance = 0.5;
    [ObservableProperty] private double _cadMinFeatureSize = 0.35;
    [ObservableProperty] private int _cadDecimalPlaces = 1;
    [ObservableProperty] private bool _cadMergePaths = true;
    [ObservableProperty] private bool _cadSolidBodySilhouette = true;
    [ObservableProperty] private bool _cadRemapWhiteLines = true;
    [ObservableProperty] private bool _cadIncludeText = true;
    [ObservableProperty] private bool _cadIncludeHatches = true;
    [ObservableProperty] private CadAutoBindOption _selectedCadAutoBind;
    [ObservableProperty] private string _cadStatsHeadline = "Waiting for .dwg / .dxf input...";
    [ObservableProperty] private string _cadStatsDetail = string.Empty;
    [ObservableProperty] private WriteableBitmap? _cadPreviewBitmap;

    public bool IsCadToolBoxCrop => CadToolMode == CadViewportToolMode.BoxCrop;
    public bool IsCadToolPickBlock => CadToolMode == CadViewportToolMode.PickBlock;
    public bool IsCadToolPan => CadToolMode == CadViewportToolMode.Pan;
    public bool HasActiveCadCrop => ActiveCadCropBounds.HasValue;
    public bool HasActiveCadSelection =>
        ActiveCadCropBounds.HasValue ||
        (SelectedCadBlock is not null && !SelectedCadBlock.Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase));

    public MainWindowViewModel()
    {
        _selectedTarget = ScadaTargets[0];
        _selectedCadAutoBind = CadAutoBindOptions[1]; // Default: 1-Click BodyColor!
        foreach (ScadaTheme t in ScadaThemeRegistry.BuiltInThemes)
            AvailableThemes.Add(t);
        foreach (StateColorMap m in StateColorMapRegistry.CreateBuiltInMaps(SelectedTheme))
            AvailableStateMaps.Add(m);
        _selectedStateMap = AvailableStateMaps[0];
        RebuildQuickStateChips();

        string defaultVaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ScadaGraphics.Studio",
            "DefaultVault");

        if (File.Exists(Path.Combine(defaultVaultDir, SymbolVaultService.VaultIndexFileName)))
            LoadVaultDirectory(defaultVaultDir);
        else
            InitializeNewVaultDirectory(defaultVaultDir, "Default SCADA Symbol Vault");
    }

    public void LoadVaultDirectory(string directory)
    {
        _vault = SymbolVaultService.OpenVault(directory);
        VaultPath = _vault.RootDirectory;
        SyncVaultCollections();
        StatusMessage = $"Opened vault '{_vault.Index.Name}' ({_vault.Symbols.Count} symbols, {_vault.Packs.Count} packs).";
    }

    public void InitializeNewVaultDirectory(string directory, string name = "SCADA Symbol Library")
    {
        _vault = SymbolVaultService.InitializeVault(directory, name, seedBuiltinCatalog: true);
        VaultPath = _vault.RootDirectory;
        SyncVaultCollections();
        StatusMessage = $"Initialized vault '{_vault.Index.Name}' with {_vault.Symbols.Count} built-in industrial symbols.";
    }

    public void LoadCustomThemeFile(string themeJsonPath)
    {
        ScadaTheme loaded = ScadaTheme.LoadFromFile(themeJsonPath);
        ScadaTheme? existing = AvailableThemes.FirstOrDefault(t => t.Id.Equals(loaded.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            AvailableThemes.Remove(existing);
        AvailableThemes.Add(loaded);
        SelectedTheme = loaded;
        StatusMessage = $"Loaded custom theme '{loaded.Name}' from {Path.GetFileName(themeJsonPath)}.";
    }

    public void LoadCustomStateMapFile(string stateMapJsonPath)
    {
        StateColorMap loaded = StateColorMap.LoadFromFile(stateMapJsonPath);
        StateColorMap? existing = AvailableStateMaps.FirstOrDefault(m => m.Id.Equals(loaded.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            AvailableStateMaps.Remove(existing);
        AvailableStateMaps.Add(loaded);
        SelectedStateMap = loaded;
        StatusMessage = $"Loaded state-color map '{loaded.Name}' ({loaded.Rules.Count} rules, {loaded.GetDistinctColorGroups().Count} unique colors) from {Path.GetFileName(stateMapJsonPath)}.";
    }

    public void SaveCurrentStateMapFile(string stateMapJsonPath)
    {
        SelectedStateMap.SaveToFile(stateMapJsonPath);
        StatusMessage = $"Saved state-color map '{SelectedStateMap.Name}' to {Path.GetFileName(stateMapJsonPath)}.";
    }

    public void ImportExternalFiles(IReadOnlyList<string> filePaths)
    {
        VaultSymbolEntry? lastImported = null;
        string? firstCadPath = null;
        int totalFixes = 0;
        var failures = new List<string>();

        foreach (string path in filePaths)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".dwg" or ".dxf")
            {
                firstCadPath ??= path;
                continue;
            }
            if (ext is not (".svg" or ".svghmi"))
                continue;

            try
            {
                var (entry, sres) = SymbolVaultService.ImportExternalFile(
                    _vault, path, category: "Imported", autoSanitize: true, wrapAsWidget: true);
                lastImported = entry;
                totalFixes += sres?.ChangesApplied.Count ?? 0;
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        if (lastImported is not null)
        {
            RefreshSymbolFilter();
            SelectedSymbol = lastImported;
        }

        if (firstCadPath is not null)
        {
            LoadCadFile(firstCadPath);
            SelectedCenterTabIndex = 2; // Switch straight to CAD Importer & Size Optimizer tab
            return;
        }

        if (lastImported is not null)
        {
            string errSuffix = failures.Count > 0 ? $" ({failures.Count} file(s) failed)" : string.Empty;
            StatusMessage = $"Imported & auto-sanitized '{lastImported.DisplayName}' ({totalFixes} XSD fix(es) applied){errSuffix}.";
        }
        else if (failures.Count > 0)
        {
            StatusMessage = $"Import failed: {string.Join(" | ", failures)}";
        }
        else
        {
            StatusMessage = "No .svg, .svghmi, .dxf, or .dwg files found in selection.";
        }
    }

    public void LoadCadFile(string filePath)
    {
        try
        {
            _suppressCadRefresh = true;
            _loadedCad = CadImporter.Load(filePath);
            HasLoadedCad = true;
            ActiveCadCropBounds = null;
            CadPreviewIsolatedOutput = false;

            CadDrawingSummary sum = _loadedCad.Summary;
            CadLoadedTitle = $"{sum.FileName}  ·  {sum.Format} ({sum.CadVersion})  ·  {sum.TotalModelSpaceEntities:N0} entities";
            CadImportSymbolName = Path.GetFileNameWithoutExtension(sum.FileName);

            CadBlocks.Clear();
            foreach (CadBlockInfo b in sum.Blocks)
                CadBlocks.Add(b);
            SelectedCadBlock = CadBlocks.FirstOrDefault();

            PopulateCadLayersForCurrentBlock();
        }
        catch (Exception ex)
        {
            StatusMessage = $"CAD load failed: {ex.Message}";
            CadStatsHeadline = $"Error: {ex.Message}";
            return;
        }
        finally
        {
            _suppressCadRefresh = false;
        }

        RefreshCadAll();
        int namedBlocks = Math.Max(0, _loadedCad.Summary.Blocks.Count - 1);
        StatusMessage = $"Loaded '{_loadedCad.Summary.FileName}' ({_loadedCad.Summary.TotalModelSpaceEntities:N0} entities, {namedBlocks} blocks) — scroll to zoom, drag L→R (Inside) or R→L (Crossing) to box-crop, or use Pick Block.";
    }

    private void PopulateCadLayersForCurrentBlock()
    {
        if (_loadedCad is null) return;
        IReadOnlyList<CadLayerInfo> layers = CadImporter.GetLayersForBlock(_loadedCad, SelectedCadBlock?.Name);
        _allCadLayers.Clear();
        foreach (CadLayerInfo l in layers)
        {
            bool include = (!CadFilterNoisyLayers || !l.IsNoisyByDefault) && l.IsOn && !l.IsFrozen;
            _allCadLayers.Add(new CadLayerToggleItem(l, include, RefreshCadAll));
        }
        RebuildVisibleCadLayers();
    }

    private void RebuildVisibleCadLayers()
    {
        int emptyCount = _allCadLayers.Count(l => l.EntityCount == 0);
        CadHideEmptyLabel = $"Hide empty layers ({emptyCount})";
        CadLayers.Clear();
        foreach (CadLayerToggleItem item in _allCadLayers)
        {
            if (!CadHideEmptyLayers || item.EntityCount > 0)
                CadLayers.Add(item);
        }
    }

    [RelayCommand] private void SetCadToolBoxCrop() => CadToolMode = CadViewportToolMode.BoxCrop;
    [RelayCommand] private void SetCadToolPickBlock() => CadToolMode = CadViewportToolMode.PickBlock;
    [RelayCommand] private void SetCadToolPan() => CadToolMode = CadViewportToolMode.Pan;

    [RelayCommand]
    private void ResetCadSelection()
    {
        if (_loadedCad is null) return;
        _suppressCadRefresh = true;
        ActiveCadCropBounds = null;
        CadPreviewIsolatedOutput = false;
        CadBlockInfo? modelSpace = CadBlocks.FirstOrDefault(b =>
            b.Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase));
        if (modelSpace is not null && !ReferenceEquals(SelectedCadBlock, modelSpace))
        {
            SelectedCadBlock = modelSpace;
            PopulateCadLayersForCurrentBlock();
        }
        CadImportSymbolName = Path.GetFileNameWithoutExtension(_loadedCad.Summary.FileName);
        _suppressCadRefresh = false;
        RefreshCadAll();
        StatusMessage = "Reset CAD selection to full drawing.";
    }

    public void ApplyCadCrop(CadWorldBounds bounds, CadCropMode mode)
    {
        if (_loadedCad is null) return;
        ActiveCadCropBounds = bounds.Normalized();
        ActiveCadCropMode = mode;

        string fileBase = Path.GetFileNameWithoutExtension(_loadedCad.Summary.FileName);
        if (string.IsNullOrWhiteSpace(CadImportSymbolName) ||
            CadImportSymbolName.Equals(fileBase, StringComparison.OrdinalIgnoreCase))
        {
            CadImportSymbolName = $"{fileBase}_Equipment";
        }

        RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
        string modeText = mode == CadCropMode.WindowInside ? "Window (Inside)" : "Crossing";
        if (_lastCadResult is not null)
        {
            CadImportStats st = _lastCadResult.Stats;
            StatusMessage = st.OutputElementCount > 0
                ? $"Cropped [{modeText}]: {st.RawEntityCount:N0} entities -> {st.OutputElementCount:N0} SVG elements ({st.OutputBytes / 1024.0:0.1} KB). Toggle 'Preview Final SVG' or click 'Import Selection to Vault'."
                : $"Crop [{modeText}] captured 0 entities — drag Right→Left (Crossing) or widen the box around the equipment.";
        }
    }

    public void SelectPickedCadBlock(CadBlockInstanceBox block)
    {
        if (_loadedCad is null) return;

        CadBlockInfo? namedBlock = CadBlocks.FirstOrDefault(b =>
            !b.Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase) &&
            b.Name.Equals(block.BlockName, StringComparison.OrdinalIgnoreCase));

        if (namedBlock is not null)
        {
            _suppressCadRefresh = true;
            ActiveCadCropBounds = null;
            SelectedCadBlock = namedBlock;
            PopulateCadLayersForCurrentBlock();
            CadImportSymbolName = SanitizeCadSymbolName(namedBlock.Name);
            _suppressCadRefresh = false;
            RefreshCadAll();
            StatusMessage = $"Picked AutoCAD block '{namedBlock.Name}' ({namedBlock.EntityCount:N0} entities) — isolated cleanly without external process lines.";
        }
        else
        {
            double pad = Math.Max(block.Bounds.Width, block.Bounds.Height) * 0.015;
            ActiveCadCropBounds = block.Bounds.Inflate(Math.Max(1e-3, pad));
            ActiveCadCropMode = CadCropMode.WindowInside;
            CadImportSymbolName = SanitizeCadSymbolName(block.BlockName);
            RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
            StatusMessage = $"Isolated block instance '{block.BlockName}' via Window (Inside) crop.";
        }
    }

    [RelayCommand]
    private void SelectCleanCadLayers()
    {
        _suppressCadRefresh = true;
        foreach (CadLayerToggleItem item in _allCadLayers)
            item.IsIncluded = !item.Info.IsNoisyByDefault && item.Info.IsOn && !item.Info.IsFrozen;
        _suppressCadRefresh = false;
        RefreshCadAll();
    }

    [RelayCommand]
    private void SelectAllCadLayers()
    {
        _suppressCadRefresh = true;
        foreach (CadLayerToggleItem item in _allCadLayers)
            item.IsIncluded = true;
        _suppressCadRefresh = false;
        RefreshCadAll();
    }

    [RelayCommand]
    private void ImportOptimizedCadToVault()
    {
        if (_loadedCad is null || _lastCadResult is null)
        {
            StatusMessage = "Load a .dwg or .dxf file first.";
            return;
        }
        if (_lastCadResult.Stats.OutputElementCount == 0)
        {
            StatusMessage = "Current CAD crop/selection contains 0 geometry elements. Widen the box or try Right→Left (Crossing) drag.";
            return;
        }

        try
        {
            string finalXml = BuildBoundCadSvgHmi(out string baseName, out bool bound, out string bindFallbackNote);

            CadImportStats st = _lastCadResult.Stats;
            string deltaStr = FormatDeltaPercent(st.SizeReductionPercent);
            string cropNote = ActiveCadCropBounds.HasValue ? $" [{ActiveCadCropMode} crop]" : string.Empty;
            var tags = new List<string> { "cad", _loadedCad.Summary.Format.ToLowerInvariant() };
            if (ActiveCadCropBounds.HasValue)
                tags.Add("cropped");

            var (entry, _) = SymbolVaultService.ImportXmlContent(
                _vault,
                finalXml,
                baseName,
                category: "CAD",
                description: $"CAD import from {_loadedCad.Summary.FileName} [{st.SourceBlockName}]{cropNote}: {st.RawEntityCount} entities -> {st.OutputElementCount} SVG elements ({st.OutputBytes / 1024.0:0.1} KB, {deltaStr}).",
                tags: tags,
                sourceKind: VaultSymbolSourceKind.ImportedCad,
                autoSanitize: !bound,
                wrapAsWidget: true);

            RefreshSymbolFilter();
            SelectedSymbol = entry;
            SelectedCenterTabIndex = 0; // Jump to Live Simulator so engineer can immediately test State / BodyColor!
            StatusMessage = $"Imported CAD '{entry.DisplayName}' ({st.OutputBytes / 1024.0:0.1} KB, {deltaStr}){bindFallbackNote} into Vault.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"CAD vault import failed: {ex.Message}";
        }
    }

    private string BuildBoundCadSvgHmi(out string baseName, out bool bound, out string bindFallbackNote)
    {
        baseName = SanitizeCadSymbolName(CadImportSymbolName);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = Path.GetFileNameWithoutExtension(_loadedCad!.Summary.FileName);
            if (!string.IsNullOrWhiteSpace(SelectedCadBlock?.Name) &&
                !SelectedCadBlock.Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase))
            {
                baseName = $"{baseName}-{SelectedCadBlock.Name}";
            }
            else if (ActiveCadCropBounds.HasValue)
            {
                baseName = $"{baseName}-Crop";
            }
        }

        string finalXml = _lastCadResult!.SvgXml;
        bound = false;
        bindFallbackNote = string.Empty;
        if (SelectedCadAutoBind.Mode is DynamicBindMode mode)
        {
            bool targetSilhouetteOnly =
                finalXml.Contains("id=\"layer-body-silhouette\"", StringComparison.Ordinal) &&
                mode is DynamicBindMode.DirectBodyColor or DynamicBindMode.StateColorFill;

            DynamicBindResult bindRes = SvgDynamicBinder.ApplyBinding(finalXml, new DynamicBindOptions
            {
                Mode = mode,
                TargetKind = targetSilhouetteOnly ? BindTargetKind.LayerOrGroup : BindTargetKind.AllShapes,
                TargetSelector = targetSilhouetteOnly ? "layer-body-silhouette" : null,
                AddIsaStatusBadges = SelectedCadAutoBind.AddBadges,
                Theme = SelectedTheme,
                CustomStateMap = SelectedStateMap.IsStandardSequential ? null : SelectedStateMap,
                WidgetName = baseName,
                DtdVersion = SelectedDtdVersion
            });

            // Pure open wireframe CAD drawings have no closed fill area: automatically fall back to Stroke mode
            if (bindRes.BoundElementCount == 0 &&
                mode is DynamicBindMode.DirectBodyColor or DynamicBindMode.StateColorFill)
            {
                DynamicBindMode strokeMode = mode == DynamicBindMode.DirectBodyColor
                    ? DynamicBindMode.DirectStrokeColor
                    : DynamicBindMode.StateColorStroke;
                bindRes = SvgDynamicBinder.ApplyBinding(finalXml, new DynamicBindOptions
                {
                    Mode = strokeMode,
                    TargetKind = BindTargetKind.AllShapes,
                    AddIsaStatusBadges = SelectedCadAutoBind.AddBadges,
                    Theme = SelectedTheme,
                    CustomStateMap = SelectedStateMap.IsStandardSequential ? null : SelectedStateMap,
                    WidgetName = baseName,
                    DtdVersion = SelectedDtdVersion
                });
                if (bindRes.BoundElementCount > 0)
                    bindFallbackNote = $" (wireframe fallback: {strokeMode})";
            }

            if (bindRes.BoundElementCount > 0)
            {
                finalXml = bindRes.BoundXml;
                bound = true;
            }
        }

        return finalXml;
    }

    private CadImportOptions BuildCadImportOptions(bool includeCrop)
    {
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CadLayerToggleItem l in _allCadLayers)
        {
            if (l.IsIncluded)
                included.Add(l.Name);
        }

        return new CadImportOptions
        {
            BlockName = SelectedCadBlock?.Name,
            IncludedLayers = _allCadLayers.Count > 0 ? included : null,
            FilterNoisyLayers = CadFilterNoisyLayers,
            SkipHiddenLayers = false,
            SimplifyTolerance = CadSimplifyTolerance,
            MinFeatureSize = CadMinFeatureSize,
            DecimalPlaces = CadDecimalPlaces,
            MergePathsByStyle = CadMergePaths,
            AutoRemapAciWhite = CadRemapWhiteLines,
            GenerateSolidBodySilhouette = CadSolidBodySilhouette,
            HighContrastLinesOnSolidBody = CadSolidBodySilhouette,
            IncludeText = CadIncludeText,
            IncludeHatches = CadIncludeHatches,
            CropBounds = includeCrop ? ActiveCadCropBounds : null,
            CropMode = ActiveCadCropMode
        };
    }

    private void RefreshCadAll()
    {
        if (_suppressCadRefresh || _loadedCad is null)
            return;

        try
        {
            CadImportOptions sceneOpts = BuildCadImportOptions(includeCrop: false);
            CadViewportScene = CadImporter.BuildViewportScene(_loadedCad, sceneOpts);
            RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
        }
        catch (Exception ex)
        {
            CadStatsHeadline = $"CAD viewport error: {ex.Message}";
        }
    }

    private void RefreshCadOptimization(bool renderBitmapIfIsolated)
    {
        if (_suppressCadRefresh || _loadedCad is null)
            return;

        try
        {
            UpdateCadSelectionBadge();
            CadImportOptions opts = BuildCadImportOptions(includeCrop: true);
            _lastCadResult = CadImporter.Import(_loadedCad, opts);
            CadImportStats s = _lastCadResult.Stats;

            if (s.OutputElementCount == 0 && ActiveCadCropBounds.HasValue)
            {
                CadStatsHeadline = "0 elements captured in current crop box";
                CadStatsDetail = "Tip: Drag Right→Left (green Crossing box) to include lines touching the border, or widen your selection.";
            }
            else
            {
                CadStatsHeadline = $"{s.OutputBytes / 1024.0:0.1} KB  ({FormatDeltaPercent(s.SizeReductionPercent)} vs ~{s.RawEstimatedSvgBytes / 1024.0:0.1} KB raw)  ·  {s.OptimizedVertexCount:N0} verts ({FormatDeltaPercent(s.VertexReductionPercent)})";
                CadStatsDetail = $"Selection: {s.RawEntityCount:N0} entities ({s.RawVertexCount:N0} verts)  →  Output: {s.OutputElementCount:N0} SVG elements across {s.IncludedLayers.Count} layer(s)  ·  ViewBox: {s.ViewBoxWidth:0.#}×{s.ViewBoxHeight:0.#}";
            }

            if (renderBitmapIfIsolated)
            {
                HmiColor bg = HmiColor.TryParse(CanvasBgHex, out HmiColor c) ? c : HmiColor.FromRgb(214, 220, 226);
                var (bgra, w, h) = _renderer.RenderBgra(_lastCadResult.SvgXml, 768, 768, bg);
                CadPreviewBitmap = BitmapHelper.FromBgra8888(bgra, w, h);
            }
        }
        catch (Exception ex)
        {
            CadStatsHeadline = $"CAD optimization error: {ex.Message}";
        }
    }

    private void UpdateCadSelectionBadge()
    {
        if (_loadedCad is null)
        {
            CadSelectionBadge = "No CAD Loaded";
            return;
        }

        if (ActiveCadCropBounds.HasValue)
        {
            CadWorldBounds b = ActiveCadCropBounds.Value.Normalized();
            string m = ActiveCadCropMode == CadCropMode.WindowInside ? "Window (Inside)" : "Crossing";
            CadSelectionBadge = $"Crop: {m}  ·  {b.Width:0.#}×{b.Height:0.#}";
        }
        else if (SelectedCadBlock is not null &&
                 !SelectedCadBlock.Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase))
        {
            CadSelectionBadge = $"Block: {SelectedCadBlock.Name} ({SelectedCadBlock.EntityCount:N0})";
        }
        else
        {
            CadSelectionBadge = $"Full Drawing ({_loadedCad.Summary.TotalModelSpaceEntities:N0})";
        }
    }

    private static string SanitizeCadSymbolName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(raw.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return cleaned.Trim('_', '.', ' ');
    }

    [RelayCommand]
    private void ApplyQuickBodyColor(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        QuickBodyColorHex = hex;

        EditableParamItem? target = Parameters.FirstOrDefault(p =>
            p.Name.Equals("BodyColor", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Equals("StrokeColor", StringComparison.OrdinalIgnoreCase));

        if (target is null && SvgHmiXml.Contains("ParamProps.BasicColor", StringComparison.Ordinal))
        {
            target = Parameters.FirstOrDefault(p =>
                p.Name.Equals("BasicColor", StringComparison.OrdinalIgnoreCase));
        }

        if (target is not null && HmiColor.TryParse(hex, out HmiColor c))
        {
            target.OverrideValue = c.ToHmiHex();
            StatusMessage = $"Live preview override: {target.Name} = {c.ToHexRgb()} ({c.ToHmiHex()}).";
        }
        else
        {
            StatusMessage = "No bound BodyColor/StrokeColor parameter yet — click 'Bind BodyColor' or 'Bind StrokeColor' in the Binder tab first.";
        }
    }

    [RelayCommand]
    private void ApplyDirectBodyColor() => ExecuteDynamicBind(DynamicBindMode.DirectBodyColor);

    [RelayCommand]
    private void ApplyDirectStrokeColor() => ExecuteDynamicBind(DynamicBindMode.DirectStrokeColor);

    [RelayCommand]
    private void ApplyStateFill() => ExecuteDynamicBind(DynamicBindMode.StateColorFill);

    [RelayCommand]
    private void ApplyStateStroke() => ExecuteDynamicBind(DynamicBindMode.StateColorStroke);

    [RelayCommand]
    private void ApplyFillLevelClip() => ExecuteDynamicBind(DynamicBindMode.FillLevelClip);

    private void ExecuteDynamicBind(DynamicBindMode mode)
    {
        if (SelectedSymbol is null || string.IsNullOrWhiteSpace(SvgHmiXml))
        {
            BinderStatusText = "Select a symbol first.";
            return;
        }

        try
        {
            BindTargetKind kind = SelectedBindTarget?.Info.Kind ?? BindTargetKind.AllShapes;
            string? selector = SelectedBindTarget?.Info.Selector;

            DynamicBindResult res = SvgDynamicBinder.ApplyBinding(SvgHmiXml, new DynamicBindOptions
            {
                Mode = mode,
                TargetKind = kind,
                TargetSelector = selector,
                Theme = SelectedTheme,
                CustomStateMap = SelectedStateMap.IsStandardSequential ? null : SelectedStateMap,
                AddIsaStatusBadges = BinderAddIsaBadges,
                WidgetName = SelectedSymbol.DisplayName,
                DtdVersion = SelectedDtdVersion
            });

            string noteSummary = res.Notes.LastOrDefault() ?? $"{res.BoundElementCount} element(s) bound.";
            if (res.BoundElementCount == 0)
            {
                BinderStatusText = noteSummary;
                StatusMessage = $"Dynamic Binder [{mode}]: {noteSummary}";
                return;
            }

            SvgHmiXml = res.BoundXml;
            SymbolVaultService.UpdateSymbolSourceXml(_vault, SelectedSymbol.Id, res.BoundXml);
            RefreshFromCurrentXml();

            BinderStatusText = $"{noteSummary} (XSD errors: {res.LintReport.ErrorCount})";
            StatusMessage = $"Dynamic Binder [{mode}]: {noteSummary}";
        }
        catch (Exception ex)
        {
            BinderStatusText = $"Bind error: {ex.Message}";
            StatusMessage = $"Dynamic binding failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SendNativeVectorsToTiaAsync()
    {
        if (!TryResolveActiveVectorSource(out string sourceXml, out string symbolName))
        {
            StatusMessage = "Select a symbol or load/crop a CAD drawing before sending native vectors to TIA Portal.";
            return;
        }

        StatusMessage = $"Importing native WinCC vector screen '{symbolName}' into running TIA Portal via Openness (approve TIA Openness popup if shown)...";
        try
        {
            StateColorMap map = SelectedStateMap ?? StateColorMapRegistry.PlcBitmaskStatusWord;
            TiaOpennessBridgeResult res = await TiaOpennessVectorBridge.SendLiveToRunningTiaAsync(
                sourceXml,
                symbolName,
                map,
                OpennessAppearanceTagName,
                OpennessGroupShapes);
            StatusMessage = res.Summary;
        }
        catch (Exception ex)
        {
            StatusMessage = $"TIA Openness vector import error: {ex.Message}";
        }
    }

    public async Task ExportNativeVectorsToFolderAsync(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return;

        if (!TryResolveActiveVectorSource(out string sourceXml, out string symbolName))
        {
            StatusMessage = "Select a symbol or load/crop a CAD drawing before exporting Openness vectors.";
            return;
        }

        try
        {
            StateColorMap map = SelectedStateMap ?? StateColorMapRegistry.PlcBitmaskStatusWord;
            string tag = OpennessAppearanceTagName;
            bool group = OpennessGroupShapes;
            TiaOpennessScreenResult res = await Task.Run(() =>
                TiaOpennessVectorBridge.ExportToFolder(sourceXml, symbolName, map, tag, group, outputDirectory));
            StatusMessage = $"Exported '{res.ScreenName}_screen.xml' ({res.TotalShapeCount} native WinCC shapes, {res.AnimatedBodyShapeCount} with Appearance + Flashing) + import helper -> {outputDirectory}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Openness vector export failed: {ex.Message}";
        }
    }

    private bool TryResolveActiveVectorSource(out string sourceXml, out string symbolName)
    {
        if (SelectedCenterTabIndex == 2 && _loadedCad is not null && _lastCadResult is not null && _lastCadResult.Stats.OutputElementCount > 0)
        {
            if (CadSolidBodySilhouette)
            {
                sourceXml = _lastCadResult.SvgXml;
            }
            else
            {
                CadImportOptions opts = BuildCadImportOptions(includeCrop: true);
                opts.GenerateSolidBodySilhouette = true;
                opts.HighContrastLinesOnSolidBody = true;
                sourceXml = CadImporter.Import(_loadedCad, opts).SvgXml;
            }

            string baseName = SanitizeCadSymbolName(CadImportSymbolName);
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = Path.GetFileNameWithoutExtension(_loadedCad.Summary.FileName);
                if (!string.IsNullOrWhiteSpace(SelectedCadBlock?.Name) &&
                    !SelectedCadBlock.Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase))
                {
                    baseName = $"{baseName}_{SelectedCadBlock.Name}";
                }
                else if (ActiveCadCropBounds.HasValue)
                {
                    baseName = $"{baseName}_Crop";
                }
            }
            symbolName = TiaOpennessScreenExporter.SanitizeScreenName(baseName);
            return true;
        }

        if (SelectedSymbol is not null && !string.IsNullOrWhiteSpace(SvgHmiXml))
        {
            sourceXml = SvgHmiXml;
            symbolName = TiaOpennessScreenExporter.SanitizeScreenName(SelectedSymbol.Id);
            return true;
        }

        sourceXml = string.Empty;
        symbolName = string.Empty;
        return false;
    }

    [RelayCommand]
    private async Task SendSelectedToTiaPortalAsync()
    {
        if (SelectedCenterTabIndex == 2 && _loadedCad is not null && _lastCadResult is not null && _lastCadResult.Stats.OutputElementCount > 0)
        {
            await SendCadSelectionToTiaPortalAsync();
            return;
        }

        if (SelectedSymbol is null || string.IsNullOrWhiteSpace(SvgHmiXml))
        {
            StatusMessage = "Select a symbol or load/crop a CAD drawing before sending to TIA Portal.";
            return;
        }

        await ExecuteSendToTiaPortalAsync(SvgHmiXml, SelectedSymbol.Id, SelectedSymbol.Category);
    }

    [RelayCommand]
    private async Task SendCadSelectionToTiaPortalAsync()
    {
        if (_loadedCad is null || _lastCadResult is null || _lastCadResult.Stats.OutputElementCount == 0)
        {
            StatusMessage = "Load a CAD file and select a block or box crop with geometry first.";
            return;
        }

        try
        {
            string finalXml = BuildBoundCadSvgHmi(out string baseName, out _, out _);
            await ExecuteSendToTiaPortalAsync(finalXml, baseName, "CAD");
        }
        catch (Exception ex)
        {
            StatusMessage = $"TIA Portal CAD deploy error: {ex.Message}";
        }
    }

    private async Task ExecuteSendToTiaPortalAsync(string svgHmiXml, string symbolId, string? category)
    {
        ScadaTarget target = SelectedTarget.Target;
        StatusMessage = $"Sending '{symbolId}.svghmi' to TIA Portal ({target}) — approve UAC if prompted...";

        try
        {
            TiaPortalDeployOutcome outcome = await Task.Run(() =>
                TiaPortalBridgeService.DeployWidget(svgHmiXml, target, symbolId, category));

            StatusMessage = outcome.Message;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Send to TIA Portal failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DrawSelectedInCitectAsync()
    {
        if (SelectedCenterTabIndex == 2 && _lastCadResult is not null && _lastCadResult.Stats.OutputElementCount > 0)
        {
            string name = SanitizeCadSymbolName(CadImportSymbolName);
            if (string.IsNullOrWhiteSpace(name))
                name = _loadedCad is not null ? Path.GetFileNameWithoutExtension(_loadedCad.Summary.FileName) : "cad_equipment";
            await ExecuteCitectNativeDrawAsync(_lastCadResult.SvgXml, name);
            return;
        }

        if (SelectedSymbol is null || string.IsNullOrWhiteSpace(SvgHmiXml))
        {
            StatusMessage = "Select a symbol or crop a CAD drawing first.";
            return;
        }

        await ExecuteCitectNativeDrawAsync(SvgHmiXml, SelectedSymbol.Id);
    }

    [RelayCommand]
    private async Task DrawCadSelectionInCitectAsync()
    {
        if (_loadedCad is null || _lastCadResult is null || _lastCadResult.Stats.OutputElementCount == 0)
        {
            StatusMessage = "Load a CAD file and select a block or box crop with geometry first.";
            return;
        }

        string name = SanitizeCadSymbolName(CadImportSymbolName);
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileNameWithoutExtension(_loadedCad.Summary.FileName);

        await ExecuteCitectNativeDrawAsync(_lastCadResult.SvgXml, name);
    }

    private async Task ExecuteCitectNativeDrawAsync(string svgOrSvgHmiXml, string symbolName)
    {
        try
        {
            string safeName = SanitizeCadSymbolName(symbolName);
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "scada_symbol";

            CitectNativeVectorResult vec = CitectNativeVectorExporter.Export(
                svgOrSvgHmiXml,
                safeName,
                new CitectNativeVectorOptions
                {
                    TargetSizePx = 260,
                    OriginX = 120,
                    OriginY = 120,
                    GroupShapes = true,
                    AutoFillClosedWireframes = true
                });

            if (vec.Shapes.Count == 0)
            {
                StatusMessage = "Citect Native Vector: 0 drawable vector shapes found in selection.";
                return;
            }

            string bridgeDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScadaGraphics.Studio",
                "CitectBridge");
            Directory.CreateDirectory(bridgeDir);

            string vbsPath = Path.Combine(bridgeDir, $"{safeName}_draw_citect.vbs");
            string cmdPath = Path.Combine(bridgeDir, $"{safeName}_draw_citect.cmd");
            string logPath = Path.Combine(bridgeDir, $"{safeName}_draw_citect.log");
            await File.WriteAllTextAsync(vbsPath, vec.VbScript);
            await File.WriteAllTextAsync(cmdPath, vec.LauncherCmd);

            if (!OperatingSystem.IsWindows())
            {
                StatusMessage = $"Generated Citect native vector script ({vec.Shapes.Count} shapes, {vec.FilledShapeCount} filled) -> {vbsPath}";
                return;
            }

            string sysRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string cscript32 = Path.Combine(sysRoot, "SysWOW64", "cscript.exe");
            if (!File.Exists(cscript32))
                cscript32 = "cscript.exe";

            // Detect whether Citect Graphics Builder is running elevated (typical for Citect 7.10 on Windows 10/11)
            bool citectNeedsElevation = DetectElevatedCitectProcess();

            StatusMessage = citectNeedsElevation
                ? $"Drawing {vec.Shapes.Count} native Citect vector shapes ({vec.FilledShapeCount} filled) — approve UAC to connect to elevated Citect..."
                : $"Drawing {vec.Shapes.Count} native Citect vector shapes ({vec.FilledShapeCount} filled) into active Citect page...";

            var (exitCode, output) = await Task.Run(() => RunCitectBridgeScript(cscript32, vbsPath, logPath, elevateImmediately: citectNeedsElevation));

            if (exitCode == 0)
            {
                string line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                    ?? $"Drew {vec.Shapes.Count} native Citect vector shapes ({vec.FilledShapeCount} filled).";
                StatusMessage = $"{line} (Fill -> Color enabled!)";
            }
            else if (exitCode == 2)
            {
                StatusMessage = "Open a Page or Symbol (File -> New -> Symbol) in Citect Graphics Builder first, close any Properties dialog, then click 'Draw in Citect' again.";
            }
            else
            {
                string detail = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? $"exit {exitCode}";
                StatusMessage = $"Citect draw failed ({detail}). Script saved for manual Run-as-Admin: {cmdPath}";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Citect vector draw error: {ex.Message}";
        }
    }

    private static bool DetectElevatedCitectProcess()
    {
        try
        {
            Process[] procs = Process.GetProcessesByName("CtDraw32");
            if (procs.Length == 0)
                procs = Process.GetProcessesByName("CtExplor");
            if (procs.Length == 0)
                return false;

            foreach (Process p in procs)
            {
                try
                {
                    _ = p.Handle; // Throws Win32Exception (Access Denied) if Citect is elevated and Studio is standard user
                }
                catch
                {
                    return true;
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process inspection errors
        }
        return false;
    }

    private static (int ExitCode, string Output) RunCitectBridgeScript(string cscript32, string vbsPath, string logPath, bool elevateImmediately)
    {
        if (!elevateImmediately)
        {
            var psi = new ProcessStartInfo
            {
                FileName = cscript32,
                Arguments = $"//Nologo \"{vbsPath}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using Process? p = Process.Start(psi);
            if (p is not null)
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                if (p.HasExited && p.ExitCode != 1)
                    return (p.ExitCode, string.IsNullOrWhiteSpace(stdout) ? stderr : stdout);
            }
        }

        // Elevated fallback via 32-bit cscript wrapped in a UTF-8 helper .cmd so Turkish/Unicode paths & stdout capture work cleanly
        try
        {
            if (File.Exists(logPath)) File.Delete(logPath);
            string helperCmd = Path.Combine(Path.GetDirectoryName(vbsPath)!, "_citect_elevated_run.cmd");
            string vbsFile = Path.GetFileName(vbsPath);
            string logFile = Path.GetFileName(logPath);
            File.WriteAllText(helperCmd,
                $"@echo off\r\nchcp 65001 >nul\r\n\"{cscript32}\" //Nologo \"%~dp0{vbsFile}\" > \"%~dp0{logFile}\" 2>&1\r\nexit /b %ERRORLEVEL%\r\n",
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var elevPsi = new ProcessStartInfo
            {
                FileName = helperCmd,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using Process? ep = Process.Start(elevPsi);
            if (ep is null) return (1, "Could not start elevated bridge.");
            ep.WaitForExit(30000);
            string log = File.Exists(logPath) ? File.ReadAllText(logPath) : string.Empty;
            return (ep.HasExited ? ep.ExitCode : 1, log);
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }

    public async Task<ScadaExportReport> ExportCurrentSymbolAsync(string outputDirectory)
    {
        VaultSymbolEntry sym = SelectedSymbol ?? throw new InvalidOperationException("Select a symbol before exporting.");
        ScadaTarget target = SelectedTarget.Target;
        ScadaTheme theme = SelectedTheme;
        SvgHmiDtdVersion dtd = SelectedDtdVersion;
        SymbolVault vault = _vault;

        StateColorMap? customMap = SelectedStateMap is { IsStandardSequential: false } ? SelectedStateMap : null;

        var pack = new ProjectExportPack
        {
            PackId = sym.Id,
            Name = sym.DisplayName,
            Target = target,
            ThemeId = theme.Id,
            DtdVersion = dtd,
            CustomStateMap = customMap,
            SymbolIds = [sym.Id]
        };

        StatusMessage = $"Exporting '{sym.Id}' for {target}...";
        ScadaExportReport report = await Task.Run(() =>
            ScadaExportService.ExportSymbols(vault, [sym], pack, theme, outputDirectory, _renderer));
        string mapNote = customMap is not null
            ? $" [{customMap.Name}: {customMap.GetDistinctColorGroups().Count} unique colors / {customMap.Rules.Count} rules]"
            : string.Empty;
        StatusMessage = $"Exported '{sym.Id}' for {report.Target}{mapNote}: {report.FilesWritten.Count} file(s) -> {report.OutputDirectory}";
        return report;
    }

    public async Task<ScadaExportReport> ExportSelectedPackAsync(string outputDirectory)
    {
        ScadaTarget target = SelectedTarget.Target;
        ScadaTheme theme = SelectedTheme;
        SvgHmiDtdVersion dtd = SelectedDtdVersion;
        SymbolVault vault = _vault;
        StateColorMap? customMap = SelectedStateMap is { IsStandardSequential: false } ? SelectedStateMap : null;

        ProjectExportPack pack = SelectedPack is not null
            ? new ProjectExportPack
            {
                PackId = SelectedPack.PackId,
                Name = SelectedPack.Name,
                Description = SelectedPack.Description,
                Target = target,
                ThemeId = theme.Id,
                DtdVersion = dtd,
                States = [.. SelectedPack.States],
                Rotations = [.. SelectedPack.Rotations],
                RasterSize = SelectedPack.RasterSize,
                RasterScale = SelectedPack.RasterScale,
                CitectBmpMode = SelectedPack.CitectBmpMode,
                ChromaKeyHex = SelectedPack.ChromaKeyHex,
                MatteBackgroundHex = SelectedPack.MatteBackgroundHex,
                CustomStateMap = customMap ?? SelectedPack.CustomStateMap,
                SymbolIds = [.. SelectedPack.SymbolIds]
            }
            : new ProjectExportPack
            {
                PackId = "vault-all",
                Name = vault.Index.Name,
                Target = target,
                ThemeId = theme.Id,
                DtdVersion = dtd,
                CustomStateMap = customMap,
                SymbolIds = vault.Symbols.Select(s => s.Id).ToList()
            };

        StatusMessage = $"Deploying pack '{pack.PackId}' for {target}...";
        ScadaExportReport report = await Task.Run(() =>
            ScadaExportService.ExportPack(vault, pack, outputDirectory, _renderer, theme));
        StatusMessage = $"Deployed pack '{pack.PackId}' ({report.SymbolCount} symbols, {report.FilesWritten.Count} files) for {report.Target} -> {report.OutputDirectory}";
        return report;
    }

    [RelayCommand]
    private void SetState(string stateIndex)
    {
        if (int.TryParse(stateIndex, out int idx) && Enum.IsDefined(typeof(EquipmentState), idx))
        {
            SelectedStateValue = idx;
            SelectedState = (EquipmentState)idx;
            UpdateSelectedStateBadge();
        }
    }

    [RelayCommand]
    private void ApplyStateChip(StateChipItem? chip)
    {
        if (chip is null) return;

        _suppressRefresh = true;
        try
        {
            SelectedStateValue = chip.Value;
            SelectedStateBadgeText = $"{chip.Value} {chip.Rule.Name}";

            if (SelectedStateMap.IsStandardSequential && Enum.IsDefined(typeof(EquipmentState), chip.Value))
            {
                SelectedState = (EquipmentState)chip.Value;
            }

            string paramName = SelectedStateMap.ParameterName;
            EditableParamItem? mapParam = Parameters.FirstOrDefault(p =>
                p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
            if (mapParam is not null)
            {
                mapParam.OverrideValue = chip.Value.ToString();
            }
            else if (HmiColor.TryParse(chip.Rule.NormalizedFillHex, out HmiColor c))
            {
                // For BodyColor/StrokeColor-bound widgets (like CAD imports), also reflect the clicked state color directly
                EditableParamItem? directColorParam = Parameters.FirstOrDefault(p =>
                    p.Name.Equals("BodyColor", StringComparison.OrdinalIgnoreCase) ||
                    p.Name.Equals("StrokeColor", StringComparison.OrdinalIgnoreCase));
                if (directColorParam is not null)
                {
                    directColorParam.OverrideValue = c.ToHmiHex();
                    QuickBodyColorHex = c.ToHexRgb();
                }
            }
        }
        finally
        {
            _suppressRefresh = false;
        }

        RefreshSimulation(force: true);
        string flashInfo = chip.Rule.Flashes ? $", Flashes ↔ {chip.Rule.FlashAltColorHex}" : string.Empty;
        StatusMessage = $"Preview {SelectedStateMap.ParameterName} = {chip.Value} ({chip.Rule.Name}, {chip.Rule.NormalizedFillHex}, WinCC BGR {chip.Rule.WinCcColorRefBgr}{flashInfo}).";
    }

    [RelayCommand]
    private void SetRotation(string degrees)
    {
        if (int.TryParse(degrees, out int deg))
            SelectedRotation = ((deg % 360) + 360) % 360;
    }

    [RelayCommand]
    private void SetActivePath(string pathIndex)
    {
        if (int.TryParse(pathIndex, out int idx))
            ActivePath = Math.Clamp(idx, 0, 2);
    }

    [RelayCommand]
    private void SetCanvasBackground(string hex)
    {
        CanvasBgHex = hex;
        if (Color.TryParse(hex, out Color c))
            CanvasBackgroundBrush = new SolidColorBrush(c);
        RefreshSimulation();
    }

    [RelayCommand]
    private void SetZoom(string zoomStr)
    {
        if (int.TryParse(zoomStr, out int z))
            PreviewZoom = Math.Clamp(z, 1, 4);
    }

    [RelayCommand]
    private void CloneVariant()
    {
        if (SelectedSymbol is null) return;
        string baseId = $"{SelectedSymbol.Id}-v2";
        int idx = 2;
        while (_vault.Symbols.Any(s => s.Id.Equals(baseId, StringComparison.OrdinalIgnoreCase)))
            baseId = $"{SelectedSymbol.Id}-v{++idx}";

        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(EquipmentLabel))
            overrides["Label"] = EquipmentLabel;

        VaultSymbolEntry clone = SymbolVaultService.CloneVariant(
            _vault, SelectedSymbol.Id, baseId, $"{SelectedSymbol.DisplayName} (Variant)", overrides, ["variant"]);
        RefreshSymbolFilter();
        SelectedSymbol = clone;
        StatusMessage = $"Cloned variant '{clone.Id}' in vault.";
    }

    [RelayCommand]
    private void SanitizeAndFixXml()
    {
        if (SelectedSymbol is null || string.IsNullOrWhiteSpace(SvgHmiXml)) return;
        SanitizeResult res = SvgHmiSanitizer.Sanitize(SvgHmiXml, wrapAsWidget: true, widgetName: SelectedSymbol.Name, dtdVersion: SelectedDtdVersion);
        SvgHmiXml = res.SanitizedXml;
        SymbolVaultService.UpdateSymbolSourceXml(_vault, SelectedSymbol.Id, res.SanitizedXml);
        RefreshFromCurrentXml();
        StatusMessage = $"Auto-sanitized '{SelectedSymbol.Id}': {res.ChangesApplied.Count} fix(es) applied, {res.RemainingDiagnostics.ErrorCount} error(s) remaining.";
    }

    [RelayCommand]
    private void ApplyXmlEdit()
    {
        if (SelectedSymbol is null || string.IsNullOrWhiteSpace(SvgHmiXml)) return;
        SymbolVaultService.UpdateSymbolSourceXml(_vault, SelectedSymbol.Id, SvgHmiXml);
        RefreshFromCurrentXml();
        StatusMessage = $"Saved custom .svghmi XML changes for '{SelectedSymbol.Id}'.";
    }

    [RelayCommand]
    private void AddParameter()
    {
        if (SelectedSymbol is null || string.IsNullOrWhiteSpace(NewParamName))
            return;

        try
        {
            XDocument doc = RtpuSvgSimulator.ParseXmlSafely(SvgHmiXml);
            XElement? selfEl = doc.Root?.Element(SvgHmiNamespaces.Hmi + "self");
            if (selfEl is null)
            {
                StatusMessage = "Cannot add parameter: missing <hmi:self> header. Click 'Auto-Fix All' first.";
                return;
            }

            string cleanName = NewParamName.Trim();
            XElement? existing = selfEl.Elements(SvgHmiNamespaces.Hmi + "paramDef")
                .FirstOrDefault(p => string.Equals(p.Attribute("name")?.Value, cleanName, StringComparison.Ordinal));
            if (existing is not null)
            {
                existing.SetAttributeValue("type", NewParamType);
                existing.SetAttributeValue("default", NewParamDefault);
            }
            else
            {
                selfEl.Add(new XElement(SvgHmiNamespaces.Hmi + "paramDef",
                    new XAttribute("name", cleanName),
                    new XAttribute("type", NewParamType),
                    new XAttribute("default", NewParamDefault)));
            }

            SvgHmiXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + doc.ToString(SaveOptions.None);
            SymbolVaultService.UpdateSymbolSourceXml(_vault, SelectedSymbol.Id, SvgHmiXml);
            NewParamName = string.Empty;
            RefreshFromCurrentXml();
            StatusMessage = $"Added/updated <hmi:paramDef name=\"{cleanName}\">.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to add parameter: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RemoveParameter(EditableParamItem? item)
    {
        if (SelectedSymbol is null || item is null || string.IsNullOrWhiteSpace(SvgHmiXml))
            return;

        try
        {
            XDocument doc = RtpuSvgSimulator.ParseXmlSafely(SvgHmiXml);
            XElement? target = doc.Root?.Element(SvgHmiNamespaces.Hmi + "self")?
                .Elements(SvgHmiNamespaces.Hmi + "paramDef")
                .FirstOrDefault(p => string.Equals(p.Attribute("name")?.Value, item.Name, StringComparison.Ordinal));
            if (target is null) return;

            target.Remove();
            SvgHmiXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + doc.ToString(SaveOptions.None);
            SymbolVaultService.UpdateSymbolSourceXml(_vault, SelectedSymbol.Id, SvgHmiXml);
            RefreshFromCurrentXml();
            StatusMessage = $"Removed <hmi:paramDef name=\"{item.Name}\">.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to remove parameter: {ex.Message}";
        }
    }

    private void OnParameterOverrideChanged(EditableParamItem item)
    {
        if (_suppressRefresh) return;

        // Keep dedicated simulation controls synced if the user edits one of the standard parameters in the list
        switch (item.Name)
        {
            case "State":
                if (int.TryParse(item.OverrideValue, out int st) && Enum.IsDefined(typeof(EquipmentState), st))
                {
                    SelectedState = (EquipmentState)st;
                    return;
                }
                break;
            case "Rotation":
                if (int.TryParse(item.OverrideValue, out int rot))
                {
                    SelectedRotation = ((rot % 360) + 360) % 360;
                    return;
                }
                break;
            case "FillLevel":
                if (double.TryParse(item.OverrideValue, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double fl))
                {
                    FillLevel = Math.Clamp(fl, 0, 100);
                    return;
                }
                break;
            case "Position":
                if (double.TryParse(item.OverrideValue, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double pos))
                {
                    Position = Math.Clamp(pos, 0, 100);
                    return;
                }
                break;
            case "ActivePath":
                if (int.TryParse(item.OverrideValue, out int ap))
                {
                    ActivePath = Math.Clamp(ap, 0, 2);
                    return;
                }
                break;
            case "Label":
                EquipmentLabel = item.OverrideValue;
                return;
            case "ProcessValue":
                ProcessValue = item.OverrideValue;
                return;
        }

        if (SelectedStateMap is not null &&
            item.Name.Equals(SelectedStateMap.ParameterName, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(item.OverrideValue, out int customVal))
        {
            SelectedStateValue = customVal;
            UpdateSelectedStateBadge();
        }

        RefreshSimulation();
    }

    [RelayCommand]
    private void EvaluateRtpuTest()
    {
        if (string.IsNullOrWhiteSpace(RtpuTestExpression))
        {
            RtpuTestResult = string.Empty;
            return;
        }
        try
        {
            RtpuValue val = RtpuExpressionEngine.Evaluate(RtpuTestExpression, _lastEvalScope);
            RtpuTestResult = $"{val.AsString()} ({val.Kind})";
        }
        catch (Exception ex)
        {
            RtpuTestResult = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private void RefreshMatrix()
    {
        MatrixTiles.Clear();
        if (string.IsNullOrWhiteSpace(SvgHmiXml)) return;

        HmiColor bg = HmiColor.TryParse(CanvasBgHex, out HmiColor c) ? c : HmiColor.FromRgb(214, 220, 226);
        bool supportsRotation = SvgHmiXml.Contains("ParamProps.Rotation", StringComparison.Ordinal);
        IReadOnlyList<int> rotations = supportsRotation ? EquipmentStateInfo.StandardRotations : [0];

        if (SelectedStateMap is { IsStandardSequential: false, Rules.Count: > 0 } customMap)
        {
            string stateParamName = customMap.ParameterName;
            bool bindsCustomParam = SvgHmiXml.Contains($"ParamProps.{stateParamName}", StringComparison.Ordinal);

            foreach (StateColorRule rule in customMap.Rules)
            {
                foreach (int rot in rotations)
                {
                    var overrides = BuildCurrentOverrides();
                    overrides[stateParamName] = RtpuValue.FromNumber(rule.Value);
                    overrides["Rotation"] = RtpuValue.FromNumber(rot);

                    if (!bindsCustomParam && HmiColor.TryParse(rule.NormalizedFillHex, out HmiColor rc))
                    {
                        RtpuValue colorVal = RtpuValue.FromColor(rc);
                        overrides["BodyColor"] = colorVal;
                        overrides["StrokeColor"] = colorVal;
                        overrides["BasicColor"] = colorVal;
                        overrides["State"] = RtpuValue.FromNumber(0);
                        overrides["StoppedColor"] = colorVal;
                        overrides["RunningColor"] = colorVal;
                        overrides["FaultColor"] = colorVal;
                        overrides["WarningColor"] = colorVal;
                        overrides["ManualColor"] = colorVal;
                        overrides["BypassColor"] = colorVal;
                    }

                    string evalSvg = RtpuSvgSimulator.EvaluateToStandardSvg(SvgHmiXml, overrides);
                    var (bgra, w, h) = PreviewCitectNonAaBmp
                        ? _renderer.RenderCitectPreviewBgra(evalSvg, 92, 92, CitectBmpMode.ChromaKeyNonAa, HmiColor.FromRgb(255, 0, 255))
                        : _renderer.RenderBgra(evalSvg, 92, 92, bg);

                    string flashSuffix = rule.Flashes ? " *" : string.Empty;
                    string caption = supportsRotation
                        ? $"{rule.Value} {rule.ShortCode}{flashSuffix} · {rot}°"
                        : $"{rule.Value} {rule.Name}{flashSuffix}";

                    MatrixTiles.Add(new MatrixTileItem(
                        caption,
                        BitmapHelper.FromBgra8888(bgra, w, h)));
                }
            }
            return;
        }

        bool bindsStandardState = SvgHmiXml.Contains("ParamProps.State", StringComparison.Ordinal);

        foreach (EquipmentState st in EquipmentStateInfo.AllStates)
        {
            string stHex = st switch
            {
                EquipmentState.Running => SelectedTheme.RunningFill,
                EquipmentState.Fault => SelectedTheme.FaultFill,
                EquipmentState.Warning => SelectedTheme.WarningFill,
                EquipmentState.Manual => SelectedTheme.ManualFill,
                EquipmentState.Bypass => SelectedTheme.BypassFill,
                _ => SelectedTheme.StoppedFill
            };

            foreach (int rot in rotations)
            {
                var overrides = BuildCurrentOverrides();
                overrides["State"] = RtpuValue.FromNumber((int)st);
                overrides["Rotation"] = RtpuValue.FromNumber(rot);
                if (!bindsStandardState && HmiColor.TryParse(stHex, out HmiColor sc))
                {
                    RtpuValue cv = RtpuValue.FromColor(sc);
                    overrides["BodyColor"] = cv;
                    overrides["StrokeColor"] = cv;
                    overrides["BasicColor"] = cv;
                }

                string evalSvg = RtpuSvgSimulator.EvaluateToStandardSvg(SvgHmiXml, overrides);
                var (bgra, w, h) = PreviewCitectNonAaBmp
                    ? _renderer.RenderCitectPreviewBgra(evalSvg, 92, 92, CitectBmpMode.ChromaKeyNonAa, HmiColor.FromRgb(255, 0, 255))
                    : _renderer.RenderBgra(evalSvg, 92, 92, bg);

                MatrixTiles.Add(new MatrixTileItem(
                    $"{EquipmentStateInfo.GetShortCode(st)} · {rot}°",
                    BitmapHelper.FromBgra8888(bgra, w, h)));
            }
        }
    }

    partial void OnSearchQueryChanged(string value) => RefreshSymbolFilter();
    partial void OnSelectedCategoryChanged(string value) => RefreshSymbolFilter();

    partial void OnSelectedSymbolChanged(VaultSymbolEntry? value)
    {
        if (value is null) return;
        ReloadSelectedSymbol();
    }

    partial void OnSelectedThemeChanged(ScadaTheme value)
    {
        if (value is null) return;
        CanvasBgHex = value.CanvasBackground;
        if (Color.TryParse(value.CanvasBackground, out Color c))
            CanvasBackgroundBrush = new SolidColorBrush(c);

        // Refresh Standard Sequential (0..5) swatch colors to follow the active theme
        int seqIdx = -1;
        for (int i = 0; i < AvailableStateMaps.Count; i++)
        {
            if (AvailableStateMaps[i].IsStandardSequential)
            {
                seqIdx = i;
                break;
            }
        }
        if (seqIdx >= 0)
        {
            bool wasSequentialSelected = SelectedStateMap?.IsStandardSequential == true;
            StateColorMap refreshedSeq = StateColorMapRegistry.CreateSequential0To5(value);
            AvailableStateMaps[seqIdx] = refreshedSeq;
            if (wasSequentialSelected)
                SelectedStateMap = refreshedSeq;
        }

        ReloadSelectedSymbol();
        if (_loadedCad is not null && CadPreviewIsolatedOutput)
            RefreshCadOptimization(renderBitmapIfIsolated: true);
    }

    partial void OnSelectedStateMapChanged(StateColorMap value)
    {
        if (value is null) return;
        RebuildQuickStateChips();
        if (value.FindRule(SelectedStateValue) is null)
            SelectedStateValue = value.FindRule(1) is not null ? 1 : value.DefaultValue;
        UpdateSelectedStateBadge();
        RefreshSimulation();
    }

    private void RebuildQuickStateChips()
    {
        if (SelectedStateMap is null) return;
        QuickStateChips.Clear();
        foreach (StateColorRule rule in SelectedStateMap.Rules)
            QuickStateChips.Add(new StateChipItem(rule));

        int uniqueColors = SelectedStateMap.GetDistinctColorGroups().Count;
        StateMapSummaryText = $"{SelectedStateMap.Rules.Count} states · {uniqueColors} unique colors · ParamProps.{SelectedStateMap.ParameterName}";
        BinderStateFillLabel = SelectedStateMap.IsStandardSequential
            ? "State 0..5 Fill"
            : $"{SelectedStateMap.ParameterName} Map Fill";
        BinderStateStrokeLabel = SelectedStateMap.IsStandardSequential
            ? "State 0..5 Stroke"
            : $"{SelectedStateMap.ParameterName} Map Stroke";
    }

    private void UpdateSelectedStateBadge()
    {
        if (SelectedStateMap is null) return;
        StateColorRule rule = SelectedStateMap.FindRule(SelectedStateValue) ?? SelectedStateMap.GetDefaultRule();
        SelectedStateBadgeText = $"{rule.Value} {rule.Name}";
    }

    partial void OnSelectedDtdVersionChanged(SvgHmiDtdVersion value) => ReloadSelectedSymbol();
    partial void OnSelectedStateChanged(EquipmentState value) => RefreshSimulation();
    partial void OnFillLevelChanged(double value) => RefreshSimulation();
    partial void OnPositionChanged(double value) => RefreshSimulation();
    partial void OnActivePathChanged(int value) => RefreshSimulation();
    partial void OnSelectedRotationChanged(int value) => RefreshSimulation();
    partial void OnEquipmentLabelChanged(string value) => RefreshSimulation();
    partial void OnProcessValueChanged(string value) => RefreshSimulation();
    partial void OnPreviewZoomChanged(int value) => RefreshSimulation();
    partial void OnPreviewCitectNonAaBmpChanged(bool value) => RefreshSimulation();

    partial void OnSelectedCadBlockChanged(CadBlockInfo? value)
    {
        if (_suppressCadRefresh || _loadedCad is null)
            return;
        _suppressCadRefresh = true;
        ActiveCadCropBounds = null;
        PopulateCadLayersForCurrentBlock();
        if (value is not null && !value.Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase))
            CadImportSymbolName = SanitizeCadSymbolName(value.Name);
        else
            CadImportSymbolName = Path.GetFileNameWithoutExtension(_loadedCad.Summary.FileName);
        _suppressCadRefresh = false;
        RefreshCadAll();
    }
    partial void OnCadHideEmptyLayersChanged(bool value) => RebuildVisibleCadLayers();
    partial void OnCadPreviewIsolatedOutputChanged(bool value)
    {
        if (value && _loadedCad is not null)
            RefreshCadOptimization(renderBitmapIfIsolated: true);
    }
    partial void OnCadFilterNoisyLayersChanged(bool value)
    {
        if (!_suppressCadRefresh && _allCadLayers.Count > 0)
        {
            _suppressCadRefresh = true;
            foreach (CadLayerToggleItem l in _allCadLayers)
            {
                if (l.Info.IsNoisyByDefault)
                    l.IsIncluded = !value;
            }
            _suppressCadRefresh = false;
        }
        RefreshCadAll();
    }
    partial void OnCadSimplifyToleranceChanged(double value) => RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
    partial void OnCadMinFeatureSizeChanged(double value) => RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
    partial void OnCadDecimalPlacesChanged(int value) => RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
    partial void OnCadMergePathsChanged(bool value) => RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
    partial void OnCadSolidBodySilhouetteChanged(bool value) => RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
    partial void OnCadRemapWhiteLinesChanged(bool value) => RefreshCadOptimization(renderBitmapIfIsolated: CadPreviewIsolatedOutput);
    partial void OnCadIncludeTextChanged(bool value) => RefreshCadAll();
    partial void OnCadIncludeHatchesChanged(bool value) => RefreshCadAll();

    partial void OnSelectedCenterTabIndexChanged(int value)
    {
        if (value == 1)
            RefreshMatrix();
    }

    private void SyncVaultCollections()
    {
        foreach (ScadaTheme ct in _vault.CustomThemes)
        {
            if (!AvailableThemes.Any(t => t.Id.Equals(ct.Id, StringComparison.OrdinalIgnoreCase)))
                AvailableThemes.Add(ct);
        }

        VaultPacks.Clear();
        foreach (ProjectExportPack p in _vault.Packs)
            VaultPacks.Add(p);
        SelectedPack = VaultPacks.FirstOrDefault();

        RefreshSymbolFilter();
        SelectedSymbol = FilteredSymbols.FirstOrDefault();
    }

    private void RefreshSymbolFilter()
    {
        if (_vault is null) return;
        string? prevId = SelectedSymbol?.Id;
        FilteredSymbols.Clear();
        foreach (VaultSymbolEntry entry in SymbolVaultService.Search(_vault, SearchQuery, SelectedCategory))
            FilteredSymbols.Add(entry);

        if (prevId is not null)
            SelectedSymbol = FilteredSymbols.FirstOrDefault(s => s.Id == prevId) ?? FilteredSymbols.FirstOrDefault();
    }

    private void ReloadSelectedSymbol()
    {
        if (_vault is null || SelectedSymbol is null) return;
        _suppressRefresh = true;
        try
        {
            SvgHmiXml = SymbolVaultService.ResolveSymbolXml(_vault, SelectedSymbol, SelectedTheme, SelectedDtdVersion);
            RefreshFromCurrentXml();
        }
        finally
        {
            _suppressRefresh = false;
        }
    }

    private void RefreshFromCurrentXml()
    {
        // Populate Parameters panel with live override hooks
        Parameters.Clear();
        foreach (HmiParamDef p in SymbolVaultService.ExtractParametersFromXml(SvgHmiXml))
            Parameters.Add(new EditableParamItem(p.Name, p.Type, p.DefaultValue, p.DefaultValue, OnParameterOverrideChanged));

        // Populate 1-Click Dynamic Binder targets (layers, groups, colors, shapes)
        BindTargetKind? prevKind = SelectedBindTarget?.Info.Kind;
        string? prevSelector = SelectedBindTarget?.Info.Selector;
        BindableTargets.Clear();
        foreach (BindableTargetInfo t in SvgDynamicBinder.InspectTargets(SvgHmiXml))
            BindableTargets.Add(new BindableTargetItem(t));
        SelectedBindTarget = prevKind is not null && prevSelector is not null
            ? BindableTargets.FirstOrDefault(b => b.Info.Kind == prevKind && b.Info.Selector == prevSelector) ?? BindableTargets.FirstOrDefault()
            : BindableTargets.FirstOrDefault();

        // Run Siemens XSD Linter
        LintReport report = SvgHmiLinter.Lint(SvgHmiXml, requireWidgetHeader: true);
        LintDiagnostics.Clear();
        foreach (LintDiagnostic d in report.Diagnostics)
            LintDiagnostics.Add(d);

        if (report.ErrorCount > 0)
        {
            LintSummaryText = $"{report.ErrorCount} Error(s), {report.WarningCount} Warning(s)";
            LintBadgeBrush = new SolidColorBrush(Color.Parse("#DC2626"));
        }
        else if (report.WarningCount > 0)
        {
            LintSummaryText = $"XSD Valid · {report.WarningCount} Warning(s)";
            LintBadgeBrush = new SolidColorBrush(Color.Parse("#D97706"));
        }
        else
        {
            LintSummaryText = "XSD Clean (0 Errors)";
            LintBadgeBrush = new SolidColorBrush(Color.Parse("#16A34A"));
        }

        RefreshSimulation(force: true);
    }

    private void RefreshSimulation(bool force = false)
    {
        if ((_suppressRefresh && !force) || string.IsNullOrWhiteSpace(SvgHmiXml))
            return;

        var sw = Stopwatch.StartNew();
        try
        {
            var scope = new RtpuScope();
            Dictionary<string, RtpuValue> overrides = BuildCurrentOverrides();
            EvaluatedSvgXml = RtpuSvgSimulator.EvaluateToStandardSvg(SvgHmiXml, overrides, outScope: scope);
            _lastEvalScope = scope;

            int renderPx = 128 * Math.Clamp(PreviewZoom, 1, 4);
            var (bgra, w, h) = PreviewCitectNonAaBmp
                ? _renderer.RenderCitectPreviewBgra(EvaluatedSvgXml, renderPx, renderPx, CitectBmpMode.ChromaKeyNonAa, HmiColor.FromRgb(255, 0, 255))
                : _renderer.RenderBgra(EvaluatedSvgXml, renderPx, renderPx, background: null);

            PreviewBitmap = BitmapHelper.FromBgra8888(bgra, w, h);
            EvaluateRtpuTest();

            if (SelectedCenterTabIndex == 1)
                RefreshMatrix();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Simulation error: {ex.Message}";
        }
        finally
        {
            sw.Stop();
            RenderTimingText = $"{sw.ElapsedMilliseconds} ms";
        }
    }

    private Dictionary<string, RtpuValue> BuildCurrentOverrides()
    {
        var map = new Dictionary<string, RtpuValue>(StringComparer.Ordinal);

        // Apply custom parameter overrides from the Parameters panel first
        foreach (EditableParamItem p in Parameters)
        {
            if (p.HasCustomOverride)
                map[p.Name] = RtpuValue.ParseTyped(p.OverrideValue, p.Type);
        }

        // Apply dedicated simulator controls
        map["State"] = RtpuValue.FromNumber((int)SelectedState);
        if (SelectedStateMap is { IsStandardSequential: false } customMap)
        {
            string mapParamName = customMap.ParameterName;
            if (!map.ContainsKey(mapParamName))
                map[mapParamName] = RtpuValue.FromNumber(SelectedStateValue);

            // When previewing a standard 0..5 vault symbol under a custom bitmask map,
            // colorize it using the active map rule so the live preview matches Faceplate exports.
            bool bindsCustomParam = SvgHmiXml.Contains($"ParamProps.{mapParamName}", StringComparison.Ordinal);
            bool hasDirectColorOverride = map.ContainsKey("BodyColor") || map.ContainsKey("StrokeColor");
            if (!bindsCustomParam && !hasDirectColorOverride)
            {
                StateColorRule activeRule = customMap.FindRule(SelectedStateValue) ?? customMap.GetDefaultRule();
                if (HmiColor.TryParse(activeRule.NormalizedFillHex, out HmiColor rc))
                {
                    RtpuValue cv = RtpuValue.FromColor(rc);
                    map["BodyColor"] = cv;
                    map["StrokeColor"] = cv;
                    map["BasicColor"] = cv;
                    map["State"] = RtpuValue.FromNumber(0);
                    map["StoppedColor"] = cv;
                    map["RunningColor"] = cv;
                    map["FaultColor"] = cv;
                    map["WarningColor"] = cv;
                    map["ManualColor"] = cv;
                    map["BypassColor"] = cv;
                }
            }
        }
        map["Rotation"] = RtpuValue.FromNumber(SelectedRotation);
        map["FillLevel"] = RtpuValue.FromNumber(Math.Round(FillLevel));
        map["Position"] = RtpuValue.FromNumber(Math.Round(Position));
        map["ActivePath"] = RtpuValue.FromNumber(ActivePath);
        map["Label"] = RtpuValue.FromString(EquipmentLabel ?? string.Empty);
        map["ProcessValue"] = RtpuValue.FromString(ProcessValue ?? string.Empty);
        return map;
    }

    private static string FormatDeltaPercent(double reductionPercent) =>
        reductionPercent >= 0
            ? $"-{reductionPercent:0.0}%"
            : $"+{Math.Abs(reductionPercent):0.0}%";
}

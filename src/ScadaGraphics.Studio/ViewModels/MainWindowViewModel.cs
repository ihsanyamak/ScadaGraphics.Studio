using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Xml.Linq;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScadaGraphics.Cad;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;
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
    public ObservableCollection<EditableParamItem> Parameters { get; } = [];
    public ObservableCollection<LintDiagnostic> LintDiagnostics { get; } = [];
    public ObservableCollection<MatrixTileItem> MatrixTiles { get; } = [];
    public ObservableCollection<BindableTargetItem> BindableTargets { get; } = [];
    public ObservableCollection<CadBlockInfo> CadBlocks { get; } = [];
    public ObservableCollection<CadLayerToggleItem> CadLayers { get; } = [];

    public IReadOnlyList<string> Categories { get; } =
    [
        "All", "BulkProcess", "FluidMechanical", "ThermalProcess", "ElectricalPiping", "CAD", "Imported"
    ];

    public IReadOnlyList<ScadaTargetOption> ScadaTargets { get; } =
    [
        new(ScadaTarget.WinCcUnified, "WinCC Unified (TIA V16-V20+)", "UserFiles/SvgControls/<Category>/*.svghmi"),
        new(ScadaTarget.WinCcRtProfV20, "WinCC RT Prof V20 (Dynamic + Faceplates)", "DynamicWidgets/*.svghmi + Faceplate Graphic Lists"),
        new(ScadaTarget.WinCcRtProfLegacy, "WinCC RT Prof V15-18 / Comfort", "MyGraphics/* (.svg/.emf/.png + Graphic List CSV/JSON/MD)"),
        new(ScadaTarget.WinCcClassic, "WinCC Classic (V7.5 SP2 / V8.0)", "GraCS/SVGLibrary/*.svghmi + GraCS/Symbols/*.emf/.png"),
        new(ScadaTarget.WinCcOa, "WinCC OA (Native XML Panels + CTRL)", "panels/objects/*.xml + scripts/libs/*_dpConnect.ctl + pictures/svg/*.svg"),
        new(ScadaTarget.CitectClassic, "Classic Citect SCADA (7.10-2016)", "Non-AA Chroma-Key/Matte .bmp + Pure Vector .emf + VBS"),
        new(ScadaTarget.IgnitionWeb, "Ignition Perspective / Web SCADA", "Clean semantic-ID .svg")
    ];

    public IReadOnlyList<CadAutoBindOption> CadAutoBindOptions { get; } =
    [
        new("Static Optimized SVG/Widget", null, false),
        new("1-Click BodyColor (WinCC Square BackColor)", DynamicBindMode.DirectBodyColor, false),
        new("1-Click StrokeColor (CAD Wireframe Color)", DynamicBindMode.DirectStrokeColor, false),
        new("1-Click State (0..5) Fill + ISA-101 Badges", DynamicBindMode.StateColorFill, true),
        new("1-Click State (0..5) Stroke + ISA-101 Badges", DynamicBindMode.StateColorStroke, true)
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

    // AutoCAD .DWG / .DXF Importer & Size Optimizer state
    [ObservableProperty] private string _cadLoadedTitle = "No CAD file loaded — drop or open any .dwg / .dxf drawing.";
    [ObservableProperty] private bool _hasLoadedCad;
    [ObservableProperty] private CadBlockInfo? _selectedCadBlock;
    [ObservableProperty] private bool _cadFilterNoisyLayers = true;
    [ObservableProperty] private double _cadSimplifyTolerance = 0.5;
    [ObservableProperty] private double _cadMinFeatureSize = 0.35;
    [ObservableProperty] private int _cadDecimalPlaces = 1;
    [ObservableProperty] private bool _cadMergePaths = true;
    [ObservableProperty] private bool _cadRemapWhiteLines = true;
    [ObservableProperty] private bool _cadIncludeText = true;
    [ObservableProperty] private bool _cadIncludeHatches = true;
    [ObservableProperty] private CadAutoBindOption _selectedCadAutoBind;
    [ObservableProperty] private string _cadStatsHeadline = "Waiting for .dwg / .dxf input...";
    [ObservableProperty] private string _cadStatsDetail = string.Empty;
    [ObservableProperty] private WriteableBitmap? _cadPreviewBitmap;

    public MainWindowViewModel()
    {
        _selectedTarget = ScadaTargets[0];
        _selectedCadAutoBind = CadAutoBindOptions[1]; // Default: 1-Click BodyColor!
        foreach (ScadaTheme t in ScadaThemeRegistry.BuiltInThemes)
            AvailableThemes.Add(t);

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

            CadDrawingSummary sum = _loadedCad.Summary;
            CadLoadedTitle = $"{sum.FileName}  ·  {sum.Format} ({sum.CadVersion})  ·  {sum.TotalModelSpaceEntities} entities";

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

        RefreshCadPreview();
        StatusMessage = $"Loaded CAD drawing '{_loadedCad.Summary.FileName}' — tune RDP tolerance & layers, then click Import to Vault.";
    }

    private void PopulateCadLayersForCurrentBlock()
    {
        if (_loadedCad is null) return;
        IReadOnlyList<CadLayerInfo> layers = CadImporter.GetLayersForBlock(_loadedCad, SelectedCadBlock?.Name);
        CadLayers.Clear();
        foreach (CadLayerInfo l in layers)
        {
            bool include = (!CadFilterNoisyLayers || !l.IsNoisyByDefault) && l.IsOn && !l.IsFrozen;
            CadLayers.Add(new CadLayerToggleItem(l, include, RefreshCadPreview));
        }
    }

    [RelayCommand]
    private void SelectCleanCadLayers()
    {
        _suppressCadRefresh = true;
        foreach (CadLayerToggleItem item in CadLayers)
            item.IsIncluded = !item.Info.IsNoisyByDefault && item.Info.IsOn && !item.Info.IsFrozen;
        _suppressCadRefresh = false;
        RefreshCadPreview();
    }

    [RelayCommand]
    private void SelectAllCadLayers()
    {
        _suppressCadRefresh = true;
        foreach (CadLayerToggleItem item in CadLayers)
            item.IsIncluded = true;
        _suppressCadRefresh = false;
        RefreshCadPreview();
    }

    [RelayCommand]
    private void ImportOptimizedCadToVault()
    {
        if (_loadedCad is null || _lastCadResult is null)
        {
            StatusMessage = "Load a .dwg or .dxf file first.";
            return;
        }

        try
        {
            string baseName = Path.GetFileNameWithoutExtension(_loadedCad.Summary.FileName);
            if (!string.IsNullOrWhiteSpace(SelectedCadBlock?.Name) &&
                !SelectedCadBlock.Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase))
            {
                baseName = $"{baseName}-{SelectedCadBlock.Name}";
            }

            string finalXml = _lastCadResult.SvgXml;
            bool bound = false;
            string bindFallbackNote = string.Empty;
            if (SelectedCadAutoBind.Mode is DynamicBindMode mode)
            {
                DynamicBindResult bindRes = SvgDynamicBinder.ApplyBinding(finalXml, new DynamicBindOptions
                {
                    Mode = mode,
                    TargetKind = BindTargetKind.AllShapes,
                    AddIsaStatusBadges = SelectedCadAutoBind.AddBadges,
                    Theme = SelectedTheme,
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

            CadImportStats st = _lastCadResult.Stats;
            string deltaStr = FormatDeltaPercent(st.SizeReductionPercent);
            var (entry, _) = SymbolVaultService.ImportXmlContent(
                _vault,
                finalXml,
                baseName,
                category: "CAD",
                description: $"CAD import from {_loadedCad.Summary.FileName} [{st.SourceBlockName}]: {st.RawEntityCount} entities -> {st.OutputElementCount} SVG elements ({st.OutputBytes / 1024.0:0.1} KB, {deltaStr}).",
                tags: ["cad", _loadedCad.Summary.Format.ToLowerInvariant()],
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

    private void RefreshCadPreview()
    {
        if (_suppressCadRefresh || _loadedCad is null)
            return;

        try
        {
            var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CadLayerToggleItem l in CadLayers)
            {
                if (l.IsIncluded)
                    included.Add(l.Name);
            }

            var opts = new CadImportOptions
            {
                BlockName = SelectedCadBlock?.Name,
                IncludedLayers = CadLayers.Count > 0 ? included : null,
                FilterNoisyLayers = CadFilterNoisyLayers,
                SkipHiddenLayers = false,
                SimplifyTolerance = CadSimplifyTolerance,
                MinFeatureSize = CadMinFeatureSize,
                DecimalPlaces = CadDecimalPlaces,
                MergePathsByStyle = CadMergePaths,
                AutoRemapAciWhite = CadRemapWhiteLines,
                IncludeText = CadIncludeText,
                IncludeHatches = CadIncludeHatches
            };

            _lastCadResult = CadImporter.Import(_loadedCad, opts);
            CadImportStats s = _lastCadResult.Stats;

            CadStatsHeadline = $"{s.OutputBytes / 1024.0:0.1} KB  ({FormatDeltaPercent(s.SizeReductionPercent)} vs ~{s.RawEstimatedSvgBytes / 1024.0:0.1} KB raw)  ·  {s.OptimizedVertexCount:N0} verts ({FormatDeltaPercent(s.VertexReductionPercent)})";
            CadStatsDetail = $"Raw: {s.RawEntityCount:N0} entities ({s.RawVertexCount:N0} verts)  →  Output: {s.OutputElementCount:N0} SVG elements across {s.IncludedLayers.Count} layer(s)  ·  ViewBox: {s.ViewBoxWidth:0.#}×{s.ViewBoxHeight:0.#}";

            HmiColor bg = HmiColor.TryParse(CanvasBgHex, out HmiColor c) ? c : HmiColor.FromRgb(214, 220, 226);
            var (bgra, w, h) = _renderer.RenderBgra(_lastCadResult.SvgXml, 384, 384, bg);
            CadPreviewBitmap = BitmapHelper.FromBgra8888(bgra, w, h);
        }
        catch (Exception ex)
        {
            CadStatsHeadline = $"CAD preview error: {ex.Message}";
        }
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

    public async Task<ScadaExportReport> ExportCurrentSymbolAsync(string outputDirectory)
    {
        VaultSymbolEntry sym = SelectedSymbol ?? throw new InvalidOperationException("Select a symbol before exporting.");
        ScadaTarget target = SelectedTarget.Target;
        ScadaTheme theme = SelectedTheme;
        SvgHmiDtdVersion dtd = SelectedDtdVersion;
        SymbolVault vault = _vault;

        var pack = new ProjectExportPack
        {
            PackId = sym.Id,
            Name = sym.DisplayName,
            Target = target,
            ThemeId = theme.Id,
            DtdVersion = dtd,
            SymbolIds = [sym.Id]
        };

        StatusMessage = $"Exporting '{sym.Id}' for {target}...";
        ScadaExportReport report = await Task.Run(() =>
            ScadaExportService.ExportSymbols(vault, [sym], pack, theme, outputDirectory, _renderer));
        StatusMessage = $"Exported '{sym.Id}' for {report.Target}: {report.FilesWritten.Count} file(s) -> {report.OutputDirectory}";
        return report;
    }

    public async Task<ScadaExportReport> ExportSelectedPackAsync(string outputDirectory)
    {
        ScadaTarget target = SelectedTarget.Target;
        ScadaTheme theme = SelectedTheme;
        SvgHmiDtdVersion dtd = SelectedDtdVersion;
        SymbolVault vault = _vault;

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
                SymbolIds = [.. SelectedPack.SymbolIds]
            }
            : new ProjectExportPack
            {
                PackId = "vault-all",
                Name = vault.Index.Name,
                Target = target,
                ThemeId = theme.Id,
                DtdVersion = dtd,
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
            SelectedState = (EquipmentState)idx;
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
        foreach (EquipmentState st in EquipmentStateInfo.AllStates)
        {
            foreach (int rot in EquipmentStateInfo.StandardRotations)
            {
                var overrides = BuildCurrentOverrides();
                overrides["State"] = RtpuValue.FromNumber((int)st);
                overrides["Rotation"] = RtpuValue.FromNumber(rot);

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
        ReloadSelectedSymbol();
        if (_loadedCad is not null)
            RefreshCadPreview();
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
        PopulateCadLayersForCurrentBlock();
        _suppressCadRefresh = false;
        RefreshCadPreview();
    }
    partial void OnCadFilterNoisyLayersChanged(bool value)
    {
        if (!_suppressCadRefresh && CadLayers.Count > 0)
        {
            _suppressCadRefresh = true;
            foreach (CadLayerToggleItem l in CadLayers)
            {
                if (l.Info.IsNoisyByDefault)
                    l.IsIncluded = !value;
            }
            _suppressCadRefresh = false;
        }
        RefreshCadPreview();
    }
    partial void OnCadSimplifyToleranceChanged(double value) => RefreshCadPreview();
    partial void OnCadMinFeatureSizeChanged(double value) => RefreshCadPreview();
    partial void OnCadDecimalPlacesChanged(int value) => RefreshCadPreview();
    partial void OnCadMergePathsChanged(bool value) => RefreshCadPreview();
    partial void OnCadRemapWhiteLinesChanged(bool value) => RefreshCadPreview();
    partial void OnCadIncludeTextChanged(bool value) => RefreshCadPreview();
    partial void OnCadIncludeHatchesChanged(bool value) => RefreshCadPreview();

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

using System.Text.Json;
using System.Text.Json.Serialization;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Vault;

public enum VaultSymbolSourceKind
{
    Parametric,
    ImportedSvg,
    ImportedSvgHmi,
    ImportedCad
}

public sealed class VaultIndex
{
    public string SchemaVersion { get; set; } = "1.0";
    public string Name { get; set; } = "SCADA Symbol Library";
    public string DefaultThemeId { get; set; } = "isa101";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public List<VaultSymbolSummary> Symbols { get; set; } = [];
}

public sealed class VaultSymbolSummary
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Standard { get; set; } = string.Empty;
    public VaultSymbolSourceKind SourceKind { get; set; }
    public string Version { get; set; } = "1.0.0";
    public List<string> Tags { get; set; } = [];
}

public sealed class VaultSymbolEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Category { get; set; } = "General";
    public string Standard { get; set; } = "ISA-101";
    public string Version { get; set; } = "1.0.0";
    public string Description { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];

    public VaultSymbolSourceKind SourceKind { get; set; } = VaultSymbolSourceKind.Parametric;
    public string? GeneratorId { get; set; }
    public string? VariantOf { get; set; }
    public string? DefaultLabel { get; set; }
    public string SourceFileName { get; set; } = "source.svghmi";
    public Dictionary<string, string> ParameterOverrides { get; set; } = new(StringComparer.Ordinal);
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public VaultSymbolSummary ToSummary() => new()
    {
        Id = Id,
        DisplayName = DisplayName,
        Category = Category,
        Standard = Standard,
        SourceKind = SourceKind,
        Version = Version,
        Tags = [.. Tags]
    };
}

public sealed class ProjectExportPack
{
    public string PackId { get; set; } = "plant-standard";
    public string Name { get; set; } = "Standard Plant Pack";
    public string Description { get; set; } = "Core rotating, bulk-handling, valve, and instrumentation symbols.";
    public ScadaTarget Target { get; set; } = ScadaTarget.WinCcUnified;
    public string ThemeId { get; set; } = "isa101";
    public SvgHmiDtdVersion DtdVersion { get; set; } = SvgHmiDtdVersion.Svg14;
    public List<EquipmentState> States { get; set; } = [.. EquipmentStateInfo.AllStates];
    public StateColorMap? CustomStateMap { get; set; }
    public List<int> Rotations { get; set; } = [0, 90, 180, 270];
    public int RasterSize { get; set; } = 128;
    public int RasterScale { get; set; } = 2;
    public CitectBmpMode CitectBmpMode { get; set; } = CitectBmpMode.ChromaKeyNonAa;
    public string ChromaKeyHex { get; set; } = "#FF00FF";
    public string MatteBackgroundHex { get; set; } = "#C0C0C0";
    public List<string> SymbolIds { get; set; } = [];
}

public sealed class SymbolVault
{
    public string RootDirectory { get; init; } = string.Empty;
    public VaultIndex Index { get; set; } = new();
    public List<VaultSymbolEntry> Symbols { get; } = [];
    public List<ProjectExportPack> Packs { get; } = [];
    public List<ScadaTheme> CustomThemes { get; } = [];

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };
}

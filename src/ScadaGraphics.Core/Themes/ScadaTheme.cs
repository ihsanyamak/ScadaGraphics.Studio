using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScadaGraphics.Core.Themes;

/// <summary>
/// Defines the color palette, stroke weights, shading behavior, and ISA-101 shape badge policy
/// for rendering and compiling SCADA symbols. Fully JSON-serializable for custom <c>theme.json</c> profiles.
/// </summary>
public sealed class ScadaTheme
{
    public string Id { get; set; } = "isa101";
    public string Name { get; set; } = "ISA-101 High-Performance";
    public string Description { get; set; } = "Neutral gray baseline; saturated color reserved for abnormal states with redundant ISA-101 shape badges.";

    public string CanvasBackground { get; set; } = "#D6DCE2";
    public string BodyStroke { get; set; } = "#2B323A";
    public string DetailStroke { get; set; } = "#4A5562";

    public string StoppedFill { get; set; } = "#9EA8B3";
    public string RunningFill { get; set; } = "#ECEFF3";
    public string FaultFill { get; set; } = "#D92B2B";
    public string WarningFill { get; set; } = "#E6A800";
    public string ManualFill { get; set; } = "#2F7ED8";
    public string BypassFill { get; set; } = "#7C4DFF";

    public string MaterialFill { get; set; } = "#5A7184";
    public string MaterialStroke { get; set; } = "#334454";
    public string AccentFill { get; set; } = "#37475A";
    public string LabelColor { get; set; } = "#1E252D";
    public string BadgeTextColor { get; set; } = "#FFFFFF";

    public double StrokeWidth { get; set; } = 2.0;
    public bool UseMetallicGradient { get; set; } = false;
    public bool ShowIsaShapeBadges { get; set; } = true;

    public HmiColor GetStateColor(EquipmentState state) => HmiColor.Parse(state switch
    {
        EquipmentState.Stopped => StoppedFill,
        EquipmentState.Running => RunningFill,
        EquipmentState.Fault => FaultFill,
        EquipmentState.Warning => WarningFill,
        EquipmentState.Manual => ManualFill,
        EquipmentState.Bypass => BypassFill,
        _ => StoppedFill
    });

    public string GetStateHex(EquipmentState state) => state switch
    {
        EquipmentState.Stopped => StoppedFill,
        EquipmentState.Running => RunningFill,
        EquipmentState.Fault => FaultFill,
        EquipmentState.Warning => WarningFill,
        EquipmentState.Manual => ManualFill,
        EquipmentState.Bypass => BypassFill,
        _ => StoppedFill
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ScadaTheme FromJson(string json)
    {
        var theme = JsonSerializer.Deserialize<ScadaTheme>(json, JsonOptions);
        if (theme is null || string.IsNullOrWhiteSpace(theme.Id))
            throw new InvalidDataException("Invalid SCADA theme JSON: missing 'id'.");
        return theme;
    }

    public static ScadaTheme LoadFromFile(string path) => FromJson(File.ReadAllText(path));

    public void SaveToFile(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, ToJson());
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

public static class ScadaThemeRegistry
{
    public static ScadaTheme Isa101 { get; } = new()
    {
        Id = "isa101",
        Name = "ISA-101 High-Performance",
        Description = "Low-fatigue neutral gray baseline; white-gray running state; saturated color reserved for fault/warning/manual/bypass with redundant ISA-101 shape badges.",
        CanvasBackground = "#D6DCE2",
        BodyStroke = "#2B323A",
        DetailStroke = "#4A5562",
        StoppedFill = "#98A2AD",
        RunningFill = "#F1F4F8",
        FaultFill = "#D92B2B",
        WarningFill = "#E6A800",
        ManualFill = "#2F7ED8",
        BypassFill = "#7C4DFF",
        MaterialFill = "#526B82",
        MaterialStroke = "#2F4152",
        AccentFill = "#37475A",
        LabelColor = "#1D242B",
        BadgeTextColor = "#FFFFFF",
        StrokeWidth = 2.0,
        UseMetallicGradient = false,
        ShowIsaShapeBadges = true
    };

    public static ScadaTheme ClassicWinCc { get; } = new()
    {
        Id = "classic-wincc",
        Name = "Classic WinCC",
        Description = "Traditional metallic-shaded WinCC / Citect SCADA palette (gray stopped, green running, red fault, amber warning, cyan manual).",
        CanvasBackground = "#C0C0C0",
        BodyStroke = "#22262B",
        DetailStroke = "#495057",
        StoppedFill = "#9CA4AD",
        RunningFill = "#26A84C",
        FaultFill = "#E02424",
        WarningFill = "#F0B400",
        ManualFill = "#0097DB",
        BypassFill = "#9C3EA8",
        MaterialFill = "#3B7EA1",
        MaterialStroke = "#24526B",
        AccentFill = "#424B54",
        LabelColor = "#14181D",
        BadgeTextColor = "#FFFFFF",
        StrokeWidth = 2.0,
        UseMetallicGradient = true,
        ShowIsaShapeBadges = true
    };

    public static ScadaTheme DarkControlRoom { get; } = new()
    {
        Id = "dark-control-room",
        Name = "Dark Control Room",
        Description = "Low-glare dark slate palette designed for 24/7 operator control rooms and WinCC Unified dark style.",
        CanvasBackground = "#1E242B",
        BodyStroke = "#9BA8B7",
        DetailStroke = "#6E7D8F",
        StoppedFill = "#3E4854",
        RunningFill = "#22B8A6",
        FaultFill = "#EF4444",
        WarningFill = "#F59E0B",
        ManualFill = "#3B82F6",
        BypassFill = "#A855F7",
        MaterialFill = "#38BDF8",
        MaterialStroke = "#0284C7",
        AccentFill = "#27303A",
        LabelColor = "#E6EDF3",
        BadgeTextColor = "#FFFFFF",
        StrokeWidth = 2.0,
        UseMetallicGradient = true,
        ShowIsaShapeBadges = true
    };

    public static IReadOnlyList<ScadaTheme> BuiltInThemes { get; } =
    [
        Isa101,
        ClassicWinCc,
        DarkControlRoom
    ];

    public static ScadaTheme Resolve(string idOrPath)
    {
        if (string.IsNullOrWhiteSpace(idOrPath))
            return Isa101;

        foreach (ScadaTheme t in BuiltInThemes)
        {
            if (t.Id.Equals(idOrPath, StringComparison.OrdinalIgnoreCase) ||
                t.Name.Equals(idOrPath, StringComparison.OrdinalIgnoreCase))
            {
                return t;
            }
        }

        if (File.Exists(idOrPath))
            return ScadaTheme.LoadFromFile(idOrPath);

        throw new ArgumentException($"Unknown SCADA theme '{idOrPath}'. Available built-ins: isa101, classic-wincc, dark-control-room, or a path to a theme.json file.");
    }
}

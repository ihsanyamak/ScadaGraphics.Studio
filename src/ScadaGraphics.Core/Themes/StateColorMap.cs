using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScadaGraphics.Core.Themes;

/// <summary>
/// Maps a discrete PLC/HMI status integer (sequential or bitmask value) to a deterministic fill/stroke color
/// and optional WinCC flashing alternate color.
/// </summary>
public sealed class StateColorRule
{
    public int Value { get; init; }
    public string Name { get; init; } = string.Empty;
    public string ShortCode { get; init; } = string.Empty;
    public string FillColorHex { get; init; } = "#C0C0C0";
    public string? FlashAltColorHex { get; init; }

    [JsonIgnore]
    public bool Flashes => !string.IsNullOrWhiteSpace(FlashAltColorHex);

    /// <summary>
    /// Normalized <c>#RRGGBB</c> hex string for <see cref="FillColorHex"/>.
    /// </summary>
    [JsonIgnore]
    public string NormalizedFillHex =>
        HmiColor.TryParse(FillColorHex, out HmiColor c) ? c.ToHexRgb() : "#C0C0C0";

    /// <summary>
    /// Windows / WinCC <c>COLORREF</c> BGR decimal value (<c>R | (G &lt;&lt; 8) | (B &lt;&lt; 16)</c>),
    /// e.g. <c>#C0C0C0 -> 12632256</c>, <c>#00FF00 -> 65280</c>, <c>#FF0000 -> 255</c>, <c>#3366FF -> 16737843</c>.
    /// </summary>
    [JsonIgnore]
    public int WinCcColorRefBgr
    {
        get
        {
            HmiColor c = HmiColor.TryParse(FillColorHex, out HmiColor parsed)
                ? parsed
                : HmiColor.FromRgb(192, 192, 192);
            return c.R | (c.G << 8) | (c.B << 16);
        }
    }

    [JsonIgnore]
    public int? WinCcFlashAltColorRefBgr
    {
        get
        {
            if (string.IsNullOrWhiteSpace(FlashAltColorHex) || !HmiColor.TryParse(FlashAltColorHex, out HmiColor parsed))
                return null;
            return parsed.R | (parsed.G << 8) | (parsed.B << 16);
        }
    }
}

/// <summary>
/// Customizable PLC status-to-color table used by both dynamic <c>.svghmi</c> bindings
/// and deduplicated multi-state Faceplate Graphic List exports (WinCC RT Professional, WinCC Classic, Citect).
/// </summary>
public sealed class StateColorMap
{
    public string Id { get; init; } = StateColorMapRegistry.SequentialId;
    public string Name { get; init; } = "Standard Sequential (0..5)";
    public string Description { get; init; } = string.Empty;
    public string ParameterName { get; init; } = "State";
    public int DefaultValue { get; init; }
    public List<StateColorRule> Rules { get; init; } = [];

    [JsonIgnore]
    public bool IsStandardSequential =>
        string.Equals(Id, StateColorMapRegistry.SequentialId, StringComparison.OrdinalIgnoreCase);

    public StateColorRule? FindRule(int value) =>
        Rules.FirstOrDefault(r => r.Value == value);

    public StateColorRule GetDefaultRule() =>
        FindRule(DefaultValue)
        ?? Rules.FirstOrDefault()
        ?? new StateColorRule { Value = 0, Name = "Stopped", ShortCode = "stop", FillColorHex = "#C0C0C0" };

    /// <summary>
    /// Returns the distinct normalized <c>#RRGGBB</c> fill colors in rule order so Faceplate Graphic Lists
    /// can emit one clean asset per unique color instead of redundant identical copies.
    /// </summary>
    public IReadOnlyList<(string ColorHex, StateColorRule RepresentativeRule, IReadOnlyList<StateColorRule> MatchingRules)> GetDistinctColorGroups()
    {
        var order = new List<string>();
        var map = new Dictionary<string, List<StateColorRule>>(StringComparer.OrdinalIgnoreCase);

        foreach (StateColorRule rule in Rules)
        {
            string hex = rule.NormalizedFillHex;
            if (!map.TryGetValue(hex, out List<StateColorRule>? bucket))
            {
                bucket = [];
                map[hex] = bucket;
                order.Add(hex);
            }
            bucket.Add(rule);
        }

        return order
            .Select(hex => (hex, map[hex][0], (IReadOnlyList<StateColorRule>)map[hex]))
            .ToList();
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static StateColorMap FromJson(string json)
    {
        StateColorMap parsed = JsonSerializer.Deserialize<StateColorMap>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid state-map JSON content.");
        if (parsed.Rules.Count == 0)
            throw new InvalidDataException("State map must define at least one status rule.");
        return parsed;
    }

    public static StateColorMap LoadFromFile(string filePath) =>
        FromJson(File.ReadAllText(filePath, Encoding.UTF8));

    public void SaveToFile(string filePath)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(filePath, ToJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public override string ToString() => Name;
}

public static class StateColorMapRegistry
{
    public const string SequentialId = "standard-0-5";
    public const string BitmaskStatusId = "plc-bitmask-status";

    /// <summary>
    /// Standard sequential 0..5 SCADA state map driven by the active <see cref="ScadaTheme"/>.
    /// </summary>
    public static StateColorMap CreateSequential0To5(ScadaTheme? theme = null)
    {
        ScadaTheme t = theme ?? ScadaThemeRegistry.Isa101;
        return new StateColorMap
        {
            Id = SequentialId,
            Name = "Standard Sequential (0..5)",
            Description = "0=Stopped, 1=Running, 2=Fault, 3=Warning, 4=Manual, 5=Bypass mapped to the active theme.",
            ParameterName = "State",
            DefaultValue = 0,
            Rules =
            [
                new StateColorRule { Value = 0, Name = "Stopped", ShortCode = "stop", FillColorHex = t.StoppedFill },
                new StateColorRule { Value = 1, Name = "Running", ShortCode = "run", FillColorHex = t.RunningFill },
                new StateColorRule { Value = 2, Name = "Fault", ShortCode = "flt", FillColorHex = t.FaultFill },
                new StateColorRule { Value = 3, Name = "Warning", ShortCode = "wrn", FillColorHex = t.WarningFill },
                new StateColorRule { Value = 4, Name = "Manual", ShortCode = "man", FillColorHex = t.ManualFill },
                new StateColorRule { Value = 5, Name = "Bypass", ShortCode = "byp", FillColorHex = t.BypassFill }
            ]
        };
    }

    /// <summary>
    /// Classic IEC 61131-3 PLC status-word bitmask mapping (+1 Run, +4 Fault/Flash, +16 Manual)
    /// covering 8 discrete states (0, 1, 4, 5, 16, 17, 20, 21) across 5 distinct fill colors.
    /// </summary>
    public static StateColorMap PlcBitmaskStatusWord { get; } = new()
    {
        Id = BitmaskStatusId,
        Name = "PLC Bitmask Status (0/1/4/5/16/17/20/21)",
        Description = "Bit 0 (+1) = Run, Bit 2 (+4) = Fault (Flash), Bit 4 (+16) = Manual. Deduplicates to 5 unique colors for WinCC Faceplate Graphic Lists.",
        ParameterName = "Status",
        DefaultValue = 0,
        Rules =
        [
            new StateColorRule { Value = 0, Name = "Auto Stopped", ShortCode = "auto_stop", FillColorHex = "#C0C0C0" },
            new StateColorRule { Value = 1, Name = "Auto Running", ShortCode = "auto_run", FillColorHex = "#00FF00" },
            new StateColorRule { Value = 4, Name = "Auto Fault", ShortCode = "auto_flt", FillColorHex = "#FF0000", FlashAltColorHex = "#C0C0C0" },
            new StateColorRule { Value = 5, Name = "Auto Run + Fault", ShortCode = "auto_run_flt", FillColorHex = "#FF0000", FlashAltColorHex = "#00FF00" },
            new StateColorRule { Value = 16, Name = "Manual Stopped", ShortCode = "man_stop", FillColorHex = "#3366FF" },
            new StateColorRule { Value = 17, Name = "Manual Running", ShortCode = "man_run", FillColorHex = "#008000" },
            new StateColorRule { Value = 20, Name = "Manual Fault", ShortCode = "man_flt", FillColorHex = "#FF0000", FlashAltColorHex = "#3366FF" },
            new StateColorRule { Value = 21, Name = "Manual Run + Fault", ShortCode = "man_run_flt", FillColorHex = "#008000", FlashAltColorHex = "#FF0000" }
        ]
    };

    public static IReadOnlyList<StateColorMap> CreateBuiltInMaps(ScadaTheme? theme = null) =>
    [
        CreateSequential0To5(theme),
        PlcBitmaskStatusWord
    ];

    public static StateColorMap Resolve(string idOrFilePath, ScadaTheme? theme = null)
    {
        if (string.IsNullOrWhiteSpace(idOrFilePath))
            return CreateSequential0To5(theme);

        string trimmed = idOrFilePath.Trim();
        if (File.Exists(trimmed))
            return StateColorMap.LoadFromFile(trimmed);

        return trimmed.ToLowerInvariant() switch
        {
            "bitmask" or "plc-bitmask" or BitmaskStatusId or "status-word" => PlcBitmaskStatusWord,
            "standard" or "sequential" or SequentialId => CreateSequential0To5(theme),
            _ => throw new ArgumentException($"Unknown state map '{idOrFilePath}'. Use 'standard', 'bitmask', or a path to a state-map.json file.", nameof(idOrFilePath))
        };
    }
}

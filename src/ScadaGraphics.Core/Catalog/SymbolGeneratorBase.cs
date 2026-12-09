using System.Globalization;
using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Catalog;

public enum SymbolCategory
{
    BulkProcess,
    FluidMechanical,
    ThermalProcess,
    ElectricalPiping
}

public sealed record SymbolDescriptor(
    string Id,
    string Name,
    string DisplayName,
    SymbolCategory Category,
    string Standard,
    string Description,
    IReadOnlyList<string> Tags,
    bool SupportsFillLevel = false,
    bool SupportsPosition = false,
    bool SupportsActivePath = false,
    bool SupportsProcessValue = false);

public interface ISymbolGenerator
{
    SymbolDescriptor Descriptor { get; }
    ScadaSymbolDocument Generate(ScadaTheme theme, string? defaultLabel = null);
}

internal static class SymbolBuilder
{
    public const string BodyFillExpr = "{{ LocalProps.BodyColorCss }}";
    public const string BodyLightExpr = "{{ LocalProps.BodyLightCss }}";
    public const string BodyDarkExpr = "{{ LocalProps.BodyDarkCss }}";
    public const string StrokeExpr = "{{ LocalProps.BodyStrokeCss }}";
    public const string MaterialFillExpr = "{{ LocalProps.MaterialFillCss }}";
    public const string MaterialDarkExpr = "{{ LocalProps.MaterialDarkCss }}";

    public static ScadaSymbolDocument CreateBase(
        SymbolDescriptor desc,
        ScadaTheme theme,
        string? defaultLabel = null,
        bool includeHorizontalGradient = true,
        bool includeVerticalGradient = false)
    {
        var doc = new ScadaSymbolDocument
        {
            Id = desc.Id,
            Name = desc.Name,
            DisplayName = desc.DisplayName,
            Category = desc.Category.ToString(),
            Standard = desc.Standard,
            Version = "1.0.0",
            Description = desc.Description,
            Tags = [.. desc.Tags],
            ViewBoxWidth = 128,
            ViewBoxHeight = 128
        };

        // Standard parameters (RT Prof V20 safe: numeric & HmiColor & string, no Enum)
        doc.Parameters.Add(new HmiParamDef
        {
            Name = "State",
            Type = "number",
            DefaultValue = "0",
            Description = "0=Stopped, 1=Running, 2=Fault, 3=Warning, 4=Manual, 5=Bypass",
            Min = 0,
            Max = 5
        });

        doc.Parameters.Add(new HmiParamDef
        {
            Name = "Rotation",
            Type = "number",
            DefaultValue = "0",
            Description = "Body orientation in degrees (0, 90, 180, 270)",
            Min = 0,
            Max = 270
        });

        if (desc.SupportsFillLevel)
        {
            doc.Parameters.Add(new HmiParamDef
            {
                Name = "FillLevel",
                Type = "number",
                DefaultValue = "60",
                Description = "Material/liquid level percentage (0..100)",
                Min = 0,
                Max = 100
            });
        }

        if (desc.SupportsPosition)
        {
            doc.Parameters.Add(new HmiParamDef
            {
                Name = "Position",
                Type = "number",
                DefaultValue = "50",
                Description = "Gate/damper/valve opening percentage (0..100)",
                Min = 0,
                Max = 100
            });
        }

        if (desc.SupportsActivePath)
        {
            doc.Parameters.Add(new HmiParamDef
            {
                Name = "ActivePath",
                Type = "number",
                DefaultValue = "0",
                Description = "Selected diverter discharge path index (0, 1, 2)",
                Min = 0,
                Max = 2
            });
        }

        if (desc.SupportsProcessValue)
        {
            doc.Parameters.Add(new HmiParamDef
            {
                Name = "ProcessValue",
                Type = "string",
                DefaultValue = "42.5",
                Description = "Formatted process measurement readout"
            });
        }

        doc.Parameters.Add(new HmiParamDef
        {
            Name = "Label",
            Type = "string",
            DefaultValue = defaultLabel ?? string.Empty,
            Description = "Equipment tag label (e.g. M-101, S-01)"
        });

        // Theme color parameters as HmiColor (0xAARRGGBB) so engineers can override colors right inside WinCC
        doc.Parameters.Add(new HmiParamDef { Name = "StoppedColor", Type = "HmiColor", DefaultValue = HmiColor.Parse(theme.StoppedFill).ToHmiHex() });
        doc.Parameters.Add(new HmiParamDef { Name = "RunningColor", Type = "HmiColor", DefaultValue = HmiColor.Parse(theme.RunningFill).ToHmiHex() });
        doc.Parameters.Add(new HmiParamDef { Name = "FaultColor", Type = "HmiColor", DefaultValue = HmiColor.Parse(theme.FaultFill).ToHmiHex() });
        doc.Parameters.Add(new HmiParamDef { Name = "WarningColor", Type = "HmiColor", DefaultValue = HmiColor.Parse(theme.WarningFill).ToHmiHex() });
        doc.Parameters.Add(new HmiParamDef { Name = "ManualColor", Type = "HmiColor", DefaultValue = HmiColor.Parse(theme.ManualFill).ToHmiHex() });
        doc.Parameters.Add(new HmiParamDef { Name = "BypassColor", Type = "HmiColor", DefaultValue = HmiColor.Parse(theme.BypassFill).ToHmiHex() });
        doc.Parameters.Add(new HmiParamDef { Name = "StrokeColor", Type = "HmiColor", DefaultValue = HmiColor.Parse(theme.BodyStroke).ToHmiHex() });
        doc.Parameters.Add(new HmiParamDef { Name = "MaterialColor", Type = "HmiColor", DefaultValue = HmiColor.Parse(theme.MaterialFill).ToHmiHex() });

        // RTPU locals computing state color + HSV Lighter/Darker shading
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "StateColor",
            Type = "HmiColor",
            Expression = "{{ eq(ParamProps.State, 1) ? ParamProps.RunningColor : (eq(ParamProps.State, 2) ? ParamProps.FaultColor : (eq(ParamProps.State, 3) ? ParamProps.WarningColor : (eq(ParamProps.State, 4) ? ParamProps.ManualColor : (eq(ParamProps.State, 5) ? ParamProps.BypassColor : ParamProps.StoppedColor)))) }}"
        });
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "StateColorLight",
            Type = "HmiColor",
            Expression = "{{ Converter.Lighter(LocalProps.StateColor, 0.24) }}"
        });
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "StateColorDark",
            Type = "HmiColor",
            Expression = "{{ Converter.Darker(LocalProps.StateColor, 0.28) }}"
        });
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "BodyColorCss",
            Type = "string",
            Expression = "{{ Converter.RGBA(LocalProps.StateColor) }}"
        });
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "BodyLightCss",
            Type = "string",
            Expression = "{{ Converter.RGBA(LocalProps.StateColorLight) }}"
        });
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "BodyDarkCss",
            Type = "string",
            Expression = "{{ Converter.RGBA(LocalProps.StateColorDark) }}"
        });
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "BodyStrokeCss",
            Type = "string",
            Expression = "{{ Converter.RGBA(ParamProps.StrokeColor) }}"
        });
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "MaterialFillCss",
            Type = "string",
            Expression = "{{ Converter.RGBA(ParamProps.MaterialColor) }}"
        });
        doc.Locals.Add(new HmiLocalDef
        {
            Name = "MaterialDarkCss",
            Type = "string",
            Expression = "{{ Converter.RGBA(Converter.Darker(ParamProps.MaterialColor, 0.24)) }}"
        });

        // Siemens Portal V20 gradient stops use CSS2 RGB() for stop-color + Alpha() for stop-opacity
        const string stopBodyRgb = "{{ Converter.RGB(LocalProps.StateColor) }}";
        const string stopBodyAlpha = "{{ Converter.Alpha(LocalProps.StateColor) }}";
        const string stopLightRgb = "{{ Converter.RGB(LocalProps.StateColorLight) }}";
        const string stopLightAlpha = "{{ Converter.Alpha(LocalProps.StateColorLight) }}";
        const string stopDarkRgb = "{{ Converter.RGB(LocalProps.StateColorDark) }}";
        const string stopDarkAlpha = "{{ Converter.Alpha(LocalProps.StateColorDark) }}";

        if (theme.UseMetallicGradient)
        {
            if (includeHorizontalGradient)
            {
                doc.Gradients.Add(new VectorGradient
                {
                    Id = "bodyGradH",
                    Kind = GradientKind.Linear,
                    X1 = "0%", Y1 = "0%", X2 = "100%", Y2 = "0%",
                    Stops =
                    [
                        new VectorGradientStop { Offset = "0%", StopColor = theme.StoppedFill, BindStopColor = stopDarkRgb, BindStopOpacity = stopDarkAlpha },
                        new VectorGradientStop { Offset = "32%", StopColor = theme.StoppedFill, BindStopColor = stopLightRgb, BindStopOpacity = stopLightAlpha },
                        new VectorGradientStop { Offset = "68%", StopColor = theme.StoppedFill, BindStopColor = stopBodyRgb, BindStopOpacity = stopBodyAlpha },
                        new VectorGradientStop { Offset = "100%", StopColor = theme.StoppedFill, BindStopColor = stopDarkRgb, BindStopOpacity = stopDarkAlpha }
                    ]
                });
            }

            if (includeVerticalGradient)
            {
                doc.Gradients.Add(new VectorGradient
                {
                    Id = "bodyGradV",
                    Kind = GradientKind.Linear,
                    X1 = "0%", Y1 = "0%", X2 = "0%", Y2 = "100%",
                    Stops =
                    [
                        new VectorGradientStop { Offset = "0%", StopColor = theme.StoppedFill, BindStopColor = stopDarkRgb, BindStopOpacity = stopDarkAlpha },
                        new VectorGradientStop { Offset = "35%", StopColor = theme.StoppedFill, BindStopColor = stopLightRgb, BindStopOpacity = stopLightAlpha },
                        new VectorGradientStop { Offset = "72%", StopColor = theme.StoppedFill, BindStopColor = stopBodyRgb, BindStopOpacity = stopBodyAlpha },
                        new VectorGradientStop { Offset = "100%", StopColor = theme.StoppedFill, BindStopColor = stopDarkRgb, BindStopOpacity = stopDarkAlpha }
                    ]
                });
            }
        }

        return doc;
    }

    public static VectorGroup CreateRotatableBodyGroup()
    {
        var grp = new VectorGroup
        {
            Id = "equipment-body",
            Transform = "rotate(0 64 64)"
        };
        grp.Bindings["transform"] = "{{ 'rotate(' + ParamProps.Rotation + ' 64 64)' }}";
        return grp;
    }

    public static void ApplyBodyPaint(VectorNode node, ScadaTheme theme, bool verticalGradient = false)
    {
        node.Stroke = theme.BodyStroke;
        node.StrokeWidth = theme.StrokeWidth;
        node.StrokeLineJoin = "round";
        node.StrokeLineCap = "round";
        node.Bindings["stroke"] = StrokeExpr;

        if (theme.UseMetallicGradient)
        {
            node.Fill = verticalGradient ? "url(#bodyGradV)" : "url(#bodyGradH)";
        }
        else
        {
            node.Fill = theme.StoppedFill;
            node.Bindings["fill"] = BodyFillExpr;
        }
    }

    public static void ApplyFlatBodyPaint(VectorNode node, ScadaTheme theme)
    {
        node.Fill = theme.StoppedFill;
        node.Stroke = theme.BodyStroke;
        node.StrokeWidth = theme.StrokeWidth;
        node.StrokeLineJoin = "round";
        node.StrokeLineCap = "round";
        node.Bindings["fill"] = BodyFillExpr;
        node.Bindings["stroke"] = StrokeExpr;
    }

    public static void ApplyDarkShadePaint(VectorNode node, ScadaTheme theme)
    {
        node.Fill = theme.AccentFill;
        node.Stroke = theme.BodyStroke;
        node.StrokeWidth = Math.Max(1.4, theme.StrokeWidth * 0.85);
        node.StrokeLineJoin = "round";
        node.Bindings["fill"] = BodyDarkExpr;
        node.Bindings["stroke"] = StrokeExpr;
    }

    public static void ApplyLightShadePaint(VectorNode node, ScadaTheme theme)
    {
        node.Fill = theme.StoppedFill;
        node.Stroke = theme.BodyStroke;
        node.StrokeWidth = Math.Max(1.4, theme.StrokeWidth * 0.85);
        node.StrokeLineJoin = "round";
        node.Bindings["fill"] = BodyLightExpr;
        node.Bindings["stroke"] = StrokeExpr;
    }

    public static void ApplyMaterialPaint(VectorNode node, ScadaTheme theme)
    {
        node.Fill = theme.MaterialFill;
        node.Stroke = "none";
        node.Bindings["fill"] = MaterialFillExpr;
    }

    public static VectorLine DetailLine(double x1, double y1, double x2, double y2, ScadaTheme theme, double? width = null, string? dash = null) =>
        new()
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
            Stroke = theme.DetailStroke,
            StrokeWidth = width ?? Math.Max(1.2, theme.StrokeWidth * 0.75),
            StrokeLineCap = "round",
            StrokeDashArray = dash
        };

    public static VectorRect BuildFillLevelRect(
        string id, double x, double topY, double width, double fullHeight, string clipPathId, ScadaTheme theme)
    {
        string topStr = Fmt(topY);
        string hStr = Fmt(fullHeight);
        var rect = new VectorRect
        {
            Id = id,
            X = x,
            Y = topY + fullHeight * 0.4,
            Width = width,
            Height = fullHeight * 0.6,
            ClipPath = $"url(#{clipPathId})"
        };
        ApplyMaterialPaint(rect, theme);
        rect.Bindings["y"] = $"{{{{ {topStr} + ({hStr} * (1 - Converter.Bounds(ParamProps.FillLevel, 0, 100) / 100)) }}}}";
        rect.Bindings["height"] = $"{{{{ {hStr} * (Converter.Bounds(ParamProps.FillLevel, 0, 100) / 100) }}}}";
        return rect;
    }

    /// <summary>
    /// Appends upright ISA-101 redundant shape-coded status badges (Fault diamond, Warning triangle,
    /// Manual square 'M', Bypass hexagon 'B') and optional equipment tag label.
    /// </summary>
    public static void AppendStandardOverlays(ScadaSymbolDocument doc, ScadaTheme theme, double labelY = 120)
    {
        if (theme.ShowIsaShapeBadges)
        {
            var badges = new VectorGroup { Id = "isa-status-badges" };

            // Fault (State == 2): Red Diamond with '!'
            var faultGrp = new VectorGroup { Id = "badge-fault", Display = "none" };
            faultGrp.Bindings["display"] = "{{ eq(ParamProps.State, 2) ? 'inline' : 'none' }}";
            faultGrp.Children.Add(new VectorPolygon
            {
                Points = [(112, 4), (124, 16), (112, 28), (100, 16)],
                Fill = theme.FaultFill,
                Stroke = "#FFFFFF",
                StrokeWidth = 1.6,
                StrokeLineJoin = "round"
            });
            faultGrp.Children.Add(new VectorText
            {
                X = 112, Y = 16.5, Text = "!", FontSize = 13, FontWeight = "bold",
                Fill = theme.BadgeTextColor
            });
            badges.Children.Add(faultGrp);

            // Warning (State == 3): Amber Triangle with '!'
            var warnGrp = new VectorGroup { Id = "badge-warning", Display = "none" };
            warnGrp.Bindings["display"] = "{{ eq(ParamProps.State, 3) ? 'inline' : 'none' }}";
            warnGrp.Children.Add(new VectorPolygon
            {
                Points = [(112, 4), (124, 26), (100, 26)],
                Fill = theme.WarningFill,
                Stroke = "#1E252D",
                StrokeWidth = 1.5,
                StrokeLineJoin = "round"
            });
            warnGrp.Children.Add(new VectorText
            {
                X = 112, Y = 19, Text = "!", FontSize = 12, FontWeight = "bold",
                Fill = "#1A1E24"
            });
            badges.Children.Add(warnGrp);

            // Manual (State == 4): Blue Square with 'M'
            var manGrp = new VectorGroup { Id = "badge-manual", Display = "none" };
            manGrp.Bindings["display"] = "{{ eq(ParamProps.State, 4) ? 'inline' : 'none' }}";
            manGrp.Children.Add(new VectorRect
            {
                X = 101, Y = 5, Width = 22, Height = 22, Rx = 3, Ry = 3,
                Fill = theme.ManualFill,
                Stroke = "#FFFFFF",
                StrokeWidth = 1.5
            });
            manGrp.Children.Add(new VectorText
            {
                X = 112, Y = 16.5, Text = "M", FontSize = 12, FontWeight = "bold",
                Fill = theme.BadgeTextColor
            });
            badges.Children.Add(manGrp);

            // Bypass (State == 5): Purple Hexagon with 'B'
            var bypGrp = new VectorGroup { Id = "badge-bypass", Display = "none" };
            bypGrp.Bindings["display"] = "{{ eq(ParamProps.State, 5) ? 'inline' : 'none' }}";
            bypGrp.Children.Add(new VectorPolygon
            {
                Points = [(106, 5), (118, 5), (124, 16), (118, 27), (106, 27), (100, 16)],
                Fill = theme.BypassFill,
                Stroke = "#FFFFFF",
                StrokeWidth = 1.5,
                StrokeLineJoin = "round"
            });
            bypGrp.Children.Add(new VectorText
            {
                X = 112, Y = 16.5, Text = "B", FontSize = 12, FontWeight = "bold",
                Fill = theme.BadgeTextColor
            });
            badges.Children.Add(bypGrp);

            doc.Nodes.Add(badges);
        }

        // Upright bottom label
        var lbl = new VectorText
        {
            Id = "equipment-label",
            X = 64,
            Y = labelY,
            FontSize = 11,
            FontWeight = "bold",
            Fill = theme.LabelColor,
            HmiTextBinding = "{{ ParamProps.Label }}"
        };
        lbl.Bindings["display"] = "{{ eq(ParamProps.Label, '') ? 'none' : 'inline' }}";
        doc.Nodes.Add(lbl);
    }

    public static string Fmt(double v) =>
        Math.Abs(v - Math.Round(v)) < 1e-6
            ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
            : v.ToString("0.##", CultureInfo.InvariantCulture);
}

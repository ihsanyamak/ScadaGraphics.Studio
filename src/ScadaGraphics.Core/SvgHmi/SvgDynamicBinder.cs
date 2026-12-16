using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.SvgHmi;

public enum DynamicBindMode
{
    /// <summary>
    /// Exposes a direct <c>BodyColor</c> (<c>HmiColor</c>) widget parameter bound via
    /// <c>hmi-bind:fill="{{ Converter.RGBA(ParamProps.BodyColor) }}"</c> — matching WinCC's built-in Square BackColor.
    /// </summary>
    DirectBodyColor,

    /// <summary>
    /// Exposes a direct <c>StrokeColor</c> (<c>HmiColor</c>) widget parameter bound via
    /// <c>hmi-bind:stroke="{{ Converter.RGBA(ParamProps.StrokeColor) }}"</c>.
    /// </summary>
    DirectStrokeColor,

    /// <summary>
    /// Binds fill color to a 0..5 equipment <c>State</c> parameter (Stopped, Running, Fault, Warning, Manual, Bypass)
    /// with optional upright ISA-101 redundant shape badges.
    /// </summary>
    StateColorFill,

    /// <summary>
    /// Binds stroke color to a 0..5 equipment <c>State</c> parameter (ideal for CAD wireframes and P&amp;ID linework)
    /// with optional upright ISA-101 redundant shape badges.
    /// </summary>
    StateColorStroke,

    /// <summary>
    /// Wraps matched closed container shape(s) in a <c>&lt;clipPath&gt;</c> and binds a 0–100% <c>FillLevel</c>
    /// material bar inside the container silhouette.
    /// </summary>
    FillLevelClip
}

public enum BindTargetKind
{
    AllShapes,
    LayerOrGroup,
    ElementId,
    FillColor,
    StrokeColor
}

public sealed record BindableTargetInfo(
    BindTargetKind Kind,
    string Selector,
    string Label,
    int ElementCount,
    string? SampleColorHex,
    bool HasClosedShapes,
    bool IsAlreadyBound);

public sealed class DynamicBindOptions
{
    public BindTargetKind TargetKind { get; set; } = BindTargetKind.AllShapes;
    public string? TargetSelector { get; set; }
    public DynamicBindMode Mode { get; set; } = DynamicBindMode.DirectBodyColor;
    public string? ParameterName { get; set; }
    public string? DefaultColorHex { get; set; }
    public ScadaTheme? Theme { get; set; }
    /// <summary>
    /// Optional custom status-to-color table (e.g., <see cref="StateColorMapRegistry.PlcBitmaskStatusWord"/> or user JSON).
    /// When set to a non-sequential map, <see cref="DynamicBindMode.StateColorFill"/> and
    /// <see cref="DynamicBindMode.StateColorStroke"/> generate <c>ParamProps.&lt;ParameterName&gt;</c> rules from this map.
    /// </summary>
    public StateColorMap? CustomStateMap { get; set; }
    public bool AddIsaStatusBadges { get; set; }
    public bool SanitizeFirst { get; set; } = true;
    public string? WidgetName { get; set; }
    public SvgHmiDtdVersion DtdVersion { get; set; } = SvgHmiDtdVersion.Svg14;
}

public sealed record DynamicBindResult(
    string BoundXml,
    int BoundElementCount,
    IReadOnlyList<string> ParametersAdded,
    IReadOnlyList<string> Notes,
    LintReport LintReport);

/// <summary>
/// 1-click dynamic color, equipment state, and fill-level binder for ANY external
/// <c>.svg</c>, <c>.svghmi</c>, <c>.dxf</c>, or <c>.dwg</c>-imported graphic.
/// Emits Siemens TIA Portal V20 <c>svghmi.xsd</c>-compliant dynamic widgets whose shapes
/// can be recolored directly inside WinCC Unified / RT Prof V20 / WinCC V8 or animated by State (0..5).
/// </summary>
public static partial class SvgDynamicBinder
{
    private static readonly HashSet<string> DrawableShapeNames = new(StringComparer.Ordinal)
    {
        "rect", "circle", "ellipse", "polygon", "polyline", "line", "path"
    };

    private static readonly HashSet<string> NonDrawableContainers = new(StringComparer.Ordinal)
    {
        "defs", "clipPath", "mask", "marker", "pattern", "filter", "linearGradient", "radialGradient", "symbol"
    };

    private static readonly HashSet<string> OverlayGroupIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "isa-status-badges", "equipment-label"
    };

    public static IReadOnlyList<BindableTargetInfo> InspectTargets(string xml)
    {
        var results = new List<BindableTargetInfo>();
        if (string.IsNullOrWhiteSpace(xml))
            return results;

        XDocument doc;
        try
        {
            // Inline <style> CSS rules in memory so Illustrator/Inkscape CSS-styled SVGs expose FillColor/StrokeColor targets
            string inspectXml = xml;
            if (xml.Contains("<style", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    inspectXml = SvgHmiSanitizer.Sanitize(xml, wrapAsWidget: false).SanitizedXml;
                }
                catch
                {
                    inspectXml = xml;
                }
            }
            doc = RtpuSvgSimulator.ParseXmlSafely(inspectXml);
        }
        catch
        {
            return results;
        }

        XElement? root = doc.Root;
        if (root is null)
            return results;

        List<XElement> allShapes = CollectDrawableShapes(root);
        if (allShapes.Count == 0)
            return results;

        bool anyClosed = allShapes.Any(IsClosedShape);
        bool anyBound = allShapes.Any(HasColorBinding);
        string? firstColor = allShapes
            .Select(s => ResolveEffectivePaintHex(s, "fill") ?? ResolveEffectivePaintHex(s, "stroke"))
            .FirstOrDefault(c => c is not null);

        results.Add(new BindableTargetInfo(
            BindTargetKind.AllShapes,
            "*",
            $"All Shapes ({allShapes.Count})",
            allShapes.Count,
            firstColor,
            anyClosed,
            anyBound));

        // 1. Layers / Groups with an id
        foreach (XElement g in root.Descendants().Where(e => e.Name.LocalName == "g" && !IsInsideNonDrawable(e)))
        {
            string? id = g.Attribute("id")?.Value;
            if (string.IsNullOrWhiteSpace(id) || OverlayGroupIds.Contains(id))
                continue;
            if (IsInsideOverlay(g))
                continue;

            List<XElement> shapes = CollectDrawableShapes(g);
            if (shapes.Count == 0)
                continue;

            string? sample = shapes
                .Select(s => ResolveEffectivePaintHex(s, "fill") ?? ResolveEffectivePaintHex(s, "stroke"))
                .FirstOrDefault(c => c is not null);
            string labelPrefix = id.StartsWith("layer-", StringComparison.OrdinalIgnoreCase) ? "Layer" : "Group";
            results.Add(new BindableTargetInfo(
                BindTargetKind.LayerOrGroup,
                id,
                $"{labelPrefix}: {id} ({shapes.Count})",
                shapes.Count,
                sample,
                shapes.Any(IsClosedShape),
                shapes.Any(HasColorBinding)));
        }

        // 2. Distinct Fill Colors
        var fillGroups = new Dictionary<string, List<XElement>>(StringComparer.OrdinalIgnoreCase);
        var strokeGroups = new Dictionary<string, List<XElement>>(StringComparer.OrdinalIgnoreCase);

        foreach (XElement shape in allShapes)
        {
            string? fillHex = ResolveEffectivePaintHex(shape, "fill");
            if (fillHex is not null)
            {
                if (!fillGroups.TryGetValue(fillHex, out var list))
                {
                    list = [];
                    fillGroups[fillHex] = list;
                }
                list.Add(shape);
            }

            string? strokeHex = ResolveEffectivePaintHex(shape, "stroke");
            if (strokeHex is not null)
            {
                if (!strokeGroups.TryGetValue(strokeHex, out var list))
                {
                    list = [];
                    strokeGroups[strokeHex] = list;
                }
                list.Add(shape);
            }
        }

        foreach (var kv in fillGroups.OrderByDescending(k => k.Value.Count).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            results.Add(new BindableTargetInfo(
                BindTargetKind.FillColor,
                kv.Key,
                $"Fill Color {kv.Key} ({kv.Value.Count})",
                kv.Value.Count,
                kv.Key,
                kv.Value.Any(IsClosedShape),
                kv.Value.Any(HasColorBinding)));
        }

        foreach (var kv in strokeGroups.OrderByDescending(k => k.Value.Count).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            results.Add(new BindableTargetInfo(
                BindTargetKind.StrokeColor,
                kv.Key,
                $"Stroke Color {kv.Key} ({kv.Value.Count})",
                kv.Value.Count,
                kv.Key,
                kv.Value.Any(IsClosedShape),
                kv.Value.Any(HasColorBinding)));
        }

        // 3. Individual named closed shapes (useful for FillLevelClip or targeted recolor)
        foreach (XElement shape in allShapes)
        {
            string? id = shape.Attribute("id")?.Value;
            if (string.IsNullOrWhiteSpace(id) || id.StartsWith("fill-level-", StringComparison.OrdinalIgnoreCase))
                continue;

            string? sample = ResolveEffectivePaintHex(shape, "fill") ?? ResolveEffectivePaintHex(shape, "stroke");
            results.Add(new BindableTargetInfo(
                BindTargetKind.ElementId,
                id,
                $"Shape #{id} <{shape.Name.LocalName}>",
                1,
                sample,
                IsClosedShape(shape),
                HasColorBinding(shape)));
        }

        return results;
    }

    public static DynamicBindResult ApplyBinding(string xml, DynamicBindOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(xml))
            throw new ArgumentException("Input SVG/SVGHMI XML is empty.", nameof(xml));

        ScadaTheme theme = options.Theme ?? ScadaThemeRegistry.Isa101;
        string workingXml = xml;
        if (options.SanitizeFirst)
        {
            SanitizeResult sanitized = SvgHmiSanitizer.Sanitize(
                xml,
                wrapAsWidget: true,
                widgetName: options.WidgetName ?? "DynamicSymbol",
                dtdVersion: options.DtdVersion);
            workingXml = sanitized.SanitizedXml;
        }

        XDocument doc = RtpuSvgSimulator.ParseXmlSafely(workingXml);
        XElement root = doc.Root ?? throw new InvalidDataException("SVG document has no root element.");

        EnsureWidgetStructure(doc, root, options.WidgetName ?? "DynamicSymbol", options.DtdVersion);
        XElement selfEl = root.Element(SvgHmiNamespaces.Hmi + "self")!;
        XElement defsEl = EnsureDefsElement(root, selfEl);

        List<XElement> matched = ResolveTargetElements(root, options.TargetKind, options.TargetSelector);
        var paramsAdded = new List<string>();
        var notes = new List<string>();
        int boundCount = 0;

        switch (options.Mode)
        {
            case DynamicBindMode.DirectBodyColor:
            {
                List<XElement> fillTargets = SelectFillableTargets(matched, notes);
                if (fillTargets.Count == 0)
                    break;

                string paramName = SanitizeParamName(options.ParameterName, "BodyColor");
                string defaultHex = ResolveDefaultColorHex(options.DefaultColorHex, fillTargets, "fill", theme.StoppedFill);
                HmiColor defaultColor = HmiColor.Parse(defaultHex);

                RemoveUnusedAutoBasicColor(root, selfEl, paramName);
                UpsertParamDef(selfEl, paramName, "HmiColor", defaultColor.ToHmiHex(), paramsAdded);

                string expr = $"{{{{ Converter.RGBA(ParamProps.{paramName}) }}}}";
                foreach (XElement el in fillTargets)
                {
                    RemoveStyleProperty(el, "fill");
                    el.SetAttributeValue("fill", defaultColor.ToHexRgb());
                    el.SetAttributeValue(SvgHmiNamespaces.HmiBind + "fill", expr);
                    boundCount++;
                }
                notes.Add($"Bound {boundCount} element(s) to ParamProps.{paramName} (HmiColor, default {defaultColor.ToHexRgb()}).");
                break;
            }

            case DynamicBindMode.DirectStrokeColor:
            {
                if (matched.Count == 0)
                {
                    notes.Add("No drawable shapes matched the selected target for DirectStrokeColor.");
                    break;
                }

                string paramName = SanitizeParamName(options.ParameterName, "StrokeColor");
                string defaultHex = ResolveDefaultColorHex(options.DefaultColorHex, matched, "stroke", theme.BodyStroke);
                HmiColor defaultColor = HmiColor.Parse(defaultHex);

                RemoveUnusedAutoBasicColor(root, selfEl, paramName);
                UpsertParamDef(selfEl, paramName, "HmiColor", defaultColor.ToHmiHex(), paramsAdded);

                string expr = $"{{{{ Converter.RGBA(ParamProps.{paramName}) }}}}";
                foreach (XElement el in matched)
                {
                    RemoveStyleProperty(el, "stroke");
                    el.SetAttributeValue("stroke", defaultColor.ToHexRgb());
                    el.SetAttributeValue(SvgHmiNamespaces.HmiBind + "stroke", expr);
                    EnsureVisibleStrokeWidth(el);
                    boundCount++;
                }
                notes.Add($"Bound {boundCount} element(s) stroke to ParamProps.{paramName} (HmiColor, default {defaultColor.ToHexRgb()}).");
                break;
            }

            case DynamicBindMode.StateColorFill:
            {
                List<XElement> fillTargets = SelectFillableTargets(matched, notes);
                if (fillTargets.Count == 0)
                    break;

                StateColorMap? customMap = options.CustomStateMap is { IsStandardSequential: false, Rules.Count: > 0 } cm ? cm : null;
                string fallbackFillHex;
                string stateParamName;

                if (customMap is not null)
                {
                    stateParamName = EnsureCustomStateMapParametersAndLocals(selfEl, defsEl, customMap, options.ParameterName, paramsAdded);
                    RemoveUnusedAutoBasicColor(root, selfEl, stateParamName);
                    fallbackFillHex = customMap.GetDefaultRule().NormalizedFillHex;
                }
                else
                {
                    stateParamName = "State";
                    RemoveUnusedAutoBasicColor(root, selfEl, stateParamName);
                    EnsureStateParametersAndLocals(selfEl, defsEl, theme, paramsAdded);
                    fallbackFillHex = theme.StoppedFill;
                }

                const string expr = "{{ LocalProps.StateColorCss }}";
                foreach (XElement el in fillTargets)
                {
                    RemoveStyleProperty(el, "fill");
                    el.SetAttributeValue("fill", fallbackFillHex);
                    el.SetAttributeValue(SvgHmiNamespaces.HmiBind + "fill", expr);
                    boundCount++;
                }

                if (options.AddIsaStatusBadges)
                {
                    if (customMap is not null)
                    {
                        if (UpsertCustomMapStatusBadges(root, customMap, stateParamName, theme))
                            notes.Add($"Injected upright ISA-101 status badges bound to ParamProps.{stateParamName}.");
                    }
                    else
                    {
                        UpsertIsaStatusBadges(root, theme);
                        notes.Add("Injected upright ISA-101 redundant status badges (Fault/Warning/Manual/Bypass) scaled to viewBox.");
                    }
                }

                notes.Add(customMap is not null
                    ? $"Bound {boundCount} element(s) fill to custom state map '{customMap.Name}' (ParamProps.{stateParamName}, {customMap.Rules.Count} rules, {customMap.GetDistinctColorGroups().Count} distinct colors)."
                    : $"Bound {boundCount} element(s) fill to 6-state equipment State (0..5) using theme '{theme.Name}'.");
                break;
            }

            case DynamicBindMode.StateColorStroke:
            {
                if (matched.Count == 0)
                {
                    notes.Add("No drawable shapes matched the selected target for StateColorStroke.");
                    break;
                }

                StateColorMap? customMap = options.CustomStateMap is { IsStandardSequential: false, Rules.Count: > 0 } cm ? cm : null;
                string fallbackStrokeHex;
                string stateParamName;

                if (customMap is not null)
                {
                    stateParamName = EnsureCustomStateMapParametersAndLocals(selfEl, defsEl, customMap, options.ParameterName, paramsAdded);
                    RemoveUnusedAutoBasicColor(root, selfEl, stateParamName);
                    fallbackStrokeHex = customMap.GetDefaultRule().NormalizedFillHex;
                }
                else
                {
                    stateParamName = "State";
                    RemoveUnusedAutoBasicColor(root, selfEl, stateParamName);
                    EnsureStateParametersAndLocals(selfEl, defsEl, theme, paramsAdded);
                    fallbackStrokeHex = theme.StoppedFill;
                }

                const string expr = "{{ LocalProps.StateColorCss }}";
                foreach (XElement el in matched)
                {
                    RemoveStyleProperty(el, "stroke");
                    el.SetAttributeValue("stroke", fallbackStrokeHex);
                    el.SetAttributeValue(SvgHmiNamespaces.HmiBind + "stroke", expr);
                    EnsureVisibleStrokeWidth(el);
                    boundCount++;
                }

                if (options.AddIsaStatusBadges)
                {
                    if (customMap is not null)
                    {
                        if (UpsertCustomMapStatusBadges(root, customMap, stateParamName, theme))
                            notes.Add($"Injected upright ISA-101 status badges bound to ParamProps.{stateParamName}.");
                    }
                    else
                    {
                        UpsertIsaStatusBadges(root, theme);
                        notes.Add("Injected upright ISA-101 redundant status badges (Fault/Warning/Manual/Bypass) scaled to viewBox.");
                    }
                }

                notes.Add(customMap is not null
                    ? $"Bound {boundCount} element(s) stroke to custom state map '{customMap.Name}' (ParamProps.{stateParamName}, {customMap.Rules.Count} rules, {customMap.GetDistinctColorGroups().Count} distinct colors)."
                    : $"Bound {boundCount} element(s) stroke to 6-state equipment State (0..5) using theme '{theme.Name}'.");
                break;
            }

            case DynamicBindMode.FillLevelClip:
            {
                List<XElement> closedTargets = matched.Where(IsClosedShape).ToList();
                if (closedTargets.Count == 0)
                {
                    notes.Add("No closed container shapes matched for FillLevelClip; select a closed rect, circle, ellipse, polygon, or closed path.");
                    break;
                }

                string clipKey = BuildSafeSuffix(options.TargetSelector ?? "container");
                string clipId = $"clip-fill-{clipKey}";
                string rectId = $"fill-level-{clipKey}";

                var clipPathEl = new XElement(SvgHmiNamespaces.Svg + "clipPath", new XAttribute("id", clipId));
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

                foreach (XElement shape in closedTargets)
                {
                    AffineMatrix2D worldMatrix = ComputeWorldTransform(root, shape);
                    if (!TryComputeTransformedBounds(shape, worldMatrix, out double sx1, out double sy1, out double sx2, out double sy2))
                        continue;

                    minX = Math.Min(minX, sx1);
                    minY = Math.Min(minY, sy1);
                    maxX = Math.Max(maxX, sx2);
                    maxY = Math.Max(maxY, sy2);

                    XElement clone = CloneGeometryForClipPath(shape, worldMatrix);
                    clipPathEl.Add(clone);
                    boundCount++;
                }

                if (boundCount > 0 && maxX > minX && maxY > minY)
                {
                    RemoveUnusedAutoBasicColor(root, selfEl, "FillLevel");
                    UpsertParamDef(selfEl, "FillLevel", "number", "60", paramsAdded);
                    HmiColor matColor = HmiColor.TryParse(options.DefaultColorHex, out HmiColor customMat)
                        ? customMat
                        : HmiColor.Parse(theme.MaterialFill);
                    UpsertParamDef(selfEl, "MaterialColor", "HmiColor", matColor.ToHmiHex(), paramsAdded);
                    UpsertLocalDef(defsEl, "MaterialFillCss", "string", "{{ Converter.RGBA(ParamProps.MaterialColor) }}");

                    // Idempotent replacement of prior clipPath and fill rect for same target
                    defsEl.Elements(SvgHmiNamespaces.Svg + "clipPath")
                        .Where(cp => string.Equals(cp.Attribute("id")?.Value, clipId, StringComparison.Ordinal))
                        .Remove();
                    root.Descendants(SvgHmiNamespaces.Svg + "rect")
                        .Where(r => string.Equals(r.Attribute("id")?.Value, rectId, StringComparison.Ordinal))
                        .Remove();

                    defsEl.Add(clipPathEl);

                    double width = maxX - minX;
                    double height = maxY - minY;
                    string topStr = Fmt(minY);
                    string hStr = Fmt(height);

                    var fillRect = new XElement(SvgHmiNamespaces.Svg + "rect",
                        new XAttribute("id", rectId),
                        new XAttribute("x", Fmt(minX)),
                        new XAttribute("y", Fmt(minY + height * 0.4)),
                        new XAttribute("width", Fmt(width)),
                        new XAttribute("height", Fmt(height * 0.6)),
                        new XAttribute("fill", matColor.ToHexRgb()),
                        new XAttribute("fill-opacity", "0.85"),
                        new XAttribute("clip-path", $"url(#{clipId})"),
                        new XAttribute(SvgHmiNamespaces.HmiBind + "fill", "{{ LocalProps.MaterialFillCss }}"),
                        new XAttribute(SvgHmiNamespaces.HmiBind + "y", $"{{{{ {topStr} + ({hStr} * (1 - Converter.Bounds(ParamProps.FillLevel, 0, 100) / 100)) }}}}"),
                        new XAttribute(SvgHmiNamespaces.HmiBind + "height", $"{{{{ {hStr} * (Converter.Bounds(ParamProps.FillLevel, 0, 100) / 100) }}}}"));

                    // Insert before isa-status-badges if present so badges always render on top
                    XElement? badgesEl = root.Elements(SvgHmiNamespaces.Svg + "g")
                        .FirstOrDefault(g => string.Equals(g.Attribute("id")?.Value, "isa-status-badges", StringComparison.OrdinalIgnoreCase));
                    if (badgesEl is not null)
                        badgesEl.AddBeforeSelf(fillRect);
                    else
                        root.Add(fillRect);

                    notes.Add($"Created FillLevel (0..100%) clip mask '{clipId}' covering {boundCount} closed shape(s) ({Fmt(width)}x{Fmt(height)}).");
                }
                else
                {
                    boundCount = 0;
                    notes.Add("Could not compute a non-empty bounding box for matched closed shapes.");
                }
                break;
            }
        }

        // Remove empty <defs> if unused
        if (!defsEl.HasElements)
            defsEl.Remove();

        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.Append(doc.ToString(SaveOptions.None));
        string boundXml = sb.ToString();

        LintReport lintReport = SvgHmiLinter.Lint(boundXml, requireWidgetHeader: true);
        return new DynamicBindResult(boundXml, boundCount, paramsAdded, notes, lintReport);
    }

    private static List<XElement> SelectFillableTargets(List<XElement> matched, List<string> notes)
    {
        var fillable = matched
            .Where(el => el.Name.LocalName != "line" &&
                         (IsClosedShape(el) || ResolveEffectivePaintHex(el, "fill") is not null))
            .ToList();

        if (fillable.Count > 0)
            return fillable;

        if (matched.Count == 0)
        {
            notes.Add("No shapes matched the selected target.");
            return [];
        }

        notes.Add("Target contains only open wireframe lines/paths with no closed interior area; use DirectStrokeColor or StateColorStroke instead.");
        return [];
    }

    private static List<XElement> ResolveTargetElements(XElement root, BindTargetKind kind, string? selector)
    {
        List<XElement> allShapes = CollectDrawableShapes(root);
        switch (kind)
        {
            case BindTargetKind.AllShapes:
                return allShapes;

            case BindTargetKind.LayerOrGroup:
            {
                if (string.IsNullOrWhiteSpace(selector))
                    return [];
                XElement? grp = root.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "g" &&
                                         string.Equals(e.Attribute("id")?.Value, selector, StringComparison.OrdinalIgnoreCase));
                return grp is null ? [] : CollectDrawableShapes(grp);
            }

            case BindTargetKind.ElementId:
            {
                if (string.IsNullOrWhiteSpace(selector))
                    return [];
                XElement? el = root.Descendants()
                    .FirstOrDefault(e => string.Equals(e.Attribute("id")?.Value, selector, StringComparison.OrdinalIgnoreCase));
                if (el is null) return [];
                return DrawableShapeNames.Contains(el.Name.LocalName)
                    ? [el]
                    : CollectDrawableShapes(el);
            }

            case BindTargetKind.FillColor:
            {
                if (!HmiColor.TryParse(selector, out HmiColor want))
                    return [];
                string wantHex = want.ToHexRgb();
                return allShapes
                    .Where(s => string.Equals(ResolveEffectivePaintHex(s, "fill"), wantHex, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            case BindTargetKind.StrokeColor:
            {
                if (!HmiColor.TryParse(selector, out HmiColor want))
                    return [];
                string wantHex = want.ToHexRgb();
                return allShapes
                    .Where(s => string.Equals(ResolveEffectivePaintHex(s, "stroke"), wantHex, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            default:
                return [];
        }
    }

    private static List<XElement> CollectDrawableShapes(XElement container)
    {
        var list = new List<XElement>();
        foreach (XElement el in container.Descendants())
        {
            if (!DrawableShapeNames.Contains(el.Name.LocalName))
                continue;
            if (IsInsideNonDrawable(el) || IsInsideOverlay(el))
                continue;
            if (StartsWithFillLevelId(el.Attribute("id")?.Value))
                continue;
            list.Add(el);
        }
        return list;
    }

    private static bool StartsWithFillLevelId(string? id) =>
        !string.IsNullOrEmpty(id) && id.StartsWith("fill-level-", StringComparison.OrdinalIgnoreCase);

    private static bool IsInsideNonDrawable(XElement el)
    {
        XElement? cur = el.Parent;
        while (cur is not null)
        {
            if (NonDrawableContainers.Contains(cur.Name.LocalName))
                return true;
            cur = cur.Parent;
        }
        return false;
    }

    private static bool IsInsideOverlay(XElement el)
    {
        XElement? cur = el;
        while (cur is not null)
        {
            string? id = cur.Attribute("id")?.Value;
            if (!string.IsNullOrEmpty(id) && OverlayGroupIds.Contains(id))
                return true;
            cur = cur.Parent;
        }
        return false;
    }

    private static bool HasColorBinding(XElement el) =>
        el.Attribute(SvgHmiNamespaces.HmiBind + "fill") is not null ||
        el.Attribute(SvgHmiNamespaces.HmiBind + "stroke") is not null;

    private static bool IsClosedShape(XElement el)
    {
        switch (el.Name.LocalName)
        {
            case "rect":
            case "circle":
            case "ellipse":
            case "polygon":
                return true;
            case "path":
            {
                string? d = el.Attribute("d")?.Value;
                if (string.IsNullOrWhiteSpace(d)) return false;
                if (d.IndexOf('Z') >= 0 || d.IndexOf('z') >= 0) return true;
                List<PathSegment> segs = SvgPathParser.Parse(d);
                if (segs.Count >= 3 && segs[0].Kind == PathSegmentKind.MoveTo)
                {
                    PathSegment last = segs[^1];
                    if (last.Kind == PathSegmentKind.Close) return true;
                    double dx = last.X - segs[0].X;
                    double dy = last.Y - segs[0].Y;
                    return dx * dx + dy * dy < 1e-4;
                }
                return false;
            }
            case "polyline":
            {
                double[] nums = AffineMatrix2D.ParseNumberList(el.Attribute("points")?.Value ?? string.Empty);
                if (nums.Length < 6) return false;
                double dx = nums[^2] - nums[0];
                double dy = nums[^1] - nums[1];
                return dx * dx + dy * dy < 1e-4;
            }
            default:
                return false;
        }
    }

    private static string? ResolveEffectivePaintHex(XElement el, string prop)
    {
        XElement? cur = el;
        while (cur is not null)
        {
            string? raw = GetStyleProperty(cur, prop) ?? cur.Attribute(prop)?.Value;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string trimmed = raw.Trim();
                if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("transparent", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                if (HmiColor.TryParse(trimmed, out HmiColor c) && c.A > 0)
                    return c.ToHexRgb();
                return null;
            }
            cur = cur.Parent;
        }
        return null;
    }

    private static string ResolveDefaultColorHex(string? explicitHex, List<XElement> matched, string prop, string fallbackHex)
    {
        if (!string.IsNullOrWhiteSpace(explicitHex) && HmiColor.TryParse(explicitHex, out HmiColor exp))
            return exp.ToHexRgb();

        string? sample = matched.Select(m => ResolveEffectivePaintHex(m, prop)).FirstOrDefault(c => c is not null);
        return sample ?? fallbackHex;
    }

    private static void EnsureWidgetStructure(XDocument doc, XElement root, string widgetName, SvgHmiDtdVersion dtdVersion)
    {
        if (doc.DocumentType is null)
        {
            doc.AddFirst(new XDocumentType("svg", SvgHmiNamespaces.PublicId, SvgHmiNamespaces.GetSystemDtdUrl(dtdVersion), null));
        }

        EnsureXmlns(root, "xlink", SvgHmiNamespaces.Xlink.NamespaceName);
        EnsureXmlns(root, "hmi", SvgHmiNamespaces.Hmi.NamespaceName);
        EnsureXmlns(root, "hmi-bind", SvgHmiNamespaces.HmiBind.NamespaceName);
        EnsureXmlns(root, "hmi-event", SvgHmiNamespaces.HmiEvent.NamespaceName);
        EnsureXmlns(root, "hmi-element", SvgHmiNamespaces.HmiElement.NamespaceName);
        EnsureXmlns(root, "hmi-feature", SvgHmiNamespaces.HmiFeature.NamespaceName);
        EnsureXmlns(root, "hmi-flex", SvgHmiNamespaces.HmiFlex.NamespaceName);

        XAttribute? parAttr = root.Attribute("preserveAspectRatio");
        if (parAttr is null)
        {
            root.SetAttributeValue("preserveAspectRatio", "xMidYMid");
        }
        else if (!SvgHmiNamespaces.AllowedPreserveAspectRatioValues.Contains(parAttr.Value.Trim()))
        {
            string firstTok = parAttr.Value.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "xMidYMid";
            parAttr.Value = SvgHmiNamespaces.AllowedPreserveAspectRatioValues.Contains(firstTok) ? firstTok : "xMidYMid";
        }

        if (root.Element(SvgHmiNamespaces.Hmi + "self") is null)
        {
            string safeName = NonIdCharsRegex().Replace(widgetName, "_");
            XElement selfEl = new(SvgHmiNamespaces.Hmi + "self",
                new XAttribute("type", "widget"),
                new XAttribute("displayName", widgetName),
                new XAttribute("name", string.IsNullOrWhiteSpace(safeName) ? "DynamicSymbol" : safeName),
                new XAttribute("version", "1.0.0"),
                new XAttribute("performanceClass", "l"));
            root.AddFirst(selfEl);
        }
    }

    private static XElement EnsureDefsElement(XElement root, XElement selfEl)
    {
        XElement? defs = root.Element(SvgHmiNamespaces.Svg + "defs") ?? root.Element("defs");
        if (defs is not null)
            return defs;

        defs = new XElement(SvgHmiNamespaces.Svg + "defs");
        selfEl.AddAfterSelf(defs);
        return defs;
    }

    private static void RemoveUnusedAutoBasicColor(XElement root, XElement selfEl, string newParamName)
    {
        if (string.Equals(newParamName, "BasicColor", StringComparison.Ordinal))
            return;

        XElement? basicParam = selfEl.Elements(SvgHmiNamespaces.Hmi + "paramDef")
            .FirstOrDefault(p => string.Equals(p.Attribute("name")?.Value, "BasicColor", StringComparison.Ordinal));
        if (basicParam is null)
            return;

        bool referenced = root.DescendantsAndSelf()
            .Where(e => e != basicParam)
            .SelectMany(e => e.Attributes())
            .Any(a => a.Value.Contains("BasicColor", StringComparison.Ordinal));
        if (!referenced)
            basicParam.Remove();
    }

    private static void EnsureStateParametersAndLocals(XElement selfEl, XElement defsEl, ScadaTheme theme, List<string> paramsAdded)
    {
        UpsertParamDef(selfEl, "State", "number", "0", paramsAdded);
        UpsertParamDef(selfEl, "StoppedColor", "HmiColor", HmiColor.Parse(theme.StoppedFill).ToHmiHex(), paramsAdded);
        UpsertParamDef(selfEl, "RunningColor", "HmiColor", HmiColor.Parse(theme.RunningFill).ToHmiHex(), paramsAdded);
        UpsertParamDef(selfEl, "FaultColor", "HmiColor", HmiColor.Parse(theme.FaultFill).ToHmiHex(), paramsAdded);
        UpsertParamDef(selfEl, "WarningColor", "HmiColor", HmiColor.Parse(theme.WarningFill).ToHmiHex(), paramsAdded);
        UpsertParamDef(selfEl, "ManualColor", "HmiColor", HmiColor.Parse(theme.ManualFill).ToHmiHex(), paramsAdded);
        UpsertParamDef(selfEl, "BypassColor", "HmiColor", HmiColor.Parse(theme.BypassFill).ToHmiHex(), paramsAdded);

        UpsertLocalDef(
            defsEl,
            "StateColor",
            "HmiColor",
            "{{ eq(ParamProps.State, 1) ? ParamProps.RunningColor : (eq(ParamProps.State, 2) ? ParamProps.FaultColor : (eq(ParamProps.State, 3) ? ParamProps.WarningColor : (eq(ParamProps.State, 4) ? ParamProps.ManualColor : (eq(ParamProps.State, 5) ? ParamProps.BypassColor : ParamProps.StoppedColor)))) }}");

        UpsertLocalDef(
            defsEl,
            "StateColorCss",
            "string",
            "{{ Converter.RGBA(LocalProps.StateColor) }}");
    }

    private static string EnsureCustomStateMapParametersAndLocals(
        XElement selfEl,
        XElement defsEl,
        StateColorMap map,
        string? paramNameOverride,
        List<string> paramsAdded)
    {
        string stateParamName = SanitizeParamName(
            !string.IsNullOrWhiteSpace(paramNameOverride) ? paramNameOverride : map.ParameterName,
            "Status");
        StateColorRule defaultRule = map.GetDefaultRule();

        UpsertParamDef(selfEl, stateParamName, "number", defaultRule.Value.ToString(CultureInfo.InvariantCulture), paramsAdded);

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { stateParamName };
        var colorParamByHex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (colorHex, repRule, _) in map.GetDistinctColorGroups())
        {
            string colorParamName = BuildColorParamName(repRule, usedNames);
            colorParamByHex[colorHex] = colorParamName;
            UpsertParamDef(selfEl, colorParamName, "HmiColor", HmiColor.Parse(colorHex).ToHmiHex(), paramsAdded);
        }

        string defaultColorParam = colorParamByHex[defaultRule.NormalizedFillHex];
        List<StateColorRule> nonDefaultRules = map.Rules
            .Where(r => r.Value != defaultRule.Value)
            .ToList();

        string expr = $"ParamProps.{defaultColorParam}";
        for (int i = nonDefaultRules.Count - 1; i >= 0; i--)
        {
            StateColorRule r = nonDefaultRules[i];
            string cp = colorParamByHex[r.NormalizedFillHex];
            string wrappedFallback = i == nonDefaultRules.Count - 1 ? expr : $"({expr})";
            expr = $"eq(ParamProps.{stateParamName}, {r.Value.ToString(CultureInfo.InvariantCulture)}) ? ParamProps.{cp} : {wrappedFallback}";
        }

        UpsertLocalDef(defsEl, "StateColor", "HmiColor", $"{{{{ {expr} }}}}");
        UpsertLocalDef(defsEl, "StateColorCss", "string", "{{ Converter.RGBA(LocalProps.StateColor) }}");
        return stateParamName;
    }

    private static string BuildColorParamName(StateColorRule rule, HashSet<string> usedNames)
    {
        string source = !string.IsNullOrWhiteSpace(rule.Name) ? rule.Name : rule.ShortCode;
        var sb = new StringBuilder();
        bool capNext = true;
        foreach (char c in source)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(capNext ? char.ToUpperInvariant(c) : c);
                capNext = false;
            }
            else
            {
                capNext = true;
            }
        }

        string baseName = sb.ToString();
        if (string.IsNullOrEmpty(baseName) || char.IsDigit(baseName[0]))
            baseName = $"State{rule.Value.ToString(CultureInfo.InvariantCulture)}";

        if (!baseName.EndsWith("Color", StringComparison.OrdinalIgnoreCase))
            baseName += "Color";

        string candidate = baseName;
        int suffix = 2;
        while (!usedNames.Add(candidate))
            candidate = $"{baseName}{suffix++}";
        return candidate;
    }

    private static bool UpsertCustomMapStatusBadges(XElement root, StateColorMap map, string stateParamName, ScadaTheme theme)
    {
        root.Elements(SvgHmiNamespaces.Svg + "g")
            .Where(g => string.Equals(g.Attribute("id")?.Value, "isa-status-badges", StringComparison.OrdinalIgnoreCase))
            .Remove();

        List<int> faultValues = map.Rules
            .Where(r => r.Flashes || r.Name.Contains("Fault", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Value)
            .Distinct()
            .ToList();
        List<int> warningValues = map.Rules
            .Where(r => r.Name.Contains("Warning", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Value)
            .Distinct()
            .ToList();
        List<int> manualValues = map.Rules
            .Where(r => r.Name.Contains("Manual", StringComparison.OrdinalIgnoreCase) && !faultValues.Contains(r.Value))
            .Select(r => r.Value)
            .Distinct()
            .ToList();
        List<int> bypassValues = map.Rules
            .Where(r => r.Name.Contains("Bypass", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Value)
            .Distinct()
            .ToList();

        if (faultValues.Count == 0 && warningValues.Count == 0 && manualValues.Count == 0 && bypassValues.Count == 0)
            return false;

        var (vbX, vbY, vbW, vbH) = ParseViewBox(root);
        double minDim = Math.Min(vbW, vbH);
        double badgeSize = Math.Clamp(minDim * 0.19, 10.0, minDim * 0.28);
        double scale = badgeSize / 24.0;
        double tx = vbX + vbW - badgeSize - Math.Max(2.0, minDim * 0.03);
        double ty = vbY + Math.Max(2.0, minDim * 0.03);

        var badges = new XElement(SvgHmiNamespaces.Svg + "g",
            new XAttribute("id", "isa-status-badges"),
            new XAttribute("transform", $"translate({Fmt(tx)},{Fmt(ty)}) scale({Fmt(scale)})"));

        if (faultValues.Count > 0)
        {
            badges.Add(new XElement(SvgHmiNamespaces.Svg + "g",
                new XAttribute("id", "badge-fault"),
                new XAttribute("display", "none"),
                new XAttribute(SvgHmiNamespaces.HmiBind + "display", BuildAnyEqualsDisplayExpr(stateParamName, faultValues)),
                new XElement(SvgHmiNamespaces.Svg + "polygon",
                    new XAttribute("points", "12,0 24,12 12,24 0,12"),
                    new XAttribute("fill", theme.FaultFill),
                    new XAttribute("stroke", "#FFFFFF"),
                    new XAttribute("stroke-width", "1.6"),
                    new XAttribute("stroke-linejoin", "round")),
                new XElement(SvgHmiNamespaces.Svg + "text",
                    new XAttribute("x", "12"),
                    new XAttribute("y", "12.5"),
                    new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                    new XAttribute("font-size", "13"),
                    new XAttribute("font-weight", "bold"),
                    new XAttribute("text-anchor", "middle"),
                    new XAttribute("dominant-baseline", "central"),
                    new XAttribute("fill", theme.BadgeTextColor),
                    "!")));
        }

        if (warningValues.Count > 0)
        {
            badges.Add(new XElement(SvgHmiNamespaces.Svg + "g",
                new XAttribute("id", "badge-warning"),
                new XAttribute("display", "none"),
                new XAttribute(SvgHmiNamespaces.HmiBind + "display", BuildAnyEqualsDisplayExpr(stateParamName, warningValues)),
                new XElement(SvgHmiNamespaces.Svg + "polygon",
                    new XAttribute("points", "12,1 24,23 0,23"),
                    new XAttribute("fill", theme.WarningFill),
                    new XAttribute("stroke", "#1E252D"),
                    new XAttribute("stroke-width", "1.5"),
                    new XAttribute("stroke-linejoin", "round")),
                new XElement(SvgHmiNamespaces.Svg + "text",
                    new XAttribute("x", "12"),
                    new XAttribute("y", "16"),
                    new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                    new XAttribute("font-size", "12"),
                    new XAttribute("font-weight", "bold"),
                    new XAttribute("text-anchor", "middle"),
                    new XAttribute("dominant-baseline", "central"),
                    new XAttribute("fill", "#1A1E24"),
                    "!")));
        }

        if (manualValues.Count > 0)
        {
            badges.Add(new XElement(SvgHmiNamespaces.Svg + "g",
                new XAttribute("id", "badge-manual"),
                new XAttribute("display", "none"),
                new XAttribute(SvgHmiNamespaces.HmiBind + "display", BuildAnyEqualsDisplayExpr(stateParamName, manualValues)),
                new XElement(SvgHmiNamespaces.Svg + "rect",
                    new XAttribute("x", "1"),
                    new XAttribute("y", "1"),
                    new XAttribute("width", "22"),
                    new XAttribute("height", "22"),
                    new XAttribute("rx", "3"),
                    new XAttribute("ry", "3"),
                    new XAttribute("fill", theme.ManualFill),
                    new XAttribute("stroke", "#FFFFFF"),
                    new XAttribute("stroke-width", "1.5")),
                new XElement(SvgHmiNamespaces.Svg + "text",
                    new XAttribute("x", "12"),
                    new XAttribute("y", "12.5"),
                    new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                    new XAttribute("font-size", "12"),
                    new XAttribute("font-weight", "bold"),
                    new XAttribute("text-anchor", "middle"),
                    new XAttribute("dominant-baseline", "central"),
                    new XAttribute("fill", theme.BadgeTextColor),
                    "M")));
        }

        if (bypassValues.Count > 0)
        {
            badges.Add(new XElement(SvgHmiNamespaces.Svg + "g",
                new XAttribute("id", "badge-bypass"),
                new XAttribute("display", "none"),
                new XAttribute(SvgHmiNamespaces.HmiBind + "display", BuildAnyEqualsDisplayExpr(stateParamName, bypassValues)),
                new XElement(SvgHmiNamespaces.Svg + "polygon",
                    new XAttribute("points", "6,1 18,1 24,12 18,23 6,23 0,12"),
                    new XAttribute("fill", theme.BypassFill),
                    new XAttribute("stroke", "#FFFFFF"),
                    new XAttribute("stroke-width", "1.5"),
                    new XAttribute("stroke-linejoin", "round")),
                new XElement(SvgHmiNamespaces.Svg + "text",
                    new XAttribute("x", "12"),
                    new XAttribute("y", "12.5"),
                    new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                    new XAttribute("font-size", "12"),
                    new XAttribute("font-weight", "bold"),
                    new XAttribute("text-anchor", "middle"),
                    new XAttribute("dominant-baseline", "central"),
                    new XAttribute("fill", theme.BadgeTextColor),
                    "B")));
        }

        root.Add(badges);
        return true;
    }

    private static string BuildAnyEqualsDisplayExpr(string paramName, IReadOnlyList<int> values)
    {
        string expr = "'none'";
        for (int i = values.Count - 1; i >= 0; i--)
        {
            string fallback = i == values.Count - 1 ? expr : $"({expr})";
            expr = $"eq(ParamProps.{paramName}, {values[i].ToString(CultureInfo.InvariantCulture)}) ? 'inline' : {fallback}";
        }
        return $"{{{{ {expr} }}}}";
    }

    private static void UpsertParamDef(XElement selfEl, string name, string type, string defaultValue, List<string> added)
    {
        XElement? existing = selfEl.Elements(SvgHmiNamespaces.Hmi + "paramDef")
            .FirstOrDefault(p => string.Equals(p.Attribute("name")?.Value, name, StringComparison.Ordinal));

        if (existing is not null)
        {
            existing.SetAttributeValue("type", type);
            existing.SetAttributeValue("default", defaultValue);
            return;
        }

        selfEl.Add(new XElement(SvgHmiNamespaces.Hmi + "paramDef",
            new XAttribute("name", name),
            new XAttribute("type", type),
            new XAttribute("default", defaultValue)));
        added.Add(name);
    }

    private static void UpsertLocalDef(XElement defsEl, string name, string type, string expression)
    {
        XElement? existing = defsEl.Elements(SvgHmiNamespaces.Hmi + "localDef")
            .FirstOrDefault(l => string.Equals(l.Attribute("name")?.Value, name, StringComparison.Ordinal));

        if (existing is not null)
        {
            existing.SetAttributeValue("type", type);
            existing.SetAttributeValue("value", string.Empty);
            existing.SetAttributeValue(SvgHmiNamespaces.HmiBind + "value", expression);
            return;
        }

        defsEl.Add(new XElement(SvgHmiNamespaces.Hmi + "localDef",
            new XAttribute("name", name),
            new XAttribute("type", type),
            new XAttribute("value", string.Empty),
            new XAttribute(SvgHmiNamespaces.HmiBind + "value", expression)));
    }

    private static void UpsertIsaStatusBadges(XElement root, ScadaTheme theme)
    {
        root.Elements(SvgHmiNamespaces.Svg + "g")
            .Where(g => string.Equals(g.Attribute("id")?.Value, "isa-status-badges", StringComparison.OrdinalIgnoreCase))
            .Remove();

        var (vbX, vbY, vbW, vbH) = ParseViewBox(root);
        double minDim = Math.Min(vbW, vbH);
        double badgeSize = Math.Clamp(minDim * 0.19, 10.0, minDim * 0.28);
        double scale = badgeSize / 24.0;
        double tx = vbX + vbW - badgeSize - Math.Max(2.0, minDim * 0.03);
        double ty = vbY + Math.Max(2.0, minDim * 0.03);

        var badges = new XElement(SvgHmiNamespaces.Svg + "g",
            new XAttribute("id", "isa-status-badges"),
            new XAttribute("transform", $"translate({Fmt(tx)},{Fmt(ty)}) scale({Fmt(scale)})"));

        // Fault (State == 2): Red Diamond with '!'
        badges.Add(new XElement(SvgHmiNamespaces.Svg + "g",
            new XAttribute("id", "badge-fault"),
            new XAttribute("display", "none"),
            new XAttribute(SvgHmiNamespaces.HmiBind + "display", "{{ eq(ParamProps.State, 2) ? 'inline' : 'none' }}"),
            new XElement(SvgHmiNamespaces.Svg + "polygon",
                new XAttribute("points", "12,0 24,12 12,24 0,12"),
                new XAttribute("fill", theme.FaultFill),
                new XAttribute("stroke", "#FFFFFF"),
                new XAttribute("stroke-width", "1.6"),
                new XAttribute("stroke-linejoin", "round")),
            new XElement(SvgHmiNamespaces.Svg + "text",
                new XAttribute("x", "12"),
                new XAttribute("y", "12.5"),
                new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                new XAttribute("font-size", "13"),
                new XAttribute("font-weight", "bold"),
                new XAttribute("text-anchor", "middle"),
                new XAttribute("dominant-baseline", "central"),
                new XAttribute("fill", theme.BadgeTextColor),
                "!")));

        // Warning (State == 3): Amber Triangle with '!'
        badges.Add(new XElement(SvgHmiNamespaces.Svg + "g",
            new XAttribute("id", "badge-warning"),
            new XAttribute("display", "none"),
            new XAttribute(SvgHmiNamespaces.HmiBind + "display", "{{ eq(ParamProps.State, 3) ? 'inline' : 'none' }}"),
            new XElement(SvgHmiNamespaces.Svg + "polygon",
                new XAttribute("points", "12,1 24,23 0,23"),
                new XAttribute("fill", theme.WarningFill),
                new XAttribute("stroke", "#1E252D"),
                new XAttribute("stroke-width", "1.5"),
                new XAttribute("stroke-linejoin", "round")),
            new XElement(SvgHmiNamespaces.Svg + "text",
                new XAttribute("x", "12"),
                new XAttribute("y", "16"),
                new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                new XAttribute("font-size", "12"),
                new XAttribute("font-weight", "bold"),
                new XAttribute("text-anchor", "middle"),
                new XAttribute("dominant-baseline", "central"),
                new XAttribute("fill", "#1A1E24"),
                "!")));

        // Manual (State == 4): Blue Square with 'M'
        badges.Add(new XElement(SvgHmiNamespaces.Svg + "g",
            new XAttribute("id", "badge-manual"),
            new XAttribute("display", "none"),
            new XAttribute(SvgHmiNamespaces.HmiBind + "display", "{{ eq(ParamProps.State, 4) ? 'inline' : 'none' }}"),
            new XElement(SvgHmiNamespaces.Svg + "rect",
                new XAttribute("x", "1"),
                new XAttribute("y", "1"),
                new XAttribute("width", "22"),
                new XAttribute("height", "22"),
                new XAttribute("rx", "3"),
                new XAttribute("ry", "3"),
                new XAttribute("fill", theme.ManualFill),
                new XAttribute("stroke", "#FFFFFF"),
                new XAttribute("stroke-width", "1.5")),
            new XElement(SvgHmiNamespaces.Svg + "text",
                new XAttribute("x", "12"),
                new XAttribute("y", "12.5"),
                new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                new XAttribute("font-size", "12"),
                new XAttribute("font-weight", "bold"),
                new XAttribute("text-anchor", "middle"),
                new XAttribute("dominant-baseline", "central"),
                new XAttribute("fill", theme.BadgeTextColor),
                "M")));

        // Bypass (State == 5): Purple Hexagon with 'B'
        badges.Add(new XElement(SvgHmiNamespaces.Svg + "g",
            new XAttribute("id", "badge-bypass"),
            new XAttribute("display", "none"),
            new XAttribute(SvgHmiNamespaces.HmiBind + "display", "{{ eq(ParamProps.State, 5) ? 'inline' : 'none' }}"),
            new XElement(SvgHmiNamespaces.Svg + "polygon",
                new XAttribute("points", "6,1 18,1 24,12 18,23 6,23 0,12"),
                new XAttribute("fill", theme.BypassFill),
                new XAttribute("stroke", "#FFFFFF"),
                new XAttribute("stroke-width", "1.5"),
                new XAttribute("stroke-linejoin", "round")),
            new XElement(SvgHmiNamespaces.Svg + "text",
                new XAttribute("x", "12"),
                new XAttribute("y", "12.5"),
                new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                new XAttribute("font-size", "12"),
                new XAttribute("font-weight", "bold"),
                new XAttribute("text-anchor", "middle"),
                new XAttribute("dominant-baseline", "central"),
                new XAttribute("fill", theme.BadgeTextColor),
                "B")));

        root.Add(badges);
    }

    private static void EnsureVisibleStrokeWidth(XElement el)
    {
        if (el.Attribute("stroke-width") is not null || GetStyleProperty(el, "stroke-width") is not null)
            return;

        // Check ancestors (including root <svg>) for inherited stroke-width
        XElement? cur = el.Parent;
        while (cur is not null)
        {
            if (cur.Attribute("stroke-width") is not null || GetStyleProperty(cur, "stroke-width") is not null)
                return;
            cur = cur.Parent;
        }

        el.SetAttributeValue("stroke-width", "1.5");
    }

    private static string? GetStyleProperty(XElement el, string prop)
    {
        string? style = el.Attribute("style")?.Value;
        if (string.IsNullOrWhiteSpace(style)) return null;
        foreach (string part in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int c = part.IndexOf(':');
            if (c <= 0) continue;
            if (part[..c].Trim().Equals(prop, StringComparison.OrdinalIgnoreCase))
                return part[(c + 1)..].Trim();
        }
        return null;
    }

    private static void RemoveStyleProperty(XElement el, string prop)
    {
        XAttribute? styleAttr = el.Attribute("style");
        if (styleAttr is null || string.IsNullOrWhiteSpace(styleAttr.Value))
            return;

        var kept = new List<string>();
        bool removed = false;
        foreach (string part in styleAttr.Value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int c = part.IndexOf(':');
            if (c > 0 && part[..c].Trim().Equals(prop, StringComparison.OrdinalIgnoreCase))
            {
                removed = true;
                continue;
            }
            string trimmed = part.Trim();
            if (!string.IsNullOrEmpty(trimmed))
                kept.Add(trimmed);
        }

        if (!removed)
            return;

        if (kept.Count == 0)
            styleAttr.Remove();
        else
            styleAttr.Value = string.Join(";", kept);
    }

    private static AffineMatrix2D ComputeWorldTransform(XElement root, XElement el)
    {
        var chain = new List<XElement>();
        XElement? cur = el;
        while (cur is not null && cur != root)
        {
            chain.Add(cur);
            cur = cur.Parent;
        }

        AffineMatrix2D m = AffineMatrix2D.Identity;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            string? tr = chain[i].Attribute("transform")?.Value;
            if (!string.IsNullOrWhiteSpace(tr))
                m = AffineMatrix2D.Multiply(m, AffineMatrix2D.ParseSvgTransform(tr));
        }
        return m;
    }

    private static XElement CloneGeometryForClipPath(XElement shape, AffineMatrix2D worldMatrix)
    {
        var clone = new XElement(SvgHmiNamespaces.Svg + shape.Name.LocalName);
        foreach (XAttribute attr in shape.Attributes())
        {
            if (attr.IsNamespaceDeclaration || attr.Name.Namespace != XNamespace.None)
                continue;
            string n = attr.Name.LocalName;
            if (n is "x" or "y" or "width" or "height" or "rx" or "ry" or "cx" or "cy" or "r" or "points" or "d")
                clone.SetAttributeValue(n, attr.Value);
        }

        if (worldMatrix != AffineMatrix2D.Identity)
        {
            clone.SetAttributeValue("transform",
                $"matrix({Fmt(worldMatrix.A)} {Fmt(worldMatrix.B)} {Fmt(worldMatrix.C)} {Fmt(worldMatrix.D)} {Fmt(worldMatrix.E)} {Fmt(worldMatrix.F)})");
        }
        return clone;
    }

    private static bool TryComputeTransformedBounds(
        XElement shape, AffineMatrix2D m, out double minX, out double minY, out double maxX, out double maxY)
    {
        double lx1 = double.PositiveInfinity;
        double ly1 = double.PositiveInfinity;
        double lx2 = double.NegativeInfinity;
        double ly2 = double.NegativeInfinity;

        void AddPt(double x, double y)
        {
            var (tx, ty) = m.TransformPoint(x, y);
            if (double.IsFinite(tx) && double.IsFinite(ty))
            {
                if (tx < lx1) lx1 = tx;
                if (ty < ly1) ly1 = ty;
                if (tx > lx2) lx2 = tx;
                if (ty > ly2) ly2 = ty;
            }
        }

        bool ok = false;
        switch (shape.Name.LocalName)
        {
            case "rect":
            {
                double x = ParseDouble(shape.Attribute("x")?.Value, 0);
                double y = ParseDouble(shape.Attribute("y")?.Value, 0);
                double w = ParseDouble(shape.Attribute("width")?.Value, 0);
                double h = ParseDouble(shape.Attribute("height")?.Value, 0);
                if (w > 0 && h > 0)
                {
                    AddPt(x, y);
                    AddPt(x + w, y);
                    AddPt(x + w, y + h);
                    AddPt(x, y + h);
                    ok = true;
                }
                break;
            }
            case "circle":
            {
                double cx = ParseDouble(shape.Attribute("cx")?.Value, 0);
                double cy = ParseDouble(shape.Attribute("cy")?.Value, 0);
                double r = ParseDouble(shape.Attribute("r")?.Value, 0);
                if (r > 0)
                {
                    for (int i = 0; i < 32; i++)
                    {
                        double a = i * Math.PI * 2.0 / 32.0;
                        AddPt(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
                    }
                    ok = true;
                }
                break;
            }
            case "ellipse":
            {
                double cx = ParseDouble(shape.Attribute("cx")?.Value, 0);
                double cy = ParseDouble(shape.Attribute("cy")?.Value, 0);
                double rx = ParseDouble(shape.Attribute("rx")?.Value, 0);
                double ry = ParseDouble(shape.Attribute("ry")?.Value, 0);
                if (rx > 0 && ry > 0)
                {
                    for (int i = 0; i < 32; i++)
                    {
                        double a = i * Math.PI * 2.0 / 32.0;
                        AddPt(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a));
                    }
                    ok = true;
                }
                break;
            }
            case "polygon":
            case "polyline":
            {
                double[] nums = AffineMatrix2D.ParseNumberList(shape.Attribute("points")?.Value ?? string.Empty);
                for (int i = 0; i + 1 < nums.Length; i += 2)
                    AddPt(nums[i], nums[i + 1]);
                ok = double.IsFinite(lx1);
                break;
            }
            case "path":
            {
                List<PathSegment> segs = SvgPathParser.Parse(shape.Attribute("d")?.Value);
                double cx = 0, cy = 0, sx = 0, sy = 0;
                foreach (PathSegment s in segs)
                {
                    switch (s.Kind)
                    {
                        case PathSegmentKind.MoveTo:
                            AddPt(s.X, s.Y);
                            cx = sx = s.X; cy = sy = s.Y;
                            break;
                        case PathSegmentKind.LineTo:
                            AddPt(s.X, s.Y);
                            cx = s.X; cy = s.Y;
                            break;
                        case PathSegmentKind.CubicTo:
                            for (int step = 1; step <= 8; step++)
                            {
                                double t = step / 8.0;
                                double u = 1.0 - t;
                                double px = u * u * u * cx + 3 * u * u * t * s.X1 + 3 * u * t * t * s.X2 + t * t * t * s.X;
                                double py = u * u * u * cy + 3 * u * u * t * s.Y1 + 3 * u * t * t * s.Y2 + t * t * t * s.Y;
                                AddPt(px, py);
                            }
                            cx = s.X; cy = s.Y;
                            break;
                        case PathSegmentKind.Close:
                            cx = sx; cy = sy;
                            break;
                    }
                }
                ok = double.IsFinite(lx1);
                break;
            }
        }

        minX = lx1;
        minY = ly1;
        maxX = lx2;
        maxY = ly2;
        return ok && double.IsFinite(minX) && double.IsFinite(minY) && double.IsFinite(maxX) && double.IsFinite(maxY);
    }

    private static (double X, double Y, double W, double H) ParseViewBox(XElement root)
    {
        string? vb = root.Attribute("viewBox")?.Value;
        if (!string.IsNullOrWhiteSpace(vb))
        {
            double[] nums = AffineMatrix2D.ParseNumberList(vb);
            if (nums.Length == 4 && nums[2] > 0 && nums[3] > 0)
                return (nums[0], nums[1], nums[2], nums[3]);
        }
        double w = ParseDouble(root.Attribute("width")?.Value, 128);
        double h = ParseDouble(root.Attribute("height")?.Value, 128);
        return (0, 0, Math.Max(1, w), Math.Max(1, h));
    }

    private static double ParseDouble(string? raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string cleaned = raw.Trim();
        if (cleaned.EndsWith("px", StringComparison.OrdinalIgnoreCase) || cleaned.EndsWith("pt", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[..^2];
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
    }

    private static void EnsureXmlns(XElement root, string prefix, string uri)
    {
        XName name = XNamespace.Xmlns + prefix;
        if (root.Attribute(name) is null)
            root.SetAttributeValue(name, uri);
    }

    private static string SanitizeParamName(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        string clean = NonAlphaNumRegex().Replace(raw.Trim(), string.Empty);
        if (string.IsNullOrEmpty(clean) || char.IsDigit(clean[0]))
            return fallback;
        return clean;
    }

    private static string BuildSafeSuffix(string raw)
    {
        string clean = NonSafeIdCharsRegex().Replace(raw.Trim().ToLowerInvariant(), "-").Trim('-');
        return string.IsNullOrEmpty(clean) ? "target" : clean;
    }

    private static string Fmt(double v) =>
        Math.Abs(v - Math.Round(v)) < 1e-6
            ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
            : v.ToString("0.###", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"[^A-Za-z0-9_\.\-]")]
    private static partial Regex NonIdCharsRegex();

    [GeneratedRegex(@"[^A-Za-z0-9_]")]
    private static partial Regex NonAlphaNumRegex();

    [GeneratedRegex(@"[^a-z0-9\-_]+")]
    private static partial Regex NonSafeIdCharsRegex();
}

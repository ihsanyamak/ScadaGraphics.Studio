using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Export.WinCcOa;

public sealed record WinCcOaShapeSummary(
    string Name,
    string ShapeType,
    int LayerId,
    string LayerName,
    bool IsDynamicFill,
    bool IsDynamicStroke,
    string InitialBackColor,
    string InitialForeColor);

public sealed record WinCcOaPanelExportResult(
    string PanelXml,
    string CtrlScript,
    string CleanSvg,
    int Width,
    int Height,
    IReadOnlyList<WinCcOaShapeSummary> Shapes,
    string CompanionDpl = "");

/// <summary>
/// Converts any standard <c>.svg</c> or Siemens <c>.svghmi</c> document into a native, editable
/// <b>SIMATIC WinCC OA (Open Architecture) XML panel (<c>.xml</c>)</b> composed exclusively of
/// native WinCC OA GEDI vector shapes (<c>RECTANGLE</c>, <c>ELLIPSE</c>, <c>POLYGON</c>, <c>LINE</c>,
/// <c>PRIMITIVE_TEXT</c>) with editable <c>BackColor</c>/<c>ForeColor</c> (<c>backCol</c>/<c>foreCol</c>)
/// properties — NOT flat static raster images — plus a ready-to-use CTRL <c>dpConnect</c> script snippet.
/// </summary>
public static partial class WinCcOaPanelExporter
{
    private const string DynamicMarkerAttr = "scada-oa-dyn";
    private const int MaxUseDepth = 8;
    private const int MaxOaLayers = 8; // WinCC OA GEDI supports layers 0..7

    private sealed class ExportContext
    {
        public Dictionary<string, HmiColor> Gradients { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, XElement> ElementsById { get; init; } = new(StringComparer.Ordinal);
        public List<XElement> ShapeElements { get; } = [];
        public List<WinCcOaShapeSummary> ShapeSummaries { get; } = [];
        public Dictionary<string, int> LayerNameToId { get; } = new(StringComparer.OrdinalIgnoreCase) { ["Layer1"] = 0 };
        public Dictionary<int, string> LayerIdToName { get; } = new() { [0] = "Layer1" };
        public HashSet<string> UsedNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int NextSerialId { get; set; } = 1;

        public int GetOrAllocateLayer(string? groupId, int currentLayerId)
        {
            if (string.IsNullOrWhiteSpace(groupId))
                return currentLayerId;

            if (!groupId.StartsWith("layer-", StringComparison.OrdinalIgnoreCase))
                return currentLayerId;

            string cleanLayerName = groupId[6..].Trim();
            if (string.IsNullOrEmpty(cleanLayerName))
                return currentLayerId;

            if (LayerNameToId.TryGetValue(cleanLayerName, out int existing))
                return existing;

            int nextId = LayerIdToName.Count;
            if (nextId >= MaxOaLayers)
                return MaxOaLayers - 1;

            LayerNameToId[cleanLayerName] = nextId;
            LayerIdToName[nextId] = cleanLayerName;
            return nextId;
        }

        public string AllocateShapeName(string? svgId, string shapeType)
        {
            string baseName;
            if (!string.IsNullOrWhiteSpace(svgId))
            {
                string cleaned = InvalidOaIdentRegex().Replace(svgId.Trim(), "_").Trim('_');
                if (string.IsNullOrEmpty(cleaned))
                    cleaned = shapeType;
                else if (char.IsDigit(cleaned[0]))
                    cleaned = $"S_{cleaned}";
                baseName = cleaned;
            }
            else
            {
                baseName = $"{shapeType}_{NextSerialId}";
            }

            string candidate = baseName;
            int idx = 2;
            while (!UsedNames.Add(candidate))
                candidate = $"{baseName}_{idx++}";
            return candidate;
        }
    }

    private sealed record InheritedStyle(
        HmiColor? Fill,
        bool HasFill,
        double FillOpacity,
        HmiColor? Stroke,
        double StrokeWidth,
        double StrokeOpacity,
        string StrokeLineCap,
        string StrokeLineJoin,
        double[]? StrokeDashArray,
        string FontFamily,
        double FontSize,
        bool Bold,
        string TextAnchor);

    public static WinCcOaPanelExportResult ExportPanel(
        string svgOrSvgHmiXml,
        string panelName,
        ScadaTheme? theme = null,
        double scale = 1.0,
        IReadOnlyDictionary<string, RtpuValue>? paramOverrides = null)
    {
        if (string.IsNullOrWhiteSpace(svgOrSvgHmiXml))
            throw new ArgumentException("Input SVG/SVGHMI XML is empty.", nameof(svgOrSvgHmiXml));

        ScadaTheme activeTheme = theme ?? ScadaThemeRegistry.Isa101;
        double safeScale = double.IsFinite(scale) && scale > 0.01 ? scale : 1.0;

        // Inline <style> CSS rules first so Illustrator/Inkscape CSS-styled SVGs retain exact fills & strokes
        string preparedXml = svgOrSvgHmiXml;
        if (preparedXml.Contains("<style", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                preparedXml = SvgHmiSanitizer.Sanitize(preparedXml, wrapAsWidget: false).SanitizedXml;
            }
            catch
            {
                preparedXml = svgOrSvgHmiXml;
            }
        }

        // 1. Clean semantic SVG (unmodified output for WinCC OA EWO / pictures/svg/)
        string cleanSvg = RtpuSvgSimulator.EvaluateToStandardSvg(preparedXml, paramOverrides);

        // 2. Mark dynamically bound shapes before RTPU strips hmi-bind:* attributes
        string markedXml = TagDynamicElements(preparedXml);
        string evaluatedMarkedSvg = RtpuSvgSimulator.EvaluateToStandardSvg(markedXml, paramOverrides);

        XDocument doc = RtpuSvgSimulator.ParseXmlSafely(evaluatedMarkedSvg);
        XElement root = doc.Root ?? throw new InvalidDataException("SVG document has no root element.");

        var (vbX, vbY, vbW, vbH) = ParseViewBox(root);
        int panelWidth = Math.Max(16, (int)Math.Ceiling(vbW * safeScale));
        int panelHeight = Math.Max(16, (int)Math.Ceiling(vbH * safeScale));

        var ctx = new ExportContext
        {
            Gradients = CollectGradientFallbackColors(root),
            ElementsById = CollectElementsById(root)
        };

        AffineMatrix2D rootMatrix = AffineMatrix2D.Multiply(
            AffineMatrix2D.Scale(safeScale, safeScale),
            AffineMatrix2D.Translate(-vbX, -vbY));

        var defaultStyle = new InheritedStyle(
            Fill: HmiColor.FromRgb(0, 0, 0),
            HasFill: true,
            FillOpacity: 1.0,
            Stroke: null,
            StrokeWidth: 1.0,
            StrokeOpacity: 1.0,
            StrokeLineCap: "round",
            StrokeLineJoin: "round",
            StrokeDashArray: null,
            FontFamily: "Arial",
            FontSize: 12.0,
            Bold: false,
            TextAnchor: "start");

        InheritedStyle rootStyle = ResolveStyle(root, ParseInlineStyle(root.Attribute("style")?.Value), defaultStyle, ctx.Gradients);
        TraverseChildren(root, rootMatrix, rootStyle, layerId: 0, ctx, useDepth: 0);

        // Identify target shapes for dynamic CTRL recoloring
        List<string> dynamicFillNames = ctx.ShapeSummaries
            .Where(s => s.IsDynamicFill && s.ShapeType is "RECTANGLE" or "ELLIPSE" or "POLYGON")
            .Select(s => s.Name)
            .ToList();

        List<string> dynamicStrokeNames = ctx.ShapeSummaries
            .Where(s => s.IsDynamicStroke)
            .Select(s => s.Name)
            .ToList();

        // Fallback for plain static SVG/CAD imports with no prior hmi-bind:* attributes:
        // expose all filled shapes (for backCol) and all stroked shapes (for foreCol)
        if (dynamicFillNames.Count == 0)
        {
            dynamicFillNames = ctx.ShapeSummaries
                .Where(s => s.ShapeType is "RECTANGLE" or "ELLIPSE" or "POLYGON" &&
                            !string.Equals(s.InitialBackColor, "_Transparent", StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Name)
                .ToList();
        }
        if (dynamicStrokeNames.Count == 0)
        {
            dynamicStrokeNames = ctx.ShapeSummaries
                .Where(s => !string.Equals(s.InitialForeColor, "_Transparent", StringComparison.OrdinalIgnoreCase) &&
                            s.ShapeType != "PRIMITIVE_TEXT")
                .Select(s => s.Name)
                .ToList();
        }

        string safePanelName = string.IsNullOrWhiteSpace(panelName)
            ? "ScadaSymbol"
            : panelName.Trim().Replace("]]>", string.Empty, StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
        string scopeLibScript = BuildPanelScopeLibScript(safePanelName, dynamicFillNames, dynamicStrokeNames, activeTheme);
        string initScript = BuildPanelInitializeScript(safePanelName);
        string clickedScript = BuildPanelClickedScript(safePanelName);
        string ctrlScript = BuildStandaloneCtrlScript(safePanelName, dynamicFillNames, dynamicStrokeNames, activeTheme);
        string companionDpl = BuildCompanionDpl(safePanelName);

        // Build WinCC OA XML Panel (version 14 — compatible across WinCC OA 3.16 / 3.17 / 3.18 / 3.19 / 3.20)
        var layersEl = new XElement("layers");
        foreach (var kv in ctx.LayerIdToName.OrderBy(k => k.Key))
        {
            layersEl.Add(new XElement("layer",
                new XAttribute("layerId", kv.Key),
                new XElement("prop", new XAttribute("name", "Visible"), "True"),
                new XElement("prop", new XAttribute("name", "Name"), kv.Value)));
        }

        var shapesEl = new XElement("shapes", ctx.ShapeElements);

        // Add transparent top hit-area overlay shape so clicks over opaque equipment shapes fire in GEDI/Vision panel references
        if (ctx.ShapeElements.Count > 0)
        {
            int hitSerial = ctx.NextSerialId++;
            string hitName = ctx.AllocateShapeName("HIT_AREA", "RECTANGLE");
            var hitProps = BuildCommonProperties(
                hitSerial, 0, 0, "_Transparent", "_Transparent", "[solid]", "[solid,oneColor,JoinBevel,CapButt,0]");
            hitProps.Add(new XElement("prop", new XAttribute("name", "BorderStyle"), "Normal"));
            hitProps.Add(new XElement("prop", new XAttribute("name", "Location"), "0 0"));
            hitProps.Add(new XElement("prop", new XAttribute("name", "Size"), $"{panelWidth} {panelHeight}"));
            hitProps.Add(new XElement("prop", new XAttribute("name", "Transformable"), "True"));

            shapesEl.Add(new XElement("shape",
                new XAttribute("Name", hitName),
                new XAttribute("shapeType", "RECTANGLE"),
                new XAttribute("layerId", 0),
                hitProps,
                new XElement("events",
                    new XElement("script",
                        new XAttribute("name", "Clicked"),
                        new XAttribute("isEscaped", "1"),
                        new XCData(clickedScript)))));
        }

        var panelEl = new XElement("panel",
            new XAttribute("version", "14"),
            new XElement("properties",
                new XElement("prop", new XAttribute("name", "Name"),
                    new XElement("prop", new XAttribute("name", "en_US.utf8"), safePanelName)),
                new XElement("prop", new XAttribute("name", "Size"), $"{panelWidth} {panelHeight}"),
                new XElement("prop", new XAttribute("name", "BackColor"), "_3DFace"),
                new XElement("prop", new XAttribute("name", "RefPoint"), "0 0"),
                new XElement("prop", new XAttribute("name", "InitAndTermRef"), "True"),
                new XElement("prop", new XAttribute("name", "SendClick"), "False"),
                new XElement("prop", new XAttribute("name", "RefFileName"), string.Empty),
                new XElement("prop", new XAttribute("name", "DPI"), "96"),
                new XElement("prop", new XAttribute("name", "layoutType"), "None")),
            new XElement("events",
                new XElement("script",
                    new XAttribute("name", "ScopeLib"),
                    new XAttribute("isEscaped", "1"),
                    new XCData(scopeLibScript)),
                new XElement("script",
                    new XAttribute("name", "Initialize"),
                    new XAttribute("isEscaped", "1"),
                    new XCData(initScript))),
            layersEl,
            shapesEl);

        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.Append(panelEl.ToString(SaveOptions.None));

        return new WinCcOaPanelExportResult(
            sb.ToString(),
            ctrlScript,
            cleanSvg,
            panelWidth,
            panelHeight,
            ctx.ShapeSummaries,
            companionDpl);
    }

    private static string TagDynamicElements(string xml)
    {
        try
        {
            XDocument doc = RtpuSvgSimulator.ParseXmlSafely(xml);
            XElement? root = doc.Root;
            if (root is null) return xml;

            // Collect IDs of ANY gradient whose <stop> carries dynamic hmi-bind:stop-color / stop-opacity
            var dynamicGradientIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement grad in root.Descendants().Where(e => e.Name.LocalName is "linearGradient" or "radialGradient"))
            {
                string? gid = grad.Attribute("id")?.Value;
                if (string.IsNullOrWhiteSpace(gid)) continue;
                bool hasBoundStop = grad.Elements()
                    .Where(s => s.Name.LocalName == "stop")
                    .Any(s => s.Attribute(SvgHmiNamespaces.HmiBind + "stop-color") is not null ||
                              s.Attribute(SvgHmiNamespaces.HmiBind + "stop-opacity") is not null);
                if (hasBoundStop)
                    dynamicGradientIds.Add(gid);
            }

            void TagSubtree(XElement el, bool inheritedDynFill, bool inheritedDynStroke)
            {
                bool ownDynFill = el.Attribute(SvgHmiNamespaces.HmiBind + "fill") is not null;
                bool ownDynStroke = el.Attribute(SvgHmiNamespaces.HmiBind + "stroke") is not null;

                string? fillVal = el.Attribute("fill")?.Value?.Trim();
                if (!ownDynFill && fillVal is not null &&
                    fillVal.StartsWith("url(#", StringComparison.OrdinalIgnoreCase) &&
                    fillVal.EndsWith(')'))
                {
                    string refId = fillVal[5..^1].Trim();
                    if (dynamicGradientIds.Contains(refId) || refId.Contains("bodyGrad", StringComparison.OrdinalIgnoreCase))
                        ownDynFill = true;
                }

                // Explicit static override cancels inherited dynamic group paint
                bool effDynFill = ownDynFill || (inheritedDynFill && string.IsNullOrWhiteSpace(fillVal));
                string? strokeVal = el.Attribute("stroke")?.Value?.Trim();
                bool effDynStroke = ownDynStroke || (inheritedDynStroke && string.IsNullOrWhiteSpace(strokeVal));

                if (effDynFill || effDynStroke)
                {
                    string marker = (effDynFill, effDynStroke) switch
                    {
                        (true, true) => "both",
                        (true, false) => "fill",
                        _ => "stroke"
                    };
                    el.SetAttributeValue(DynamicMarkerAttr, marker);
                }

                foreach (XElement child in el.Elements())
                    TagSubtree(child, effDynFill, effDynStroke);
            }

            TagSubtree(root, inheritedDynFill: false, inheritedDynStroke: false);
            return doc.ToString(SaveOptions.None);
        }
        catch
        {
            return xml;
        }
    }

    private static void TraverseChildren(
        XElement parent,
        AffineMatrix2D matrix,
        InheritedStyle parentStyle,
        int layerId,
        ExportContext ctx,
        int useDepth)
    {
        foreach (XElement el in parent.Elements())
            TraverseElement(el, matrix, parentStyle, layerId, ctx, useDepth);
    }

    private static void TraverseElement(
        XElement el,
        AffineMatrix2D matrix,
        InheritedStyle parentStyle,
        int layerId,
        ExportContext ctx,
        int useDepth)
    {
        string local = el.Name.LocalName;
        if (local is "defs" or "title" or "desc" or "metadata" or "clipPath" or "filter" or "linearGradient" or "radialGradient" or "symbol")
            return;

        var styleProps = ParseInlineStyle(el.Attribute("style")?.Value);

        string? display = GetAttrOrStyle(el, styleProps, "display");
        if (string.Equals(display, "none", StringComparison.OrdinalIgnoreCase))
            return;

        string? visibility = GetAttrOrStyle(el, styleProps, "visibility");
        if (string.Equals(visibility, "hidden", StringComparison.OrdinalIgnoreCase))
            return;

        string? opacityStr = GetAttrOrStyle(el, styleProps, "opacity");
        if (opacityStr is not null && double.TryParse(opacityStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double op) && op <= 0.001)
            return;

        AffineMatrix2D combined = AffineMatrix2D.Multiply(matrix, AffineMatrix2D.ParseSvgTransform(el.Attribute("transform")?.Value));
        InheritedStyle style = ResolveStyle(el, styleProps, parentStyle, ctx.Gradients);

        string? marker = el.Attribute(DynamicMarkerAttr)?.Value;
        bool isDynFill = marker is "fill" or "both";
        bool isDynStroke = marker is "stroke" or "both";

        switch (local)
        {
            case "g":
            case "svg":
            {
                int nextLayer = ctx.GetOrAllocateLayer(el.Attribute("id")?.Value, layerId);
                TraverseChildren(el, combined, style, nextLayer, ctx, useDepth);
                break;
            }
            case "use":
                EmitUse(el, combined, style, layerId, ctx, useDepth);
                break;
            case "rect":
                EmitRect(el, combined, style, layerId, isDynFill, isDynStroke, ctx);
                break;
            case "circle":
                EmitCircle(el, combined, style, layerId, isDynFill, isDynStroke, ctx);
                break;
            case "ellipse":
                EmitEllipse(el, combined, style, layerId, isDynFill, isDynStroke, ctx);
                break;
            case "line":
                EmitLine(el, combined, style, layerId, isDynStroke, ctx);
                break;
            case "polygon":
                EmitPoly(el, combined, style, layerId, closed: true, isDynFill, isDynStroke, ctx);
                break;
            case "polyline":
                EmitPoly(el, combined, style, layerId, closed: false, isDynFill, isDynStroke, ctx);
                break;
            case "path":
                EmitPath(el, combined, style, layerId, isDynFill, isDynStroke, ctx);
                break;
            case "text":
                EmitText(el, combined, style, layerId, ctx);
                break;
        }
    }

    private static void EmitUse(
        XElement el, AffineMatrix2D m, InheritedStyle style, int layerId, ExportContext ctx, int useDepth)
    {
        if (useDepth >= MaxUseDepth) return;
        string? href = el.Attribute(SvgHmiNamespaces.Xlink + "href")?.Value ?? el.Attribute("href")?.Value;
        if (string.IsNullOrWhiteSpace(href) || !href.StartsWith('#')) return;
        string targetId = href[1..].Trim();
        if (!ctx.ElementsById.TryGetValue(targetId, out XElement? target)) return;

        double ux = ParseDouble(el.Attribute("x")?.Value, 0);
        double uy = ParseDouble(el.Attribute("y")?.Value, 0);
        AffineMatrix2D useMatrix = (ux != 0 || uy != 0)
            ? AffineMatrix2D.Multiply(m, AffineMatrix2D.Translate(ux, uy))
            : m;

        if (target.Name.LocalName == "symbol")
            TraverseChildren(target, useMatrix, style, layerId, ctx, useDepth + 1);
        else
            TraverseElement(target, useMatrix, style, layerId, ctx, useDepth + 1);
    }

    private static void EmitRect(
        XElement el, AffineMatrix2D m, InheritedStyle style, int layerId, bool dynFill, bool dynStroke, ExportContext ctx)
    {
        double x = ParseDouble(el.Attribute("x")?.Value, 0);
        double y = ParseDouble(el.Attribute("y")?.Value, 0);
        double w = ParseDouble(el.Attribute("width")?.Value, 0);
        double h = ParseDouble(el.Attribute("height")?.Value, 0);
        double rx = ParseDouble(el.Attribute("rx")?.Value, 0);
        if (w <= 0 || h <= 0) return;
        if (!HasAnyVisiblePaint(style)) return;

        bool isAxisAligned = Math.Abs(m.B) < 1e-6 && Math.Abs(m.C) < 1e-6 && m.A > 0 && m.D > 0;
        if (!isAxisAligned)
        {
            var corners = new List<(double X, double Y)>
            {
                m.TransformPoint(x, y),
                m.TransformPoint(x + w, y),
                m.TransformPoint(x + w, y + h),
                m.TransformPoint(x, y + h)
            };
            AddPolygonShape(el.Attribute("id")?.Value, corners, closed: true, style, m.ApproximateScale(), layerId, dynFill, dynStroke, ctx);
            return;
        }

        var (x1, y1) = m.TransformPoint(x, y);
        var (x2, y2) = m.TransformPoint(x + w, y + h);
        double rw = Math.Max(1, x2 - x1);
        double rh = Math.Max(1, y2 - y1);
        double scaledRx = Math.Max(0, rx * m.A);

        int serial = ctx.NextSerialId++;
        string name = ctx.AllocateShapeName(el.Attribute("id")?.Value, "RECTANGLE");
        string foreCol = FormatForeColor(style);
        string backCol = FormatBackColor(style);
        string fillType = IsFilled(style) ? "[solid]" : "[outline]";
        string lineType = BuildLineType(style, m.ApproximateScale());

        var props = BuildCommonProperties(serial, x1, y1, foreCol, backCol, fillType, lineType);
        props.Add(new XElement("prop", new XAttribute("name", "BorderStyle"), "Normal"));
        props.Add(new XElement("prop", new XAttribute("name", "Location"), $"{FmtInt(x1)} {FmtInt(y1)}"));
        props.Add(new XElement("prop", new XAttribute("name", "Size"), $"{FmtInt(rw)} {FmtInt(rh)}"));
        if (scaledRx >= 0.5)
            props.Add(new XElement("prop", new XAttribute("name", "CornerRadius"), FmtInt(scaledRx)));
        props.Add(new XElement("prop", new XAttribute("name", "Transformable"), "True"));

        AddShapeElement(name, "RECTANGLE", layerId, props, dynFill, dynStroke, backCol, foreCol, ctx);
    }

    private static void EmitCircle(
        XElement el, AffineMatrix2D m, InheritedStyle style, int layerId, bool dynFill, bool dynStroke, ExportContext ctx)
    {
        double cx = ParseDouble(el.Attribute("cx")?.Value, 0);
        double cy = ParseDouble(el.Attribute("cy")?.Value, 0);
        double r = ParseDouble(el.Attribute("r")?.Value, 0);
        if (r <= 0) return;
        EmitEllipseGeometry(el.Attribute("id")?.Value, cx, cy, r, r, m, style, layerId, dynFill, dynStroke, ctx);
    }

    private static void EmitEllipse(
        XElement el, AffineMatrix2D m, InheritedStyle style, int layerId, bool dynFill, bool dynStroke, ExportContext ctx)
    {
        double cx = ParseDouble(el.Attribute("cx")?.Value, 0);
        double cy = ParseDouble(el.Attribute("cy")?.Value, 0);
        double rx = ParseDouble(el.Attribute("rx")?.Value, 0);
        double ry = ParseDouble(el.Attribute("ry")?.Value, 0);
        if (rx <= 0 || ry <= 0) return;
        EmitEllipseGeometry(el.Attribute("id")?.Value, cx, cy, rx, ry, m, style, layerId, dynFill, dynStroke, ctx);
    }

    private static void EmitEllipseGeometry(
        string? svgId, double cx, double cy, double rx, double ry,
        AffineMatrix2D m, InheritedStyle style, int layerId, bool dynFill, bool dynStroke, ExportContext ctx)
    {
        if (!HasAnyVisiblePaint(style)) return;

        bool isAxisAligned = Math.Abs(m.B) < 1e-6 && Math.Abs(m.C) < 1e-6;
        if (!isAxisAligned)
        {
            var pts = new List<(double X, double Y)>(24);
            for (int i = 0; i < 24; i++)
            {
                double a = i * Math.PI * 2.0 / 24.0;
                pts.Add(m.TransformPoint(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)));
            }
            AddPolygonShape(svgId, pts, closed: true, style, m.ApproximateScale(), layerId, dynFill, dynStroke, ctx);
            return;
        }

        var (tcx, tcy) = m.TransformPoint(cx, cy);
        double trx = Math.Max(1, rx * Math.Abs(m.A));
        double tryVal = Math.Max(1, ry * Math.Abs(m.D));

        int serial = ctx.NextSerialId++;
        string name = ctx.AllocateShapeName(svgId, "ELLIPSE");
        string foreCol = FormatForeColor(style);
        string backCol = FormatBackColor(style);
        string fillType = IsFilled(style) ? "[solid]" : "[outline]";
        string lineType = BuildLineType(style, m.ApproximateScale());

        var props = BuildCommonProperties(serial, tcx, tcy, foreCol, backCol, fillType, lineType);
        props.Add(new XElement("prop", new XAttribute("name", "BorderStyle"), "Normal"));
        props.Add(new XElement("prop", new XAttribute("name", "Center"), $"{FmtInt(tcx)} {FmtInt(tcy)}"));
        props.Add(new XElement("prop", new XAttribute("name", "X-Radius"), FmtInt(trx)));
        props.Add(new XElement("prop", new XAttribute("name", "Y-Radius"), FmtInt(tryVal)));
        props.Add(new XElement("prop", new XAttribute("name", "Transformable"), "True"));

        AddShapeElement(name, "ELLIPSE", layerId, props, dynFill, dynStroke, backCol, foreCol, ctx);
    }

    private static void EmitLine(
        XElement el, AffineMatrix2D m, InheritedStyle style, int layerId, bool dynStroke, ExportContext ctx)
    {
        double x1 = ParseDouble(el.Attribute("x1")?.Value, 0);
        double y1 = ParseDouble(el.Attribute("y1")?.Value, 0);
        double x2 = ParseDouble(el.Attribute("x2")?.Value, 0);
        double y2 = ParseDouble(el.Attribute("y2")?.Value, 0);

        InheritedStyle lineStyle = style with { HasFill = false, Fill = null };
        if (!IsStroked(lineStyle)) return;

        var p1 = m.TransformPoint(x1, y1);
        var p2 = m.TransformPoint(x2, y2);
        AddLineShape(el.Attribute("id")?.Value, p1, p2, lineStyle, m.ApproximateScale(), layerId, dynStroke, ctx);
    }

    private static void EmitPoly(
        XElement el, AffineMatrix2D m, InheritedStyle style, int layerId, bool closed, bool dynFill, bool dynStroke, ExportContext ctx)
    {
        double[] nums = AffineMatrix2D.ParseNumberList(el.Attribute("points")?.Value ?? string.Empty);
        if (nums.Length < 4) return;

        var pts = new List<(double X, double Y)>(nums.Length / 2);
        for (int i = 0; i + 1 < nums.Length; i += 2)
            pts.Add(m.TransformPoint(nums[i], nums[i + 1]));

        InheritedStyle eff = closed ? style : style with { HasFill = false, Fill = null };
        if (!HasAnyVisiblePaint(eff)) return;

        if (!closed && pts.Count == 2)
        {
            AddLineShape(el.Attribute("id")?.Value, pts[0], pts[1], eff, m.ApproximateScale(), layerId, dynStroke, ctx);
            return;
        }

        AddPolygonShape(el.Attribute("id")?.Value, pts, closed, eff, m.ApproximateScale(), layerId, dynFill, dynStroke, ctx);
    }

    private static void EmitPath(
        XElement el, AffineMatrix2D m, InheritedStyle style, int layerId, bool dynFill, bool dynStroke, ExportContext ctx)
    {
        List<PathSegment> segs = SvgPathParser.Parse(el.Attribute("d")?.Value);
        if (segs.Count == 0 || !HasAnyVisiblePaint(style)) return;

        string? svgId = el.Attribute("id")?.Value;
        double scale = m.ApproximateScale();

        var currentPts = new List<(double X, double Y)>();
        double cx = 0, cy = 0, sx = 0, sy = 0;

        void FlushSubpath(bool closed)
        {
            if (currentPts.Count < 2)
            {
                currentPts.Clear();
                return;
            }

            if (!closed && currentPts.Count == 2 && !IsFilled(style))
            {
                AddLineShape(svgId, currentPts[0], currentPts[1], style with { HasFill = false, Fill = null }, scale, layerId, dynStroke, ctx);
            }
            else
            {
                bool treatClosed = closed || (currentPts.Count >= 3 && IsFilled(style));
                InheritedStyle eff = treatClosed ? style : style with { HasFill = false, Fill = null };
                if (HasAnyVisiblePaint(eff))
                    AddPolygonShape(svgId, new List<(double, double)>(currentPts), treatClosed, eff, scale, layerId, dynFill && treatClosed, dynStroke, ctx);
            }
            currentPts.Clear();
        }

        foreach (PathSegment s in segs)
        {
            switch (s.Kind)
            {
                case PathSegmentKind.MoveTo:
                    FlushSubpath(closed: false);
                    currentPts.Add(m.TransformPoint(s.X, s.Y));
                    cx = sx = s.X; cy = sy = s.Y;
                    break;

                case PathSegmentKind.LineTo:
                    currentPts.Add(m.TransformPoint(s.X, s.Y));
                    cx = s.X; cy = s.Y;
                    break;

                case PathSegmentKind.CubicTo:
                {
                    var p0 = m.TransformPoint(cx, cy);
                    var p1 = m.TransformPoint(s.X1, s.Y1);
                    var p2 = m.TransformPoint(s.X2, s.Y2);
                    var p3 = m.TransformPoint(s.X, s.Y);
                    double approxLen = Dist(p0, p1) + Dist(p1, p2) + Dist(p2, p3);
                    int steps = Math.Clamp((int)Math.Ceiling(approxLen / 6.0), 4, 16);
                    for (int k = 1; k <= steps; k++)
                    {
                        double t = k / (double)steps;
                        double u = 1.0 - t;
                        double px = u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X;
                        double py = u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y;
                        currentPts.Add((px, py));
                    }
                    cx = s.X; cy = s.Y;
                    break;
                }

                case PathSegmentKind.Close:
                    FlushSubpath(closed: true);
                    cx = sx; cy = sy;
                    break;
            }
        }

        FlushSubpath(closed: false);
    }

    private static void EmitText(
        XElement el, AffineMatrix2D m, InheritedStyle style, int layerId, ExportContext ctx)
    {
        string text = el.Value.Trim();
        if (string.IsNullOrEmpty(text)) return;

        double x = ParseDouble(el.Attribute("x")?.Value, 0);
        double y = ParseDouble(el.Attribute("y")?.Value, 0);
        var (tx, ty) = m.TransformPoint(x, y);
        int fontSize = Math.Max(8, (int)Math.Round(style.FontSize * m.ApproximateScale()));
        string primaryFont = style.FontFamily.Split(',')[0].Trim().Trim('\'', '"');
        if (string.IsNullOrEmpty(primaryFont)) primaryFont = "Arial";

        HmiColor textColor = style.HasFill && style.Fill.HasValue ? style.Fill.Value : HmiColor.FromRgb(30, 37, 45);
        string foreCol = FormatOaColor(textColor);
        int estW = Math.Max(fontSize * 2, (int)Math.Ceiling(text.Length * fontSize * 0.65));
        int estH = Math.Max(fontSize + 4, (int)Math.Ceiling(fontSize * 1.4));

        string alignment = style.TextAnchor.ToLowerInvariant() switch
        {
            "middle" => "AlignHCenter|AlignVCenter",
            "end" => "AlignRight|AlignVCenter",
            _ => "AlignLeft|AlignVCenter"
        };

        double locX = style.TextAnchor.Equals("middle", StringComparison.OrdinalIgnoreCase)
            ? tx - estW * 0.5
            : style.TextAnchor.Equals("end", StringComparison.OrdinalIgnoreCase)
                ? tx - estW
                : tx;
        string? baseline = el.Attribute("dominant-baseline")?.Value?.Trim();
        bool isCenteredBaseline = string.Equals(baseline, "central", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(baseline, "middle", StringComparison.OrdinalIgnoreCase);
        double locY = isCenteredBaseline ? ty - estH * 0.5 : ty - estH * 0.8;

        int serial = ctx.NextSerialId++;
        string name = ctx.AllocateShapeName(el.Attribute("id")?.Value, "PRIMITIVE_TEXT");

        var props = BuildCommonProperties(serial, locX, locY, foreCol, "_Transparent", "[outline]", "[solid,oneColor,JoinBevel,CapButt,1]");
        props.Add(new XElement("prop", new XAttribute("name", "Location"), $"{FmtInt(locX)} {FmtInt(locY)}"));
        props.Add(new XElement("prop", new XAttribute("name", "Size"), $"{estW} {estH}"));
        props.Add(new XElement("prop", new XAttribute("name", "Font"),
            new XElement("prop", new XAttribute("name", "en_US.utf8"),
                $"{primaryFont},-1,{fontSize},5,{(style.Bold ? 75 : 50)},0,0,0,0,0")));
        props.Add(new XElement("prop", new XAttribute("name", "Text"),
            new XElement("prop", new XAttribute("name", "en_US.utf8"), text)));
        props.Add(new XElement("prop", new XAttribute("name", "Alignment"), alignment));
        props.Add(new XElement("prop", new XAttribute("name", "Transformable"), "True"));

        AddShapeElement(name, "PRIMITIVE_TEXT", layerId, props, isDynFill: false, isDynStroke: false, "_Transparent", foreCol, ctx);
    }

    private static void AddLineShape(
        string? svgId, (double X, double Y) p1, (double X, double Y) p2,
        InheritedStyle style, double scale, int layerId, bool dynStroke, ExportContext ctx)
    {
        int serial = ctx.NextSerialId++;
        string name = ctx.AllocateShapeName(svgId, "LINE");
        string foreCol = FormatForeColor(style);
        string lineType = BuildLineType(style, scale);

        var props = BuildCommonProperties(serial, p1.X, p1.Y, foreCol, "_Transparent", "[outline]", lineType);
        props.Add(new XElement("prop", new XAttribute("name", "BorderStyle"), "Normal"));
        props.Add(new XElement("prop", new XAttribute("name", "Start"), $"{FmtInt(p1.X)} {FmtInt(p1.Y)}"));
        props.Add(new XElement("prop", new XAttribute("name", "End"), $"{FmtInt(p2.X)} {FmtInt(p2.Y)}"));

        AddShapeElement(name, "LINE", layerId, props, isDynFill: false, dynStroke, "_Transparent", foreCol, ctx);
    }

    private static void AddPolygonShape(
        string? svgId, List<(double X, double Y)> pts, bool closed,
        InheritedStyle style, double scale, int layerId, bool dynFill, bool dynStroke, ExportContext ctx)
    {
        if (pts.Count < 2) return;

        // Deduplicate consecutive identical integer coordinates to avoid degenerate WinCC OA polygons
        var cleanPts = new List<(long X, long Y)>(pts.Count);
        foreach (var (px, py) in pts)
        {
            var rounded = ((long)Math.Round(px), (long)Math.Round(py));
            if (cleanPts.Count == 0 || cleanPts[^1] != rounded)
                cleanPts.Add(rounded);
        }
        if (closed && cleanPts.Count > 2 && cleanPts[0] == cleanPts[^1])
            cleanPts.RemoveAt(cleanPts.Count - 1);

        if (cleanPts.Count < 2 || (closed && cleanPts.Count < 3))
            return;

        int serial = ctx.NextSerialId++;
        string name = ctx.AllocateShapeName(svgId, "POLYGON");
        string foreCol = FormatForeColor(style);
        string backCol = closed ? FormatBackColor(style) : "_Transparent";
        string fillType = closed && IsFilled(style) ? "[solid]" : "[outline]";
        string lineType = BuildLineType(style, scale);

        var props = BuildCommonProperties(serial, cleanPts[0].X, cleanPts[0].Y, foreCol, backCol, fillType, lineType);
        props.Add(new XElement("prop", new XAttribute("name", "BorderStyle"), "Normal"));
        props.Add(new XElement("prop", new XAttribute("name", "Closed"), closed ? "True" : "False"));

        var pointsProp = new XElement("prop", new XAttribute("name", "Points"));
        foreach (var (px, py) in cleanPts)
            pointsProp.Add(new XElement("prop", new XAttribute("name", "Location"),
                $"{px.ToString(CultureInfo.InvariantCulture)} {py.ToString(CultureInfo.InvariantCulture)}"));
        props.Add(pointsProp);
        props.Add(new XElement("prop", new XAttribute("name", "Transformable"), "True"));

        AddShapeElement(name, "POLYGON", layerId, props, dynFill && closed, dynStroke, backCol, foreCol, ctx);
    }

    private static XElement BuildCommonProperties(
        int serialId, double refX, double refY, string foreCol, string backCol, string fillType, string lineType) =>
        new("properties",
            new XElement("prop", new XAttribute("name", "serialId"), serialId),
            new XElement("prop", new XAttribute("name", "Type"), string.Empty),
            new XElement("prop", new XAttribute("name", "RefPoint"), $"{FmtInt(refX)} {FmtInt(refY)}"),
            new XElement("prop", new XAttribute("name", "Enable"), "True"),
            new XElement("prop", new XAttribute("name", "Visible"), "True"),
            new XElement("prop", new XAttribute("name", "ForeColor"), foreCol),
            new XElement("prop", new XAttribute("name", "BackColor"), backCol),
            new XElement("prop", new XAttribute("name", "TabOrder"), serialId),
            new XElement("prop", new XAttribute("name", "ToolTipText"),
                new XElement("prop", new XAttribute("name", "en_US.utf8"), string.Empty)),
            new XElement("prop", new XAttribute("name", "layoutAlignment"), "AlignNone"),
            new XElement("prop", new XAttribute("name", "snapMode"), "Point"),
            new XElement("prop", new XAttribute("name", "DashBackColor"), "_Transparent"),
            new XElement("prop", new XAttribute("name", "AntiAliased"), "True"),
            new XElement("prop", new XAttribute("name", "LineType"), lineType),
            new XElement("prop", new XAttribute("name", "BorderZoomable"), "False"),
            new XElement("prop", new XAttribute("name", "FillType"), fillType),
            new XElement("prop", new XAttribute("name", "Geometry"), "1 0 0 1 0 0"));

    private static void AddShapeElement(
        string name, string shapeType, int layerId, XElement propertiesEl,
        bool isDynFill, bool isDynStroke, string backCol, string foreCol, ExportContext ctx)
    {
        var shape = new XElement("shape",
            new XAttribute("Name", name),
            new XAttribute("shapeType", shapeType),
            new XAttribute("layerId", layerId),
            propertiesEl);
        ctx.ShapeElements.Add(shape);
        ctx.ShapeSummaries.Add(new WinCcOaShapeSummary(
            name, shapeType, layerId, ctx.LayerIdToName[layerId], isDynFill, isDynStroke, backCol, foreCol));
    }

    private static string BuildPanelScopeLibScript(
        string panelName, List<string> fillShapes, List<string> strokeShapes, ScadaTheme theme)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// ScadaGraphics.Studio — WinCC OA Panel ScopeLib: {panelName}");
        sb.AppendLine("void cb_updateState(string dpe, int state)");
        sb.AppendLine("{");
        sb.AppendLine($"  string col = \"{FormatOaColor(HmiColor.Parse(theme.StoppedFill))}\";");
        sb.AppendLine("  switch (state)");
        sb.AppendLine("  {");
        sb.AppendLine($"    case 1: col = \"{FormatOaColor(HmiColor.Parse(theme.RunningFill))}\"; break; // Running");
        sb.AppendLine($"    case 2: col = \"{FormatOaColor(HmiColor.Parse(theme.FaultFill))}\"; break; // Fault");
        sb.AppendLine($"    case 3: col = \"{FormatOaColor(HmiColor.Parse(theme.WarningFill))}\"; break; // Warning");
        sb.AppendLine($"    case 4: col = \"{FormatOaColor(HmiColor.Parse(theme.ManualFill))}\"; break; // Manual");
        sb.AppendLine($"    case 5: col = \"{FormatOaColor(HmiColor.Parse(theme.BypassFill))}\"; break; // Bypass");
        sb.AppendLine($"    default: col = \"{FormatOaColor(HmiColor.Parse(theme.StoppedFill))}\"; break; // Stopped");
        sb.AppendLine("  }");
        if (fillShapes.Count > 0)
            sb.AppendLine("  applyBackColor(col);");
        else
            sb.AppendLine("  applyForeColor(col);");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("void applyBackColor(string backCol)");
        sb.AppendLine("{");
        foreach (string s in fillShapes)
            sb.AppendLine($"  setValue(\"{s}\", \"backCol\", backCol);");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("void applyForeColor(string foreCol)");
        sb.AppendLine("{");
        foreach (string s in strokeShapes)
            sb.AppendLine($"  setValue(\"{s}\", \"foreCol\", foreCol);");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("void openEquipmentFaceplate(string faceplatePanel, string dp)");
        sb.AppendLine("{");
        sb.AppendLine("  if (faceplatePanel != \"\")");
        sb.AppendLine("    ChildPanelOnCentral(faceplatePanel, \"Control: \" + dp, makeDynString(\"$dp:\" + dp));");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("void toggleCommandDpe(string cmdDpe)");
        sb.AppendLine("{");
        sb.AppendLine("  if (cmdDpe == \"\" || !dpExists(cmdDpe)) return;");
        sb.AppendLine("  if (dpElementType(cmdDpe) != DPEL_BOOL) return;");
        sb.AppendLine("  bool cur = FALSE;");
        sb.AppendLine("  dpGet(cmdDpe, cur);");
        sb.AppendLine("  dpSet(cmdDpe, !cur);");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("void openChannelTrend(string trendDpe)");
        sb.AppendLine("{");
        sb.AppendLine("  if (trendDpe == \"\") return;");
        sb.AppendLine("  string trendPnl = isDollarDefined(\"$trendPanel\") && getDollarValue(\"$trendPanel\") != \"\" ? getDollarValue(\"$trendPanel\") : \"vision/graphicalFrame/trend.pnl\";");
        sb.AppendLine("  ChildPanelOnCentral(trendPnl, \"Trend: \" + trendDpe, makeDynString(\"$dpe:\" + trendDpe));");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string BuildPanelClickedScript(string panelName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// ScadaGraphics.Studio — Interactive Clicked Handler: {panelName}");
        sb.AppendLine("// Optional dollar parameters: $faceplate (panel path), $dp (base DP), $dpCmd (bool command DPE), $dpTrend (trend DPE)");
        sb.AppendLine("main()");
        sb.AppendLine("{");
        sb.AppendLine("  if (isDollarDefined(\"$faceplate\"))");
        sb.AppendLine("  {");
        sb.AppendLine("    string fp = getDollarValue(\"$faceplate\");");
        sb.AppendLine("    string dp = isDollarDefined(\"$dp\") ? getDollarValue(\"$dp\") : (isDollarDefined(\"$dpState\") ? getDollarValue(\"$dpState\") : \"\");");
        sb.AppendLine("    if (fp != \"\") { openEquipmentFaceplate(fp, dp); return; }");
        sb.AppendLine("  }");
        sb.AppendLine("  if (isDollarDefined(\"$dpCmd\"))");
        sb.AppendLine("  {");
        sb.AppendLine("    string cmd = getDollarValue(\"$dpCmd\");");
        sb.AppendLine("    if (cmd != \"\") { toggleCommandDpe(cmd); return; }");
        sb.AppendLine("  }");
        sb.AppendLine("  if (isDollarDefined(\"$dpTrend\"))");
        sb.AppendLine("  {");
        sb.AppendLine("    string tr = getDollarValue(\"$dpTrend\");");
        sb.AppendLine("    if (tr != \"\") { openChannelTrend(tr); return; }");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string BuildCompanionDpl(string panelName)
    {
        string dpt = "DPT_" + InvalidOaIdentRegex().Replace(panelName, "_").Trim('_');
        if (dpt == "DPT_") dpt = "DPT_ScadaSymbol";

        var sb = new StringBuilder();
        sb.AppendLine("# ascii dump of database");
        sb.AppendLine($"# Companion WinCC OA V4 DPT template for panel '{panelName}' (import via WCCOAascii -in)");
        sb.AppendLine("V 4");
        sb.AppendLine();
        sb.AppendLine("# DatapointType");
        sb.AppendLine("TypeName");
        sb.AppendLine($"{dpt}.{dpt}\t1#1");
        sb.AppendLine("\tState\t21#2");
        sb.AppendLine("\tCmd\t23#3");
        sb.AppendLine("\tValue\t22#4");
        sb.AppendLine("\tFault\t23#5");
        sb.AppendLine();
        return sb.ToString();
    }

    private static string BuildPanelInitializeScript(string panelName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// ScadaGraphics.Studio — WinCC OA Native Vector Panel Initialize: {panelName}");
        sb.AppendLine("// Optional dollar parameters (safely read via getDollarValue so omitted $-params never warn):");
        sb.AppendLine("//   $dpState (int DPE 0..5), $backCol (color string), $foreCol (color string)");
        sb.AppendLine("main()");
        sb.AppendLine("{");
        sb.AppendLine("  if (isDollarDefined(\"$backCol\"))");
        sb.AppendLine("  {");
        sb.AppendLine("    string backCol = getDollarValue(\"$backCol\");");
        sb.AppendLine("    if (backCol != \"\") applyBackColor(backCol);");
        sb.AppendLine("  }");
        sb.AppendLine("  if (isDollarDefined(\"$foreCol\"))");
        sb.AppendLine("  {");
        sb.AppendLine("    string foreCol = getDollarValue(\"$foreCol\");");
        sb.AppendLine("    if (foreCol != \"\") applyForeColor(foreCol);");
        sb.AppendLine("  }");
        sb.AppendLine("  if (isDollarDefined(\"$dpState\"))");
        sb.AppendLine("  {");
        sb.AppendLine("    string dpState = getDollarValue(\"$dpState\");");
        sb.AppendLine("    if (dpState != \"\") dpConnect(\"cb_updateState\", true, dpState);");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string BuildStandaloneCtrlScript(
        string panelName, List<string> fillShapes, List<string> strokeShapes, ScadaTheme theme)
    {
        string fnSuffix = InvalidOaIdentRegex().Replace(panelName, "_").Trim('_');
        if (string.IsNullOrEmpty(fnSuffix)) fnSuffix = "Symbol";

        var sb = new StringBuilder();
        sb.AppendLine($"// ScadaGraphics.Studio — WinCC OA CTRL Library Helper for '{panelName}'");
        sb.AppendLine($"// Theme: {theme.Name} ({theme.Id})");
        sb.AppendLine("// Attach to a panel reference or call from Initialize script to dynamically recolor native shapes via backCol / foreCol.");
        sb.AppendLine();
        sb.AppendLine($"const dyn_string BODY_SHAPES_{fnSuffix} = makeDynString({FormatDynStringArgs(fillShapes)});");
        sb.AppendLine($"const dyn_string STROKE_SHAPES_{fnSuffix} = makeDynString({FormatDynStringArgs(strokeShapes)});");
        sb.AppendLine();
        sb.AppendLine($"void connect_{fnSuffix}(string dpState, string shapePrefix = \"\")");
        sb.AppendLine("{");
        sb.AppendLine("  if (dpState == \"\") return;");
        sb.AppendLine($"  dpConnectUserData(\"cb_state_{fnSuffix}\", shapePrefix, true, dpState);");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine($"void cb_state_{fnSuffix}(anytype shapePrefix, string dpe, int state)");
        sb.AppendLine("{");
        sb.AppendLine("  string targetCol;");
        sb.AppendLine("  switch (state)");
        sb.AppendLine("  {");
        sb.AppendLine($"    case 1:  targetCol = \"{FormatOaColor(HmiColor.Parse(theme.RunningFill))}\"; break; // Running");
        sb.AppendLine($"    case 2:  targetCol = \"{FormatOaColor(HmiColor.Parse(theme.FaultFill))}\"; break; // Fault");
        sb.AppendLine($"    case 3:  targetCol = \"{FormatOaColor(HmiColor.Parse(theme.WarningFill))}\"; break; // Warning");
        sb.AppendLine($"    case 4:  targetCol = \"{FormatOaColor(HmiColor.Parse(theme.ManualFill))}\"; break; // Manual");
        sb.AppendLine($"    case 5:  targetCol = \"{FormatOaColor(HmiColor.Parse(theme.BypassFill))}\"; break; // Bypass");
        sb.AppendLine($"    default: targetCol = \"{FormatOaColor(HmiColor.Parse(theme.StoppedFill))}\"; break; // Stopped");
        sb.AppendLine("  }");
        if (fillShapes.Count > 0)
            sb.AppendLine($"  setBackColor_{fnSuffix}(targetCol, (string)shapePrefix);");
        else
            sb.AppendLine($"  setForeColor_{fnSuffix}(targetCol, (string)shapePrefix);");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine($"void setBackColor_{fnSuffix}(string backCol, string shapePrefix = \"\")");
        sb.AppendLine("{");
        sb.AppendLine($"  for (int i = 1; i <= dynlen(BODY_SHAPES_{fnSuffix}); i++)");
        sb.AppendLine($"    setValue(shapePrefix + BODY_SHAPES_{fnSuffix}[i], \"backCol\", backCol);");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine($"void setForeColor_{fnSuffix}(string foreCol, string shapePrefix = \"\")");
        sb.AppendLine("{");
        sb.AppendLine($"  for (int i = 1; i <= dynlen(STROKE_SHAPES_{fnSuffix}); i++)");
        sb.AppendLine($"    setValue(shapePrefix + STROKE_SHAPES_{fnSuffix}[i], \"foreCol\", foreCol);");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string FormatDynStringArgs(List<string> items) =>
        items.Count == 0 ? string.Empty : string.Join(", ", items.Select(s => $"\"{s}\""));

    private static bool IsFilled(InheritedStyle s) =>
        s.HasFill && s.Fill.HasValue && s.Fill.Value.A > 0 && s.FillOpacity > 0.001;

    private static bool IsStroked(InheritedStyle s) =>
        s.Stroke.HasValue && s.Stroke.Value.A > 0 && s.StrokeWidth > 0 && s.StrokeOpacity > 0.001;

    private static bool HasAnyVisiblePaint(InheritedStyle s) => IsFilled(s) || IsStroked(s);

    private static string FormatBackColor(InheritedStyle s)
    {
        if (!IsFilled(s)) return "_Transparent";
        HmiColor c = s.Fill!.Value;
        byte effA = (byte)Math.Clamp((int)Math.Round(c.A * s.FillOpacity), 0, 255);
        return FormatOaColor(new HmiColor(c.R, c.G, c.B, effA));
    }

    private static string FormatForeColor(InheritedStyle s)
    {
        if (!IsStroked(s)) return "_Transparent";
        HmiColor c = s.Stroke!.Value;
        byte effA = (byte)Math.Clamp((int)Math.Round(c.A * s.StrokeOpacity), 0, 255);
        return FormatOaColor(new HmiColor(c.R, c.G, c.B, effA));
    }

    public static string FormatOaColor(HmiColor c) =>
        c.A == 255 ? $"{{{c.R},{c.G},{c.B}}}" : $"{{{c.R},{c.G},{c.B},{c.A}}}";

    private static string BuildLineType(InheritedStyle style, double scale)
    {
        if (!IsStroked(style))
            return "[solid,oneColor,JoinMiter,CapButt,0]";

        string pattern = style.StrokeDashArray is { Length: > 0 } ? "dashed" : "solid";
        string join = style.StrokeLineJoin.ToLowerInvariant() switch
        {
            "round" => "JoinRound",
            "bevel" => "JoinBevel",
            _ => "JoinMiter"
        };
        string cap = style.StrokeLineCap.ToLowerInvariant() switch
        {
            "round" => "CapRound",
            "square" => "CapProjecting",
            _ => "CapButt"
        };
        int width = Math.Max(1, (int)Math.Round(style.StrokeWidth * scale));
        return $"[{pattern},oneColor,{join},{cap},{width}]";
    }

    private static InheritedStyle ResolveStyle(
        XElement el, Dictionary<string, string> inlineStyle, InheritedStyle parent, Dictionary<string, HmiColor> gradients)
    {
        HmiColor? fill = parent.Fill;
        bool hasFill = parent.HasFill;
        string? fillStr = GetAttrOrStyle(el, inlineStyle, "fill");
        if (fillStr is not null)
        {
            if (fillStr.Equals("none", StringComparison.OrdinalIgnoreCase) || fillStr.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            {
                fill = null;
                hasFill = false;
            }
            else if (TryResolvePaint(fillStr, gradients, out HmiColor fc))
            {
                fill = fc;
                hasFill = fc.A > 0;
            }
        }

        double fillOpacity = parent.FillOpacity;
        string? foStr = GetAttrOrStyle(el, inlineStyle, "fill-opacity");
        if (foStr is not null)
            fillOpacity = Math.Clamp(ParseDouble(foStr, fillOpacity), 0.0, 1.0);

        HmiColor? stroke = parent.Stroke;
        string? strokeStr = GetAttrOrStyle(el, inlineStyle, "stroke");
        if (strokeStr is not null)
        {
            if (strokeStr.Equals("none", StringComparison.OrdinalIgnoreCase) || strokeStr.Equals("transparent", StringComparison.OrdinalIgnoreCase))
                stroke = null;
            else if (TryResolvePaint(strokeStr, gradients, out HmiColor sc))
                stroke = sc;
        }

        double sw = parent.StrokeWidth;
        string? swStr = GetAttrOrStyle(el, inlineStyle, "stroke-width");
        if (swStr is not null)
            sw = ParseDouble(swStr, sw);

        double strokeOpacity = parent.StrokeOpacity;
        string? soStr = GetAttrOrStyle(el, inlineStyle, "stroke-opacity");
        if (soStr is not null)
            strokeOpacity = Math.Clamp(ParseDouble(soStr, strokeOpacity), 0.0, 1.0);

        string lineCap = GetAttrOrStyle(el, inlineStyle, "stroke-linecap") ?? parent.StrokeLineCap;
        string lineJoin = GetAttrOrStyle(el, inlineStyle, "stroke-linejoin") ?? parent.StrokeLineJoin;

        double[]? dashArray = parent.StrokeDashArray;
        string? dashStr = GetAttrOrStyle(el, inlineStyle, "stroke-dasharray");
        if (dashStr is not null)
        {
            dashArray = dashStr.Equals("none", StringComparison.OrdinalIgnoreCase)
                ? null
                : AffineMatrix2D.ParseNumberList(dashStr);
        }

        string ff = GetAttrOrStyle(el, inlineStyle, "font-family") ?? parent.FontFamily;
        double fs = ParseDouble(GetAttrOrStyle(el, inlineStyle, "font-size"), parent.FontSize);
        string? fw = GetAttrOrStyle(el, inlineStyle, "font-weight");
        bool bold = fw is not null
            ? (fw.Equals("bold", StringComparison.OrdinalIgnoreCase) || (int.TryParse(fw, out int wv) && wv >= 600))
            : parent.Bold;
        string anchor = GetAttrOrStyle(el, inlineStyle, "text-anchor") ?? parent.TextAnchor;

        return new InheritedStyle(fill, hasFill, fillOpacity, stroke, sw, strokeOpacity, lineCap, lineJoin, dashArray, ff, fs, bold, anchor);
    }

    private static bool TryResolvePaint(string paint, Dictionary<string, HmiColor> gradients, out HmiColor color)
    {
        string trimmed = paint.Trim();
        if (trimmed.StartsWith("url(#", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith(')'))
        {
            string id = trimmed[5..^1].Trim();
            if (gradients.TryGetValue(id, out color))
                return true;
            color = HmiColor.FromRgb(140, 150, 160);
            return true;
        }
        return HmiColor.TryParse(trimmed, out color);
    }

    private static Dictionary<string, HmiColor> CollectGradientFallbackColors(XElement root)
    {
        var map = new Dictionary<string, HmiColor>(StringComparer.Ordinal);
        foreach (XElement g in root.Descendants().Where(e => e.Name.LocalName is "linearGradient" or "radialGradient"))
        {
            string? id = g.Attribute("id")?.Value;
            if (string.IsNullOrWhiteSpace(id)) continue;

            var stops = new List<HmiColor>();
            foreach (XElement stop in g.Elements().Where(e => e.Name.LocalName == "stop"))
            {
                var st = ParseInlineStyle(stop.Attribute("style")?.Value);
                string? sc = GetAttrOrStyle(stop, st, "stop-color");
                if (HmiColor.TryParse(sc, out HmiColor c))
                    stops.Add(c);
            }
            if (stops.Count > 0)
                map[id] = stops[stops.Count / 2];
        }
        return map;
    }

    private static Dictionary<string, XElement> CollectElementsById(XElement root)
    {
        var map = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement el in root.Descendants())
        {
            string? id = el.Attribute("id")?.Value;
            if (!string.IsNullOrWhiteSpace(id))
                map.TryAdd(id, el);
        }
        return map;
    }

    private static Dictionary<string, string> ParseInlineStyle(string? style)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(style)) return dict;
        foreach (string part in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int c = part.IndexOf(':');
            if (c <= 0) continue;
            dict[part[..c].Trim()] = part[(c + 1)..].Trim();
        }
        return dict;
    }

    private static string? GetAttrOrStyle(XElement el, Dictionary<string, string> style, string name) =>
        style.TryGetValue(name, out string? sv) ? sv : el.Attribute(name)?.Value;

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

    private static double Dist((double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static string FmtInt(double v) =>
        ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"[^A-Za-z0-9_]+")]
    private static partial Regex InvalidOaIdentRegex();
}

using System.Globalization;
using System.Text;
using System.Xml.Linq;
using ScadaGraphics.Core.Export.Citect;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Export.TiaPortal;

public sealed class TiaOpennessScreenOptions
{
    /// <summary>Target WinCC screen name inside TIA Portal (sanitized to valid identifier characters).</summary>
    public string ScreenName { get; set; } = "ScadaEquipment";

    /// <summary>Unique WinCC screen number (automatically reassigned by the Openness import helper if already used).</summary>
    public int ScreenNumber { get; set; } = 1;

    /// <summary>Target HMI screen width in pixels (default 1280 for TP1200 Comfort).</summary>
    public int ScreenWidth { get; set; } = 1280;

    /// <summary>Target HMI screen height in pixels (default 800 for TP1200 Comfort).</summary>
    public int ScreenHeight { get; set; } = 800;

    /// <summary>Screen canvas background color (<c>#RRGGBB</c>, defaults to <c>#000000</c>).</summary>
    public string ScreenBackColorHex { get; set; } = "#000000";

    /// <summary>Longest equipment dimension in pixels on the WinCC screen (preserves aspect ratio).</summary>
    public int TargetSizePx { get; set; } = 280;

    /// <summary>Top-left X placement coordinate on the WinCC screen.</summary>
    public int OriginX { get; set; } = 120;

    /// <summary>Top-left Y placement coordinate on the WinCC screen.</summary>
    public int OriginY { get; set; } = 120;

    /// <summary>
    /// State-to-color mapping written into native <c>Animations -&gt; Display -&gt; Appearance</c>
    /// (<c>Hmi.Dynamic.RangeAppearanceAnimation</c> + <c>Hmi.Dynamic.Range</c> + <c>FlashingType</c>).
    /// When <c>null</c>, uses <see cref="StateColorMapRegistry.PlcBitmaskStatusWord"/>.
    /// </summary>
    public StateColorMap? StateMap { get; set; }

    /// <summary>HMI tag name placed into <c>RangeTag</c> (e.g. <c>Status</c>). Empty omits the open tag link.</summary>
    public string AppearanceTagName { get; set; } = "Status";

    /// <summary>Attaches <c>Hmi.Dynamic.RangeAppearanceAnimation</c> to filled equipment body shapes.</summary>
    public bool AttachAppearanceAnimation { get; set; } = true;

    /// <summary>
    /// Wraps exported shapes inside an <c>Hmi.Screen.Group</c> when at least 2 shapes exist.
    /// Defaults to <c>false</c> so individual body shapes expose <c>Animations -&gt; Display -&gt; Appearance</c>
    /// directly inside WinCC RT Professional Faceplates after <c>Ctrl+A -&gt; Ctrl+C -&gt; Ctrl+V</c>.
    /// </summary>
    public bool GroupShapes { get; set; }

    /// <summary>Upper bound on native WinCC screen items emitted per symbol.</summary>
    public int MaxShapes { get; set; } = 350;

    /// <summary>Maximum vertices per <c>Hmi.Screen.Polygon</c> or <c>Hmi.Screen.Polyline</c>.</summary>
    public int MaxVerticesPerPolygon { get; set; } = 96;
}

public sealed record TiaOpennessScreenResult(
    string ScreenXml,
    string ScreenName,
    string ImportScriptPs1,
    string LauncherCmd,
    string UsageGuideMarkdown,
    int TotalShapeCount,
    int AnimatedBodyShapeCount,
    int DetailShapeCount,
    int WidthPx,
    int HeightPx);

/// <summary>
/// Exports any parametric catalog symbol or optimized AutoCAD <c>.dwg/.dxf</c> drawing into a
/// <b>native SIMATIC TIA Portal V20 Openness Screen XML</b> containing editable WinCC vector objects
/// (<c>Hmi.Screen.Polygon</c>, <c>Hmi.Screen.Rectangle</c>, <c>Hmi.Screen.Circle</c>, <c>Hmi.Screen.Ellipse</c>,
/// <c>Hmi.Screen.Polyline</c>) with pre-configured <c>Animations -&gt; Display -&gt; Appearance</c>
/// (<c>Hmi.Dynamic.RangeAppearanceAnimation</c> + <c>RangeValues</c> + native <c>FlashingType = Yes/No</c>).
/// </summary>
public static class TiaOpennessScreenExporter
{
    public const string DefaultStagingPanelOrderNumber = "OrderNumber:6AV2 124-0QC02-0AX1/17.0.0.0"; // TP1200 Comfort (1280x800)

    public static TiaOpennessScreenResult Export(
        string sourceSvgOrSvgHmiXml,
        string symbolName,
        TiaOpennessScreenOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(sourceSvgOrSvgHmiXml))
            throw new ArgumentException("Input SVG/SVGHMI XML is empty.", nameof(sourceSvgOrSvgHmiXml));

        TiaOpennessScreenOptions opts = options ?? new TiaOpennessScreenOptions();
        StateColorMap stateMap = opts.StateMap ?? StateColorMapRegistry.PlcBitmaskStatusWord;
        string screenName = SanitizeScreenName(!string.IsNullOrWhiteSpace(opts.ScreenName) ? opts.ScreenName : symbolName);
        int screenW = Math.Clamp(opts.ScreenWidth, 320, 4096);
        int screenH = Math.Clamp(opts.ScreenHeight, 240, 2160);
        int targetSize = Math.Clamp(opts.TargetSizePx, 32, Math.Min(screenW - 40, screenH - 40));

        // Strip ISA corner badges / floating text labels before vector extraction so only equipment geometry enters the Faceplate
        string cleanedSvg = StripOverlayGroups(sourceSvgOrSvgHmiXml);

        // Extract clean, scaled integer vector geometry reusing the battle-tested Citect vector flattener + silhouette tracer.
        // AutoFillClosedWireframes = false keeps CAD detail loops (gauges, bolts, louvres, doors) transparent on top of the solid body polygon!
        CitectNativeVectorResult vec = CitectNativeVectorExporter.Export(
            cleanedSvg,
            screenName,
            new CitectNativeVectorOptions
            {
                TargetSizePx = targetSize,
                OriginX = Math.Clamp(opts.OriginX, 10, Math.Max(10, screenW - targetSize - 10)),
                OriginY = Math.Clamp(opts.OriginY, 10, Math.Max(10, screenH - targetSize - 10)),
                GroupShapes = false,
                AutoFillClosedWireframes = false,
                GenerateSolidBodySilhouette = true,
                HighContrastWireframeLines = true,
                IncludeText = false,
                MinShapeSizePx = 2,
                MaxShapes = Math.Clamp(opts.MaxShapes, 10, 1200),
                MaxVerticesPerPolygon = Math.Clamp(opts.MaxVerticesPerPolygon, 8, 200)
            },
            new Dictionary<string, RtpuValue>(StringComparer.Ordinal)
            {
                ["State"] = RtpuValue.FromNumber(0),
                ["Status"] = RtpuValue.FromNumber(0),
                ["Rotation"] = RtpuValue.FromNumber(0)
            });

        int nextId = 0;
        string NextId() => (nextId++).ToString("X", CultureInfo.InvariantCulture);

        HmiColor screenBg = HmiColor.TryParse(opts.ScreenBackColorHex, out HmiColor parsedBg)
            ? parsedBg
            : HmiColor.FromRgb(0, 0, 0);

        var screenItems = new List<XElement>();
        int rectIdx = 1, polyIdx = 1, polylineIdx = 1, circleIdx = 1, ellipseIdx = 1;
        int animatedBodyCount = 0;
        int detailCount = 0;

        string tagName = (opts.AppearanceTagName ?? string.Empty).Trim();

        foreach (CitectVectorShape shape in vec.Shapes)
        {
            XElement? item = BuildScreenItem(
                shape,
                NextId,
                ref rectIdx,
                ref polyIdx,
                ref polylineIdx,
                ref circleIdx,
                ref ellipseIdx,
                opts.AttachAppearanceAnimation && shape.IsFilled,
                stateMap,
                tagName);

            if (item is null)
                continue;

            screenItems.Add(item);
            if (shape.IsFilled)
                animatedBodyCount++;
            else
                detailCount++;
        }

        var layerObjectList = new XElement("ObjectList");
        if (opts.GroupShapes && screenItems.Count >= 2)
        {
            var groupObjList = new XElement("ObjectList");
            foreach (XElement si in screenItems)
                groupObjList.Add(si);

            layerObjectList.Add(new XElement("Hmi.Screen.Group",
                new XAttribute("ID", NextId()),
                new XAttribute("CompositionName", "ScreenItems"),
                new XElement("AttributeList",
                    new XElement("ObjectName", $"{screenName}_Group"),
                    new XElement("TabIndex", "-1")),
                groupObjList));
        }
        else
        {
            foreach (XElement si in screenItems)
                layerObjectList.Add(si);
        }

        string screenId = NextId();
        var screenEl = new XElement("Hmi.Screen.Screen",
            new XAttribute("ID", screenId),
            new XElement("AttributeList",
                new XElement("ActiveLayer", "0"),
                new XElement("BackColor", FormatRgb(screenBg)),
                new XElement("GridColor", "0, 0, 0"),
                new XElement("Height", screenH.ToString(CultureInfo.InvariantCulture)),
                new XElement("Name", screenName),
                new XElement("Number", Math.Max(1, opts.ScreenNumber).ToString(CultureInfo.InvariantCulture)),
                new XElement("Visible", "true"),
                new XElement("Width", screenW.ToString(CultureInfo.InvariantCulture))),
            new XElement("ObjectList",
                new XElement("MultilingualText",
                    new XAttribute("ID", NextId()),
                    new XAttribute("CompositionName", "HelpText"),
                    new XElement("ObjectList",
                        new XElement("MultilingualTextItem",
                            new XAttribute("ID", NextId()),
                            new XAttribute("CompositionName", "Items"),
                            new XElement("AttributeList",
                                new XElement("Culture", "en-US"),
                                new XElement("Text"))))),
                new XElement("Hmi.Screen.ScreenLayer",
                    new XAttribute("ID", NextId()),
                    new XAttribute("CompositionName", "Layers"),
                    new XElement("AttributeList",
                        new XElement("Index", "0"),
                        new XElement("Name"),
                        new XElement("VisibleES", "true")),
                    layerObjectList)));

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("Document",
                new XElement("Engineering", new XAttribute("version", "V20")),
                screenEl));

        string screenXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + doc.Root!.ToString(SaveOptions.None);
        string ps1 = BuildOpennessImportPowerShellScript(screenName);
        string cmd = BuildLauncherCmd(screenName);
        string md = BuildUsageGuideMarkdown(screenName, stateMap, tagName, screenItems.Count, animatedBodyCount, detailCount);

        return new TiaOpennessScreenResult(
            screenXml,
            screenName,
            ps1,
            cmd,
            md,
            screenItems.Count,
            animatedBodyCount,
            detailCount,
            vec.WidthPx,
            vec.HeightPx);
    }

    private static XElement? BuildScreenItem(
        CitectVectorShape shape,
        Func<string> nextId,
        ref int rectIdx,
        ref int polyIdx,
        ref int polylineIdx,
        ref int circleIdx,
        ref int ellipseIdx,
        bool attachAppearance,
        StateColorMap stateMap,
        string tagName)
    {
        int strokeW = Math.Clamp(shape.LineWidth, 1, 6);
        string fillRgb = FormatRgb(shape.FillColor);
        string lineRgb = FormatRgb(shape.LineColor);
        string backFillStyle = shape.IsFilled ? "Solid" : "Transparent";

        XElement? item = null;
        switch (shape.Kind)
        {
            case CitectVectorShapeKind.Rectangle when shape.Points.Count >= 2:
            {
                int x1 = Math.Min(shape.Points[0].X, shape.Points[1].X);
                int y1 = Math.Min(shape.Points[0].Y, shape.Points[1].Y);
                int w = Math.Max(1, Math.Abs(shape.Points[1].X - shape.Points[0].X));
                int h = Math.Max(1, Math.Abs(shape.Points[1].Y - shape.Points[0].Y));

                item = new XElement("Hmi.Screen.Rectangle",
                    new XAttribute("ID", nextId()),
                    new XAttribute("CompositionName", "ScreenItems"),
                    new XElement("AttributeList",
                        new XElement("BackColor", fillRgb),
                        new XElement("BackFillStyle", backFillStyle),
                        new XElement("BorderColor", lineRgb),
                        new XElement("BorderWidth", strokeW.ToString(CultureInfo.InvariantCulture)),
                        new XElement("EdgeStyle", "Solid"),
                        new XElement("Flashing", "None"),
                        new XElement("Height", h.ToString(CultureInfo.InvariantCulture)),
                        new XElement("Left", x1.ToString(CultureInfo.InvariantCulture)),
                        new XElement("ObjectName", $"Rectangle_{rectIdx++}"),
                        new XElement("RoundCornerHeight", "0"),
                        new XElement("RoundCornerWidth", "0"),
                        new XElement("TabIndex", "-1"),
                        new XElement("Top", y1.ToString(CultureInfo.InvariantCulture)),
                        new XElement("UseDesignColorSchema", "false"),
                        new XElement("Width", w.ToString(CultureInfo.InvariantCulture))));
                break;
            }

            case CitectVectorShapeKind.Ellipse when shape.Points.Count >= 2:
            {
                int x1 = Math.Min(shape.Points[0].X, shape.Points[1].X);
                int y1 = Math.Min(shape.Points[0].Y, shape.Points[1].Y);
                int w = Math.Max(2, Math.Abs(shape.Points[1].X - shape.Points[0].X));
                int h = Math.Max(2, Math.Abs(shape.Points[1].Y - shape.Points[0].Y));

                if (Math.Abs(w - h) <= 1)
                {
                    int r = Math.Max(1, Math.Min(w, h) / 2);
                    int d = r * 2;
                    item = new XElement("Hmi.Screen.Circle",
                        new XAttribute("ID", nextId()),
                        new XAttribute("CompositionName", "ScreenItems"),
                        new XElement("AttributeList",
                            new XElement("BackColor", fillRgb),
                            new XElement("BackFillStyle", backFillStyle),
                            new XElement("BorderColor", lineRgb),
                            new XElement("BorderWidth", strokeW.ToString(CultureInfo.InvariantCulture)),
                            new XElement("EdgeStyle", "Solid"),
                            new XElement("Flashing", "None"),
                            new XElement("Height", d.ToString(CultureInfo.InvariantCulture)),
                            new XElement("Left", x1.ToString(CultureInfo.InvariantCulture)),
                            new XElement("ObjectName", $"Circle_{circleIdx++}"),
                            new XElement("Radius", r.ToString(CultureInfo.InvariantCulture)),
                            new XElement("TabIndex", "-1"),
                            new XElement("Top", y1.ToString(CultureInfo.InvariantCulture)),
                            new XElement("UseDesignColorSchema", "false"),
                            new XElement("Width", d.ToString(CultureInfo.InvariantCulture))));
                }
                else
                {
                    int rw = Math.Max(1, w / 2);
                    int rh = Math.Max(1, h / 2);
                    item = new XElement("Hmi.Screen.Ellipse",
                        new XAttribute("ID", nextId()),
                        new XAttribute("CompositionName", "ScreenItems"),
                        new XElement("AttributeList",
                            new XElement("BackColor", fillRgb),
                            new XElement("BackFillStyle", backFillStyle),
                            new XElement("BorderColor", lineRgb),
                            new XElement("BorderWidth", strokeW.ToString(CultureInfo.InvariantCulture)),
                            new XElement("EdgeStyle", "Solid"),
                            new XElement("Flashing", "None"),
                            new XElement("Height", (rh * 2).ToString(CultureInfo.InvariantCulture)),
                            new XElement("Left", x1.ToString(CultureInfo.InvariantCulture)),
                            new XElement("ObjectName", $"Ellipse_{ellipseIdx++}"),
                            new XElement("RadiusHeight", rh.ToString(CultureInfo.InvariantCulture)),
                            new XElement("RadiusWidth", rw.ToString(CultureInfo.InvariantCulture)),
                            new XElement("TabIndex", "-1"),
                            new XElement("Top", y1.ToString(CultureInfo.InvariantCulture)),
                            new XElement("UseDesignColorSchema", "false"),
                            new XElement("Width", (rw * 2).ToString(CultureInfo.InvariantCulture))));
                }
                break;
            }

            case CitectVectorShapeKind.ClosedPolygon:
            {
                List<(int X, int Y)> pts = DeduplicatePolygonPoints(shape.Points);
                if (pts.Count < 3)
                    return null;

                var (minX, minY, w, h) = ComputeBounds(pts);
                item = new XElement("Hmi.Screen.Polygon",
                    new XAttribute("ID", nextId()),
                    new XAttribute("CompositionName", "ScreenItems"),
                    new XElement("AttributeList",
                        new XElement("BackColor", fillRgb),
                        new XElement("BackFillStyle", backFillStyle),
                        new XElement("BorderColor", lineRgb),
                        new XElement("BorderWidth", strokeW.ToString(CultureInfo.InvariantCulture)),
                        new XElement("EdgeStyle", "Solid"),
                        new XElement("Flashing", "None"),
                        new XElement("Height", h.ToString(CultureInfo.InvariantCulture)),
                        new XElement("Left", minX.ToString(CultureInfo.InvariantCulture)),
                        new XElement("ObjectName", $"Polygon_{polyIdx++}"),
                        new XElement("Points", FormatWinCcPoints(pts)),
                        new XElement("TabIndex", "-1"),
                        new XElement("Top", minY.ToString(CultureInfo.InvariantCulture)),
                        new XElement("UseDesignColorSchema", "false"),
                        new XElement("Width", w.ToString(CultureInfo.InvariantCulture))));
                break;
            }

            case CitectVectorShapeKind.Line:
            case CitectVectorShapeKind.OpenPolyline:
            {
                List<(int X, int Y)> pts = DeduplicatePolylinePoints(shape.Points);
                if (pts.Count < 2)
                    return null;

                var (minX, minY, w, h) = ComputeBounds(pts);
                item = new XElement("Hmi.Screen.Polyline",
                    new XAttribute("ID", nextId()),
                    new XAttribute("CompositionName", "ScreenItems"),
                    new XElement("AttributeList",
                        new XElement("BackColor", "255, 255, 255"),
                        new XElement("Color", lineRgb),
                        new XElement("EndStyle", "NoEnd"),
                        new XElement("FillStyle", "Transparent"),
                        new XElement("Flashing", "None"),
                        new XElement("Height", h.ToString(CultureInfo.InvariantCulture)),
                        new XElement("Left", minX.ToString(CultureInfo.InvariantCulture)),
                        new XElement("LineEndShapeStyle", "Round"),
                        new XElement("LineWidth", strokeW.ToString(CultureInfo.InvariantCulture)),
                        new XElement("ObjectName", $"Polyline_{polylineIdx++}"),
                        new XElement("Points", FormatWinCcPoints(pts)),
                        new XElement("StartStyle", "NoEnd"),
                        new XElement("Style", "Solid"),
                        new XElement("TabIndex", "-1"),
                        new XElement("Top", minY.ToString(CultureInfo.InvariantCulture)),
                        new XElement("UseDesignColorSchema", "false"),
                        new XElement("Width", w.ToString(CultureInfo.InvariantCulture))));
                break;
            }
        }

        if (item is not null && attachAppearance && stateMap.Rules.Count > 0)
        {
            item.Add(new XElement("ObjectList",
                BuildRangeAppearanceAnimation(stateMap, tagName, nextId)));
        }

        return item;
    }

    private static XElement BuildRangeAppearanceAnimation(StateColorMap map, string tagName, Func<string> nextId)
    {
        var animChildren = new XElement("ObjectList");

        var triggerEl = new XElement("Hmi.Dynamic.TagElementTrigger",
            new XAttribute("ID", nextId()),
            new XAttribute("CompositionName", "RangeTag"));
        if (!string.IsNullOrWhiteSpace(tagName))
        {
            triggerEl.Add(new XElement("LinkList",
                new XElement("Tag",
                    new XAttribute("TargetID", "@OpenLink"),
                    new XElement("Name", tagName))));
        }
        animChildren.Add(triggerEl);

        foreach (StateColorRule rule in map.Rules.OrderBy(r => r.Value))
        {
            HmiColor backColor = HmiColor.TryParse(rule.NormalizedFillHex, out HmiColor bc)
                ? bc
                : HmiColor.FromRgb(192, 192, 192);
            HmiColor foreColor = rule.Flashes && HmiColor.TryParse(rule.FlashAltColorHex!, out HmiColor fc)
                ? fc
                : HmiColor.FromRgb(0, 0, 0);

            string valStr = rule.Value.ToString(CultureInfo.InvariantCulture);
            animChildren.Add(new XElement("Hmi.Dynamic.Range",
                new XAttribute("ID", nextId()),
                new XAttribute("CompositionName", "RangeValues"),
                new XElement("AttributeList",
                    new XElement("BackColor", FormatRgb(backColor)),
                    new XElement("FlashingType", rule.Flashes ? "Medium" : "No"),
                    new XElement("ForeColor", FormatRgb(foreColor)),
                    new XElement("LowerLimit", valStr),
                    new XElement("UpperLimit", valStr))));
        }

        return new XElement("Hmi.Dynamic.RangeAppearanceAnimation",
            new XAttribute("ID", nextId()),
            new XAttribute("CompositionName", "Animations"),
            new XElement("AttributeList",
                new XElement("Name", "RangeAppearanceAnimation")),
            animChildren);
    }

    private static string StripOverlayGroups(string xml)
    {
        try
        {
            XDocument doc = RtpuSvgSimulator.ParseXmlSafely(xml);
            XElement? root = doc.Root;
            if (root is null)
                return xml;

            root.Descendants()
                .Where(e =>
                {
                    string? id = e.Attribute("id")?.Value;
                    return string.Equals(id, "isa-status-badges", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(id, "equipment-label", StringComparison.OrdinalIgnoreCase);
                })
                .ToList()
                .ForEach(e => e.Remove());

            return doc.ToString(SaveOptions.None);
        }
        catch
        {
            return xml;
        }
    }

    private static List<(int X, int Y)> DeduplicatePolylinePoints(IReadOnlyList<(int X, int Y)> raw)
    {
        var list = new List<(int X, int Y)>(raw.Count);
        foreach (var pt in raw)
        {
            if (list.Count == 0 || list[^1] != pt)
                list.Add(pt);
        }
        return list;
    }

    private static List<(int X, int Y)> DeduplicatePolygonPoints(IReadOnlyList<(int X, int Y)> raw)
    {
        List<(int X, int Y)> list = DeduplicatePolylinePoints(raw);
        while (list.Count > 1 && list[^1] == list[0])
            list.RemoveAt(list.Count - 1);
        return list;
    }

    private static (int MinX, int MinY, int Width, int Height) ComputeBounds(IReadOnlyList<(int X, int Y)> pts)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (var (x, y) in pts)
        {
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }
        // Portal V20 enforces exact Width = maxX - minX and Height = maxY - minY against Points_EOM
        // (including 0 for strictly horizontal or vertical polylines).
        return (minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY));
    }

    private static string FormatWinCcPoints(IReadOnlyList<(int X, int Y)> pts)
    {
        var sb = new StringBuilder(pts.Count * 22);
        foreach (var (x, y) in pts)
        {
            sb.Append("<Item>")
              .Append(x.ToString(CultureInfo.InvariantCulture))
              .Append(", ")
              .Append(y.ToString(CultureInfo.InvariantCulture))
              .Append("</Item>");
        }
        return sb.ToString();
    }

    private static string FormatRgb(HmiColor c) =>
        $"{c.R.ToString(CultureInfo.InvariantCulture)}, {c.G.ToString(CultureInfo.InvariantCulture)}, {c.B.ToString(CultureInfo.InvariantCulture)}";

    public static string SanitizeScreenName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "ScadaEquipment";

        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
                sb.Append(ch);
            else if (ch is '-' or ' ' or '.')
                sb.Append('_');
        }

        string s = sb.ToString().Trim('_');
        if (string.IsNullOrEmpty(s))
            return "ScadaEquipment";
        if (char.IsDigit(s[0]))
            s = "Eq_" + s;
        return s.Length <= 64 ? s : s[..64];
    }

    public static string BuildOpennessImportPowerShellScript(string screenName)
    {
        string safe = SanitizeScreenName(screenName);
        return $$"""
            # ScadaGraphics.Studio — TIA Portal V20 Openness Native Vector Screen Importer
            # Imports {{safe}}_screen.xml (native Polygon/Rectangle/Circle/Ellipse/Polyline + Animations -> Appearance)
            # into the open TIA Portal V20 project (reusing or creating a staging TP1200 Comfort HMI device)
            # so you can Ctrl+A -> Ctrl+C -> Ctrl+V straight into any WinCC RT Professional Faceplate.
            param(
                [string]$XmlPath = (Join-Path $PSScriptRoot "{{safe}}_screen.xml"),
                [string]$StagingDeviceName = "ScadaGraphics_Staging_HMI",
                [string]$FolderName = "ScadaGraphics_Vectors"
            )

            $ErrorActionPreference = "Stop"

            if (-not (Test-Path $XmlPath)) {
                throw "Openness screen XML not found: $XmlPath"
            }

            # Locate Siemens.Engineering.dll across Portal V20 / V19 / V18 / V17
            $apiCandidates = @(
                "C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20\Siemens.Engineering.dll",
                "C:\Program Files\Siemens\Automation\Portal V19\PublicAPI\V19\Siemens.Engineering.dll",
                "C:\Program Files\Siemens\Automation\Portal V18\PublicAPI\V18\Siemens.Engineering.dll",
                "C:\Program Files\Siemens\Automation\Portal V17\PublicAPI\V17\Siemens.Engineering.dll"
            )
            $engDll = $apiCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
            if (-not $engDll) {
                throw "Siemens.Engineering.dll not found under C:\Program Files\Siemens\Automation\Portal V*\PublicAPI\."
            }

            [System.Reflection.Assembly]::LoadFrom($engDll) | Out-Null

            $cs = @"
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Linq;
            using System.Xml.Linq;
            using Siemens.Engineering;
            using Siemens.Engineering.HW;
            using Siemens.Engineering.HW.Features;
            using Siemens.Engineering.Hmi;
            using Siemens.Engineering.Hmi.Screen;

            public static class ScadaTiaOpennessImporter
            {
                private const string StagingOrderNumber = "{{DefaultStagingPanelOrderNumber}}";

                public static string ImportToRunningTia(string xmlPath, string stagingDeviceName, string folderName)
                {
                    IList<TiaPortalProcess> procs = TiaPortal.GetProcesses();
                    if (procs == null || procs.Count == 0)
                        throw new InvalidOperationException("No running TIA Portal instance found. Open your TIA Portal project first.");

                    TiaPortalProcess proc = procs.FirstOrDefault(p => p.ProjectPath != null) ?? procs[0];
                    TiaPortal tia = proc.Attach();
                    if (tia.Projects.Count == 0)
                        throw new InvalidOperationException("No open project found in the running TIA Portal instance.");

                    Project proj = tia.Projects[0];
                    HmiTarget hmi = FindComfortOrAdvancedHmi(proj, stagingDeviceName);
                    bool createdStaging = false;

                    if (hmi == null)
                    {
                        Device dev = proj.Devices.CreateWithItem(StagingOrderNumber, stagingDeviceName, stagingDeviceName);
                        hmi = ExtractHmiTarget(dev);
                        createdStaging = true;
                    }

                    if (hmi == null)
                        throw new InvalidOperationException("Could not resolve a WinCC Comfort/Advanced HmiTarget in the open TIA Portal project.");

                    // Prepare XML with a unique screen number (and matching existing screen dimensions if reusing a non-TP1200 HMI)
                    XDocument xdoc = XDocument.Load(xmlPath);
                    XElement scrEl = xdoc.Descendants("Hmi.Screen.Screen").FirstOrDefault();
                    if (scrEl == null)
                        throw new InvalidDataException("XML does not contain <Hmi.Screen.Screen>.");

                    XElement attrs = scrEl.Element("AttributeList");
                    string screenName = attrs != null && attrs.Element("Name") != null ? attrs.Element("Name").Value : Path.GetFileNameWithoutExtension(xmlPath);

                    int nextNum = FindUniqueScreenNumber(hmi, screenName);
                    if (attrs != null && attrs.Element("Number") != null)
                        attrs.Element("Number").Value = nextNum.ToString();

                    // Match target HMI device screen resolution if another Comfort panel already exists
                    Screen existingSample = GetAllScreens(hmi).FirstOrDefault();
                    if (existingSample != null && attrs != null)
                    {
                        try
                        {
                            int devW = Convert.ToInt32(existingSample.GetAttribute("Width"));
                            int devH = Convert.ToInt32(existingSample.GetAttribute("Height"));
                            if (devW > 0 && devH > 0)
                            {
                                if (attrs.Element("Width") != null) attrs.Element("Width").Value = devW.ToString();
                                if (attrs.Element("Height") != null) attrs.Element("Height").Value = devH.ToString();
                            }
                        }
                        catch { }
                    }

                    string tempXml = Path.Combine(Path.GetTempPath(), "scada_openness_" + Guid.NewGuid().ToString("N") + ".xml");
                    try
                    {
                        xdoc.Save(tempXml);
                        ScreenUserFolder folder = hmi.ScreenFolder.Folders.Find(folderName);
                        if (folder == null)
                            folder = hmi.ScreenFolder.Folders.Create(folderName);

                        folder.Screens.Import(new FileInfo(tempXml), ImportOptions.Override);
                        return string.Format("IMPORTED_OK|{0}|{1}|{2}|{3}",
                            hmi.Name, folderName, screenName, createdStaging ? "CREATED_STAGING_HMI" : "REUSED_HMI");
                    }
                    finally
                    {
                        try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
                    }
                }

                private static HmiTarget FindComfortOrAdvancedHmi(Project proj, string preferredName)
                {
                    HmiTarget fallback = null;
                    foreach (Device d in proj.Devices)
                    {
                        HmiTarget t = ExtractSupportedComfortOrAdvancedHmiTarget(d);
                        if (t == null) continue;
                        if (string.Equals(d.Name, preferredName, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(t.Name, preferredName, StringComparison.OrdinalIgnoreCase))
                            return t;
                        if (fallback == null)
                            fallback = t;
                    }
                    return fallback;
                }

                private static HmiTarget ExtractHmiTarget(Device dev)
                {
                    foreach (DeviceItem di in dev.DeviceItems)
                    {
                        SoftwareContainer sc = di.GetService<SoftwareContainer>();
                        if (sc != null)
                        {
                            HmiTarget t = sc.Software as HmiTarget;
                            if (t != null) return t;
                        }
                    }
                    return null;
                }

                private static HmiTarget ExtractSupportedComfortOrAdvancedHmiTarget(Device dev)
                {
                    // Skip WinCC RT Professional (PC Station) targets because Openness Screen.Import
                    // is supported only on Comfort / Basic / Mobile / WinCC RT Advanced HMI devices.
                    bool looksLikeComfortOrAdvanced = false;
                    foreach (DeviceItem di in dev.DeviceItems)
                    {
                        string tid = di.TypeIdentifier ?? string.Empty;
                        if (tid.IndexOf("6AV2 12", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tid.IndexOf("6AV2 104", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tid.IndexOf("6AV2 123", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tid.IndexOf("6AV2 124", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            tid.IndexOf("6AV2 125", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            looksLikeComfortOrAdvanced = true;
                            break;
                        }
                    }
                    return looksLikeComfortOrAdvanced ? ExtractHmiTarget(dev) : null;
                }

                private static List<Screen> GetAllScreens(HmiTarget hmi)
                {
                    var list = new List<Screen>();
                    CollectScreens(hmi.ScreenFolder, list);
                    return list;
                }

                private static void CollectScreens(ScreenFolder folder, List<Screen> acc)
                {
                    foreach (Screen s in folder.Screens) acc.Add(s);
                    foreach (ScreenUserFolder sub in folder.Folders) CollectScreens(sub, acc);
                }

                private static int GetScreenNumber(Screen s)
                {
                    try
                    {
                        object v = s.GetAttribute("Number");
                        return v != null ? Convert.ToInt32(v) : 0;
                    }
                    catch
                    {
                        return 0;
                    }
                }

                private static int FindUniqueScreenNumber(HmiTarget hmi, string targetName)
                {
                    var used = new HashSet<int>();
                    foreach (Screen s in GetAllScreens(hmi))
                    {
                        int num = GetScreenNumber(s);
                        if (string.Equals(s.Name, targetName, StringComparison.OrdinalIgnoreCase) && num > 0)
                            return num;
                        if (num > 0)
                            used.Add(num);
                    }
                    int candidate = 1;
                    while (used.Contains(candidate)) candidate++;
                    return candidate;
                }
            }
            "@

            Add-Type -TypeDefinition $cs -ReferencedAssemblies @($engDll, "System.Xml.Linq.dll", "System.Xml.dll", "System.Core.dll")
            $result = [ScadaTiaOpennessImporter]::ImportToRunningTia($XmlPath, $StagingDeviceName, $FolderName)
            Write-Output $result
            """;
    }

    private static string BuildLauncherCmd(string screenName)
    {
        string safe = SanitizeScreenName(screenName);
        return $"""
            @echo off
            setlocal
            echo Importing native WinCC vector screen "{safe}" into running TIA Portal via Openness...
            C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0{safe}_import_tia.ps1"
            if errorlevel 1 (
                echo.
                echo [ERROR] Openness import failed. Ensure TIA Portal is open with a project and your Windows user is in the "Siemens TIA Openness" group.
                pause
                exit /b 1
            )
            echo.
            echo [OK] Screen imported! Open it in TIA Portal, press Ctrl+A then Ctrl+C, and Ctrl+V into your WinCC RT Professional Faceplate.
            pause
            """;
    }

    private static string BuildUsageGuideMarkdown(
        string screenName,
        StateColorMap stateMap,
        string tagName,
        int totalShapes,
        int animatedBodies,
        int detailShapes)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Native WinCC Vector Screen (TIA Portal V20 Openness) — {screenName}");
        sb.AppendLine();
        sb.AppendLine($"- **Total native WinCC shapes:** `{totalShapes}` (`{animatedBodies}` filled body shape(s) with pre-wired `Animations -> Display -> Appearance`, `{detailShapes}` transparent CAD detail linework shapes)");
        sb.AppendLine($"- **State Map:** `{stateMap.Name}` ({stateMap.Rules.Count} rules with native `FlashingType = Medium/No`)");
        sb.AppendLine($"- **Pre-assigned Appearance Tag:** `{(string.IsNullOrWhiteSpace(tagName) ? "(unassigned)" : tagName)}`");
        sb.AppendLine();
        sb.AppendLine("## How to Bring Into a WinCC RT Professional V20 Faceplate");
        sb.AppendLine($"1. Run `{screenName}_import_tia.cmd` (or click **Send Vectors to TIA** inside `ScadaGraphics.Studio`) while your TIA Portal V20 project is open.");
        sb.AppendLine("2. Approve the TIA Portal Openness access prompt (**Yes to all**).");
        sb.AppendLine($"3. In TIA Portal Project Tree, open **`ScadaGraphics_Staging_HMI -> Screens -> ScadaGraphics_Vectors -> {screenName}`**.");
        sb.AppendLine("4. Press **`Ctrl+A` → `Ctrl+C`**, switch to your **WinCC RT Professional Faceplate**, and press **`Ctrl+V`**.");
        sb.AppendLine("5. Select the filled body `Polygon` → **`Animations → Display → Appearance`** → link your Faceplate UDT `Status` tag. All ranges and native `Flashing: Medium` rules are already configured.");
        sb.AppendLine("6. *(Optional)* Delete the temporary `ScadaGraphics_Staging_HMI` device from your project once you finish importing equipment graphics.");
        return sb.ToString();
    }
}

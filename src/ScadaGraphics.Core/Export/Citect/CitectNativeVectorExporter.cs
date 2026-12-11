using System.Globalization;
using System.Text;
using System.Xml.Linq;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Export.Citect;

public enum CitectVectorShapeKind
{
    Rectangle,
    Ellipse,
    ClosedPolygon,
    OpenPolyline,
    Line,
    Text
}

public sealed record CitectVectorShape(
    CitectVectorShapeKind Kind,
    IReadOnlyList<(int X, int Y)> Points,
    bool IsFilled,
    HmiColor FillColor,
    HmiColor LineColor,
    int LineWidth,
    string? Text = null,
    int FontSize = 10,
    double AreaPx = 0);

public sealed class CitectNativeVectorOptions
{
    /// <summary>Target bounding size in Citect page pixels (preserves aspect ratio).</summary>
    public int TargetSizePx { get; set; } = 260;

    /// <summary>Top-left X coordinate (pixels) where the vector symbol is placed on the active Citect page/symbol.</summary>
    public int OriginX { get; set; } = 120;

    /// <summary>Top-left Y coordinate (pixels) where the vector symbol is placed on the active Citect page/symbol.</summary>
    public int OriginY { get; set; } = 120;

    /// <summary>Groups all drawn native Citect vector objects via <c>PageGroupSelectedObjects</c>.</summary>
    public bool GroupShapes { get; set; } = true;

    /// <summary>
    /// Automatically enables <c>AttributeSetFill = 1</c> on closed vector loops (e.g., AutoCAD wireframes)
    /// so Citect Graphics Builder unlocks <c>Fill -&gt; Color (On/off, Multi-state, Array, Threshold)</c> immediately.
    /// </summary>
    public bool AutoFillClosedWireframes { get; set; } = true;

    /// <summary>Default fill color applied to closed wireframe contours when <see cref="AutoFillClosedWireframes"/> is true.</summary>
    public HmiColor DefaultWireframeFillColor { get; set; } = HmiColor.FromRgb(152, 162, 173);

    /// <summary>Include SVG text labels via <c>DrawText</c>.</summary>
    public bool IncludeText { get; set; } = true;

    /// <summary>Minimum bounding-box span (pixels) to emit; culls invisible 1px CAD fasteners/dots.</summary>
    public int MinShapeSizePx { get; set; } = 2;

    /// <summary>Upper bound on native Citect objects drawn per symbol to keep Graphics Builder responsive.</summary>
    public int MaxShapes { get; set; } = 450;

    /// <summary>Maximum vertices per Citect polygon call to stay safely within Citect's polygon vertex buffer.</summary>
    public int MaxVerticesPerPolygon { get; set; } = 96;

    /// <summary>
    /// Optional Citect digital expression (e.g., <c>M101_RUN</c>) bound to native <c>Fill -&gt; Color (On/Off)</c>
    /// on the resulting group/shapes via <c>PropertiesFillColourPut</c>.
    /// </summary>
    public string? FillOnOffExpression { get; set; }
}

public sealed record CitectNativeVectorResult(
    string VbScript,
    string LauncherCmd,
    IReadOnlyList<CitectVectorShape> Shapes,
    int WidthPx,
    int HeightPx,
    int FilledShapeCount,
    int OpenShapeCount,
    int SkippedShapeCount);

/// <summary>
/// Converts any standard <c>.svg</c> or Siemens <c>.svghmi</c> drawing (built-in catalog or AutoCAD <c>.dwg/.dxf</c> crop)
/// into <b>100% native, editable Classic Citect SCADA vector primitives</b> (<c>DrawRectangle</c>, <c>DrawEllipse</c>,
/// <c>DrawPolygonStart/Line/End</c>, <c>DrawLine</c>, <c>DrawText</c>, <c>PageGroupSelectedObjects</c>) targeting
/// Citect's official <c>IGraphicsBuilder2</c> (<c>ctdraw32.tlb</c>) COM interface — NOT static bitmaps — so Citect's
/// <c>Fill -&gt; Color</c> (<c>On/off</c>, <c>Multi-state</c>, <c>Array</c>, <c>Threshold</c>, <c>Gradient</c>) works natively.
/// </summary>
public static class CitectNativeVectorExporter
{
    private const int MaxUseDepth = 8;

    private sealed record InheritedStyle(
        HmiColor? Fill,
        bool HasFill,
        HmiColor? Stroke,
        double StrokeWidth,
        double FontSize);

    private sealed class ExtractionContext
    {
        public Dictionary<string, HmiColor> Gradients { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, XElement> ElementsById { get; init; } = new(StringComparer.Ordinal);
        public List<CitectVectorShape> Shapes { get; } = [];
        public CitectNativeVectorOptions Options { get; init; } = new();
    }

    public static CitectNativeVectorResult Export(
        string svgOrSvgHmiXml,
        string symbolName,
        CitectNativeVectorOptions? options = null,
        IReadOnlyDictionary<string, RtpuValue>? paramOverrides = null)
    {
        if (string.IsNullOrWhiteSpace(svgOrSvgHmiXml))
            throw new ArgumentException("Input SVG/SVGHMI XML is empty.", nameof(svgOrSvgHmiXml));

        CitectNativeVectorOptions opts = options ?? new CitectNativeVectorOptions();
        int targetSize = Math.Clamp(opts.TargetSizePx, 24, 2000);
        int maxShapes = Math.Clamp(opts.MaxShapes, 10, 4000);
        int maxVerts = Math.Clamp(opts.MaxVerticesPerPolygon, 8, 250);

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

        string evaluatedSvg = RtpuSvgSimulator.EvaluateToStandardSvg(preparedXml, paramOverrides);
        XDocument doc = RtpuSvgSimulator.ParseXmlSafely(evaluatedSvg);
        XElement root = doc.Root ?? throw new InvalidDataException("SVG document has no root element.");

        var (vbX, vbY, vbW, vbH) = ParseViewBox(root);
        double scale = Math.Min(targetSize / Math.Max(1e-3, vbW), targetSize / Math.Max(1e-3, vbH));
        int outW = Math.Max(16, (int)Math.Round(vbW * scale));
        int outH = Math.Max(16, (int)Math.Round(vbH * scale));

        AffineMatrix2D rootMatrix = AffineMatrix2D.Multiply(
            AffineMatrix2D.Translate(opts.OriginX, opts.OriginY),
            AffineMatrix2D.Multiply(
                AffineMatrix2D.Scale(scale, scale),
                AffineMatrix2D.Translate(-vbX, -vbY)));

        var ctx = new ExtractionContext
        {
            Gradients = CollectGradientFallbackColors(root),
            ElementsById = CollectElementsById(root),
            Options = opts
        };

        var defaultStyle = new InheritedStyle(
            Fill: HmiColor.FromRgb(0, 0, 0),
            HasFill: true,
            Stroke: null,
            StrokeWidth: 1.0,
            FontSize: 12.0);

        InheritedStyle rootStyle = ResolveStyle(root, ParseInlineStyle(root.Attribute("style")?.Value), defaultStyle, ctx.Gradients);
        TraverseChildren(root, rootMatrix, rootStyle, ctx, useDepth: 0);

        // Apply budget & clean z-order:
        //  1) Larger closed filled shapes first (back-to-front so inner panels sit cleanly on top of outer body)
        //  2) Open detail lines/polylines on top
        //  3) Text labels last
        List<CitectVectorShape> closedShapes = ctx.Shapes.Where(s => s.Kind is CitectVectorShapeKind.Rectangle or CitectVectorShapeKind.Ellipse or CitectVectorShapeKind.ClosedPolygon).ToList();
        List<CitectVectorShape> openShapes = ctx.Shapes.Where(s => s.Kind is CitectVectorShapeKind.Line or CitectVectorShapeKind.OpenPolyline).ToList();
        List<CitectVectorShape> textShapes = ctx.Shapes.Where(s => s.Kind == CitectVectorShapeKind.Text).ToList();

        int skipped = 0;
        var finalShapes = new List<CitectVectorShape>(Math.Min(ctx.Shapes.Count, maxShapes));

        if (ctx.Shapes.Count <= maxShapes)
        {
            finalShapes.AddRange(closedShapes.OrderByDescending(s => s.AreaPx));
            finalShapes.AddRange(openShapes);
            finalShapes.AddRange(textShapes);
        }
        else
        {
            // Keep up to 65% budget for largest closed filled shapes (for crisp Fill->Color), remainder for largest open detail lines & text
            int closedBudget = Math.Min(closedShapes.Count, (int)(maxShapes * 0.65));
            int textBudget = Math.Min(textShapes.Count, Math.Max(0, Math.Min(20, maxShapes - closedBudget)));
            int openBudget = Math.Max(0, maxShapes - closedBudget - textBudget);

            var keptClosed = closedShapes.OrderByDescending(s => s.AreaPx).Take(closedBudget).ToList();
            var keptOpen = openShapes.OrderByDescending(s => s.AreaPx).Take(openBudget).ToList();
            var keptText = textShapes.Take(textBudget).ToList();

            skipped = (closedShapes.Count - keptClosed.Count) + (openShapes.Count - keptOpen.Count) + (textShapes.Count - keptText.Count);
            finalShapes.AddRange(keptClosed);
            finalShapes.AddRange(keptOpen);
            finalShapes.AddRange(keptText);
        }

        // Enforce vertex cap per polygon safely
        for (int i = 0; i < finalShapes.Count; i++)
        {
            CitectVectorShape sh = finalShapes[i];
            if (sh.Kind is CitectVectorShapeKind.ClosedPolygon or CitectVectorShapeKind.OpenPolyline &&
                sh.Points.Count > maxVerts)
            {
                finalShapes[i] = sh with { Points = DecimatePoints(sh.Points, maxVerts) };
            }
        }

        int filledCount = finalShapes.Count(s => s.IsFilled);
        int openCount = finalShapes.Count(s => !s.IsFilled && s.Kind != CitectVectorShapeKind.Text);

        string safeName = SanitizeLabel(symbolName);
        string vbs = BuildVbScript(safeName, finalShapes, outW, outH, skipped, opts);
        string cmd = BuildLauncherCmd();

        return new CitectNativeVectorResult(vbs, cmd, finalShapes, outW, outH, filledCount, openCount, skipped);
    }

    private static string BuildVbScript(
        string symbolName,
        IReadOnlyList<CitectVectorShape> shapes,
        int widthPx,
        int heightPx,
        int skippedCount,
        CitectNativeVectorOptions opts)
    {
        var sb = new StringBuilder(Math.Max(2048, shapes.Count * 96));
        sb.AppendLine("' ===========================================================================");
        sb.AppendLine($"' ScadaGraphics.Studio - Classic Citect Native Vector Script ({symbolName})");
        sb.AppendLine($"' Native IGraphicsBuilder2 objects: {shapes.Count} ({shapes.Count(s => s.IsFilled)} filled for Fill->Color, {skippedCount} tiny/excess culled)");
        sb.AppendLine($"' Footprint: {widthPx}x{heightPx} px at ({opts.OriginX}, {opts.OriginY})");
        sb.AppendLine("' Run via 32-bit C:\\Windows\\SysWOW64\\cscript.exe (same Admin level as Citect).");
        sb.AppendLine("' ===========================================================================");
        sb.AppendLine("Option Explicit");
        sb.AppendLine();
        sb.AppendLine("Dim gb, prevAutoProp, activePage, drawnCount");
        sb.AppendLine("Dim ans()");
        sb.AppendLine("drawnCount = 0");
        sb.AppendLine();
        sb.AppendLine("On Error Resume Next");
        sb.AppendLine("Set gb = GetObject(, \"GraphicsBuilder.Application\")");
        sb.AppendLine("If Err.Number <> 0 Or gb Is Nothing Then");
        sb.AppendLine("    Err.Clear");
        sb.AppendLine("    Set gb = CreateObject(\"GraphicsBuilder.Application\")");
        sb.AppendLine("End If");
        sb.AppendLine("If Err.Number <> 0 Or gb Is Nothing Then");
        sb.AppendLine("    WScript.Echo \"ERROR: Could not connect to Citect Graphics Builder (\" & Err.Number & \": \" & Err.Description & \").\"");
        sb.AppendLine("    WScript.Echo \"Tip: Keep Citect Graphics Builder open (close any Properties dialog) and run via 32-bit SysWOW64\\cscript.exe as Administrator if Citect is elevated.\"");
        sb.AppendLine("    WScript.Quit 1");
        sb.AppendLine("End If");
        sb.AppendLine();
        sb.AppendLine("activePage = gb.PageName");
        sb.AppendLine("If Err.Number <> 0 Or Len(Trim(CStr(activePage))) = 0 Then");
        sb.AppendLine("    WScript.Echo \"ERROR: No active Page or Symbol is open in Citect Graphics Builder. Open a Page or File -> New -> Symbol first.\"");
        sb.AppendLine("    WScript.Quit 2");
        sb.AppendLine("End If");
        sb.AppendLine("prevAutoProp = gb.OptionDisplayPropertiesOnNew");
        sb.AppendLine("gb.OptionDisplayPropertiesOnNew = False");
        sb.AppendLine("Err.Clear");
        sb.AppendLine("On Error GoTo 0");
        sb.AppendLine();
        sb.AppendLine("Sub RecordAN()");
        sb.AppendLine("    On Error Resume Next");
        sb.AppendLine("    Dim an");
        sb.AppendLine("    an = gb.AttributeAN");
        sb.AppendLine("    If Err.Number = 0 And an > 0 Then");
        sb.AppendLine("        ReDim Preserve ans(drawnCount)");
        sb.AppendLine("        ans(drawnCount) = an");
        sb.AppendLine("        drawnCount = drawnCount + 1");
        sb.AppendLine("    End If");
        sb.AppendLine("    Err.Clear");
        sb.AppendLine("End Sub");
        sb.AppendLine();
        sb.AppendLine("Sub AddRect(x1, y1, x2, y2, isFill, fillRgb, lineRgb, lw)");
        sb.AppendLine("    On Error Resume Next");
        sb.AppendLine("    gb.DrawRectangle x1, y1, x2, y2");
        sb.AppendLine("    gb.AttributeLineWidth = lw");
        sb.AppendLine("    gb.AttributeLineOnColourEx = lineRgb");
        sb.AppendLine("    If isFill Then");
        sb.AppendLine("        gb.AttributeSetFill = 1");
        sb.AppendLine("        gb.AttributeFillOnColourEx = fillRgb");
        sb.AppendLine("    Else");
        sb.AppendLine("        gb.AttributeSetFill = 0");
        sb.AppendLine("    End If");
        sb.AppendLine("    RecordAN");
        sb.AppendLine("End Sub");
        sb.AppendLine();
        sb.AppendLine("Sub AddEllipse(x1, y1, x2, y2, isFill, fillRgb, lineRgb, lw)");
        sb.AppendLine("    On Error Resume Next");
        sb.AppendLine("    gb.DrawEllipse x1, y1, x2, y2");
        sb.AppendLine("    gb.AttributeLineWidth = lw");
        sb.AppendLine("    gb.AttributeLineOnColourEx = lineRgb");
        sb.AppendLine("    If isFill Then");
        sb.AppendLine("        gb.AttributeSetFill = 1");
        sb.AppendLine("        gb.AttributeFillOnColourEx = fillRgb");
        sb.AppendLine("    Else");
        sb.AppendLine("        gb.AttributeSetFill = 0");
        sb.AppendLine("    End If");
        sb.AppendLine("    RecordAN");
        sb.AppendLine("End Sub");
        sb.AppendLine();
        sb.AppendLine("Sub AddLine(x1, y1, x2, y2, lineRgb, lw)");
        sb.AppendLine("    On Error Resume Next");
        sb.AppendLine("    gb.DrawLine x1, y1, x2, y2");
        sb.AppendLine("    gb.AttributeLineWidth = lw");
        sb.AppendLine("    gb.AttributeLineOnColourEx = lineRgb");
        sb.AppendLine("    RecordAN");
        sb.AppendLine("End Sub");
        sb.AppendLine();
        sb.AppendLine("Sub AddPoly(pts, isOpen, isFill, fillRgb, lineRgb, lw)");
        sb.AppendLine("    On Error Resume Next");
        sb.AppendLine("    Dim i");
        sb.AppendLine("    gb.DrawPolygonStart pts(0), pts(1)");
        sb.AppendLine("    For i = 2 To UBound(pts) Step 2");
        sb.AppendLine("        gb.DrawPolygonLine pts(i), pts(i + 1)");
        sb.AppendLine("    Next");
        sb.AppendLine("    gb.DrawPolygonEnd");
        sb.AppendLine("    gb.AttributeLineWidth = lw");
        sb.AppendLine("    gb.AttributeLineOnColourEx = lineRgb");
        sb.AppendLine("    If isOpen Then");
        sb.AppendLine("        gb.AttributePolygonOpen = 1");
        sb.AppendLine("        gb.AttributeSetFill = 0");
        sb.AppendLine("    Else");
        sb.AppendLine("        gb.AttributePolygonOpen = 0");
        sb.AppendLine("        If isFill Then");
        sb.AppendLine("            gb.AttributeSetFill = 1");
        sb.AppendLine("            gb.AttributeFillOnColourEx = fillRgb");
        sb.AppendLine("        Else");
        sb.AppendLine("            gb.AttributeSetFill = 0");
        sb.AppendLine("        End If");
        sb.AppendLine("    End If");
        sb.AppendLine("    RecordAN");
        sb.AppendLine("End Sub");
        sb.AppendLine();
        sb.AppendLine("Sub AddTxt(txt, x, y, fontSz, txtRgb)");
        sb.AppendLine("    On Error Resume Next");
        sb.AppendLine("    gb.DrawText txt, x, y");
        sb.AppendLine("    gb.AttributeTextFontSize = fontSz");
        sb.AppendLine("    gb.AttributeTextOnColourEx = txtRgb");
        sb.AppendLine("    RecordAN");
        sb.AppendLine("End Sub");
        sb.AppendLine();
        sb.AppendLine("' --- Draw Native Citect Vector Shapes ---");

        foreach (CitectVectorShape s in shapes)
        {
            string fillRgb = FormatVbsRgb(s.FillColor);
            string lineRgb = FormatVbsRgb(s.LineColor);
            string isFill = s.IsFilled ? "True" : "False";

            switch (s.Kind)
            {
                case CitectVectorShapeKind.Rectangle when s.Points.Count >= 2:
                    sb.AppendLine($"AddRect {s.Points[0].X}, {s.Points[0].Y}, {s.Points[1].X}, {s.Points[1].Y}, {isFill}, {fillRgb}, {lineRgb}, {s.LineWidth}");
                    break;

                case CitectVectorShapeKind.Ellipse when s.Points.Count >= 2:
                    sb.AppendLine($"AddEllipse {s.Points[0].X}, {s.Points[0].Y}, {s.Points[1].X}, {s.Points[1].Y}, {isFill}, {fillRgb}, {lineRgb}, {s.LineWidth}");
                    break;

                case CitectVectorShapeKind.Line when s.Points.Count >= 2:
                    sb.AppendLine($"AddLine {s.Points[0].X}, {s.Points[0].Y}, {s.Points[1].X}, {s.Points[1].Y}, {lineRgb}, {s.LineWidth}");
                    break;

                case CitectVectorShapeKind.ClosedPolygon when s.Points.Count >= 3:
                case CitectVectorShapeKind.OpenPolyline when s.Points.Count >= 2:
                {
                    string isOpen = s.Kind == CitectVectorShapeKind.OpenPolyline ? "True" : "False";
                    sb.Append("AddPoly Array(");
                    for (int i = 0; i < s.Points.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(s.Points[i].X).Append(", ").Append(s.Points[i].Y);
                    }
                    sb.AppendLine($"), {isOpen}, {isFill}, {fillRgb}, {lineRgb}, {s.LineWidth}");
                    break;
                }

                case CitectVectorShapeKind.Text when s.Points.Count >= 1 && !string.IsNullOrWhiteSpace(s.Text):
                    sb.AppendLine($"AddTxt \"{EscapeVbsString(s.Text)}\", {s.Points[0].X}, {s.Points[0].Y}, {Math.Clamp(s.FontSize, 6, 72)}, {lineRgb}");
                    break;
            }
        }

        sb.AppendLine();
        if (opts.GroupShapes)
        {
            sb.AppendLine("' --- Group all drawn vector shapes into a single native Citect Group ---");
            sb.AppendLine("If drawnCount >= 2 Then");
            sb.AppendLine("    On Error Resume Next");
            sb.AppendLine("    gb.PageSelectObject ans(0)");
            sb.AppendLine("    Dim k");
            sb.AppendLine("    For k = 1 To drawnCount - 1");
            sb.AppendLine("        gb.PageSelectObjectAdd ans(k)");
            sb.AppendLine("    Next");
            sb.AppendLine("    gb.PageGroupSelectedObjects");
            sb.AppendLine("    Err.Clear");
            sb.AppendLine("    On Error GoTo 0");
            sb.AppendLine("End If");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(opts.FillOnOffExpression))
        {
            string expr = EscapeVbsString(opts.FillOnOffExpression.Trim());
            sb.AppendLine("' --- Optional: Pre-configure native Citect Fill -> Color (On/Off) ---");
            sb.AppendLine("On Error Resume Next");
            sb.AppendLine($"gb.PropertiesFillColourPut 0, \"{expr}\", \"\", \"\", \"\", \"\", False, 0, 0");
            sb.AppendLine("gb.PropertiesFillColourColourPutEx 0, RGB(152, 162, 173), RGB(152, 162, 173), 0, 0");
            sb.AppendLine("gb.PropertiesFillColourColourPutEx 1, RGB(34, 197, 94), RGB(34, 197, 94), 0, 0");
            sb.AppendLine("Err.Clear");
            sb.AppendLine("On Error GoTo 0");
            sb.AppendLine();
        }

        sb.AppendLine("On Error Resume Next");
        sb.AppendLine("gb.OptionDisplayPropertiesOnNew = prevAutoProp");
        sb.AppendLine("On Error GoTo 0");
        sb.AppendLine($"WScript.Echo \"OK: Drew \" & drawnCount & \" native Citect vector shapes onto '\" & activePage & \"' (Fill -> Color enabled on filled shapes/group).\"");
        return sb.ToString();
    }

    private static string BuildLauncherCmd()
    {
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("setlocal");
        sb.AppendLine("set \"VBS=%~dpn0.vbs\"");
        sb.AppendLine("set \"CSCRIPT32=%SystemRoot%\\SysWOW64\\cscript.exe\"");
        sb.AppendLine("if not exist \"%CSCRIPT32%\" set \"CSCRIPT32=cscript.exe\"");
        sb.AppendLine("echo Drawing native Citect vector shapes into the active Citect Graphics Builder page...");
        sb.AppendLine("\"%CSCRIPT32%\" //Nologo \"%VBS%\"");
        sb.AppendLine("if %ERRORLEVEL% EQU 1 (");
        sb.AppendLine("  echo.");
        sb.AppendLine("  echo Retrying elevated (Run as Administrator) in case Citect Graphics Builder is running elevated...");
        sb.AppendLine("  powershell -NoProfile -Command \"$v = [Environment]::GetEnvironmentVariable('VBS'); $c = [Environment]::GetEnvironmentVariable('CSCRIPT32'); Start-Process -FilePath $c -ArgumentList @('//Nologo', ('\\\"' + $v + '\\\"')) -Verb RunAs -Wait\"");
        sb.AppendLine(")");
        sb.AppendLine("pause");
        return sb.ToString();
    }

    private static void TraverseChildren(
        XElement parent, AffineMatrix2D matrix, InheritedStyle parentStyle, ExtractionContext ctx, int useDepth)
    {
        foreach (XElement el in parent.Elements())
            TraverseElement(el, matrix, parentStyle, ctx, useDepth);
    }

    private static void TraverseElement(
        XElement el, AffineMatrix2D matrix, InheritedStyle parentStyle, ExtractionContext ctx, int useDepth)
    {
        string local = el.Name.LocalName;
        if (local is "defs" or "title" or "desc" or "metadata" or "clipPath" or "filter" or "linearGradient" or "radialGradient" or "symbol")
            return;

        var styleProps = ParseInlineStyle(el.Attribute("style")?.Value);
        if (string.Equals(GetAttrOrStyle(el, styleProps, "display"), "none", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(GetAttrOrStyle(el, styleProps, "visibility"), "hidden", StringComparison.OrdinalIgnoreCase))
            return;

        string? opStr = GetAttrOrStyle(el, styleProps, "opacity");
        if (opStr is not null && double.TryParse(opStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double op) && op <= 0.001)
            return;

        AffineMatrix2D combined = AffineMatrix2D.Multiply(matrix, AffineMatrix2D.ParseSvgTransform(el.Attribute("transform")?.Value));
        InheritedStyle style = ResolveStyle(el, styleProps, parentStyle, ctx.Gradients);

        switch (local)
        {
            case "g":
            case "svg":
                TraverseChildren(el, combined, style, ctx, useDepth);
                break;

            case "use":
                EmitUse(el, combined, style, ctx, useDepth);
                break;

            case "rect":
                EmitRect(el, combined, style, ctx);
                break;

            case "circle":
                EmitCircle(el, combined, style, ctx);
                break;

            case "ellipse":
                EmitEllipse(el, combined, style, ctx);
                break;

            case "line":
                EmitLine(el, combined, style, ctx);
                break;

            case "polygon":
                EmitPoly(el, combined, style, closed: true, ctx);
                break;

            case "polyline":
                EmitPoly(el, combined, style, closed: false, ctx);
                break;

            case "path":
                EmitPath(el, combined, style, ctx);
                break;

            case "text" when ctx.Options.IncludeText:
                EmitText(el, combined, style, ctx);
                break;
        }
    }

    private static void EmitUse(XElement el, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx, int useDepth)
    {
        if (useDepth >= MaxUseDepth) return;
        string? href = el.Attribute("href")?.Value ?? el.Attribute(XNamespace.Get("http://www.w3.org/1999/xlink") + "href")?.Value;
        if (string.IsNullOrWhiteSpace(href) || !href.StartsWith('#')) return;
        if (!ctx.ElementsById.TryGetValue(href[1..], out XElement? target)) return;

        double ux = ParseDouble(el.Attribute("x")?.Value, 0);
        double uy = ParseDouble(el.Attribute("y")?.Value, 0);
        AffineMatrix2D m = (ux != 0 || uy != 0) ? AffineMatrix2D.Multiply(matrix, AffineMatrix2D.Translate(ux, uy)) : matrix;
        TraverseElement(target, m, style, ctx, useDepth + 1);
    }

    private static void EmitRect(XElement el, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx)
    {
        double x = ParseDouble(el.Attribute("x")?.Value, 0);
        double y = ParseDouble(el.Attribute("y")?.Value, 0);
        double w = ParseDouble(el.Attribute("width")?.Value, 0);
        double h = ParseDouble(el.Attribute("height")?.Value, 0);
        if (w <= 1e-4 || h <= 1e-4) return;

        var p0 = matrix.TransformPoint(x, y);
        var p1 = matrix.TransformPoint(x + w, y);
        var p2 = matrix.TransformPoint(x + w, y + h);
        var p3 = matrix.TransformPoint(x, y + h);

        bool isAxisAligned = Math.Abs(matrix.B) < 1e-4 && Math.Abs(matrix.C) < 1e-4;
        var (isFilled, fillCol, lineCol, lw) = ResolvePaintForClosed(style, matrix, ctx.Options);

        if (isAxisAligned)
        {
            int x1 = ClampShort((int)Math.Round(Math.Min(p0.X, p2.X)));
            int y1 = ClampShort((int)Math.Round(Math.Min(p0.Y, p2.Y)));
            int x2 = ClampShort((int)Math.Round(Math.Max(p0.X, p2.X)));
            int y2 = ClampShort((int)Math.Round(Math.Max(p0.Y, p2.Y)));
            int spanW = x2 - x1;
            int spanH = y2 - y1;
            if (spanW < ctx.Options.MinShapeSizePx && spanH < ctx.Options.MinShapeSizePx) return;
            ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.Rectangle, [(x1, y1), (x2, y2)], isFilled, fillCol, lineCol, lw, AreaPx: Math.Max(1, spanW * spanH)));
        }
        else
        {
            var pts = DeduplicateIntPoints([p0, p1, p2, p3]);
            if (pts.Count < 3 || IsTooSmall(pts, ctx.Options.MinShapeSizePx, out double area)) return;
            ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.ClosedPolygon, pts, isFilled, fillCol, lineCol, lw, AreaPx: area));
        }
    }

    private static void EmitCircle(XElement el, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx)
    {
        double cx = ParseDouble(el.Attribute("cx")?.Value, 0);
        double cy = ParseDouble(el.Attribute("cy")?.Value, 0);
        double r = ParseDouble(el.Attribute("r")?.Value, 0);
        if (r <= 1e-4) return;
        EmitEllipseCore(cx, cy, r, r, matrix, style, ctx);
    }

    private static void EmitEllipse(XElement el, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx)
    {
        double cx = ParseDouble(el.Attribute("cx")?.Value, 0);
        double cy = ParseDouble(el.Attribute("cy")?.Value, 0);
        double rx = ParseDouble(el.Attribute("rx")?.Value, 0);
        double ry = ParseDouble(el.Attribute("ry")?.Value, 0);
        if (rx <= 1e-4 || ry <= 1e-4) return;
        EmitEllipseCore(cx, cy, rx, ry, matrix, style, ctx);
    }

    private static void EmitEllipseCore(double cx, double cy, double rx, double ry, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx)
    {
        bool isAxisAligned = Math.Abs(matrix.B) < 1e-4 && Math.Abs(matrix.C) < 1e-4;
        var (isFilled, fillCol, lineCol, lw) = ResolvePaintForClosed(style, matrix, ctx.Options);

        if (isAxisAligned)
        {
            var tl = matrix.TransformPoint(cx - rx, cy - ry);
            var br = matrix.TransformPoint(cx + rx, cy + ry);
            int x1 = ClampShort((int)Math.Round(Math.Min(tl.X, br.X)));
            int y1 = ClampShort((int)Math.Round(Math.Min(tl.Y, br.Y)));
            int x2 = ClampShort((int)Math.Round(Math.Max(tl.X, br.X)));
            int y2 = ClampShort((int)Math.Round(Math.Max(tl.Y, br.Y)));
            int spanW = x2 - x1;
            int spanH = y2 - y1;
            if (spanW < ctx.Options.MinShapeSizePx && spanH < ctx.Options.MinShapeSizePx) return;
            ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.Ellipse, [(x1, y1), (x2, y2)], isFilled, fillCol, lineCol, lw, AreaPx: Math.Max(1, spanW * spanH * 0.785)));
        }
        else
        {
            const int segs = 24;
            var raw = new List<(double X, double Y)>(segs);
            for (int i = 0; i < segs; i++)
            {
                double a = i * 2.0 * Math.PI / segs;
                raw.Add(matrix.TransformPoint(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)));
            }
            var pts = DeduplicateIntPoints(raw);
            if (pts.Count < 3 || IsTooSmall(pts, ctx.Options.MinShapeSizePx, out double area)) return;
            ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.ClosedPolygon, pts, isFilled, fillCol, lineCol, lw, AreaPx: area));
        }
    }

    private static void EmitLine(XElement el, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx)
    {
        var p1 = matrix.TransformPoint(ParseDouble(el.Attribute("x1")?.Value, 0), ParseDouble(el.Attribute("y1")?.Value, 0));
        var p2 = matrix.TransformPoint(ParseDouble(el.Attribute("x2")?.Value, 0), ParseDouble(el.Attribute("y2")?.Value, 0));
        int x1 = ClampShort((int)Math.Round(p1.X));
        int y1 = ClampShort((int)Math.Round(p1.Y));
        int x2 = ClampShort((int)Math.Round(p2.X));
        int y2 = ClampShort((int)Math.Round(p2.Y));
        int dx = Math.Abs(x2 - x1);
        int dy = Math.Abs(y2 - y1);
        if (dx < ctx.Options.MinShapeSizePx && dy < ctx.Options.MinShapeSizePx) return;

        HmiColor lineCol = style.Stroke ?? style.Fill ?? HmiColor.FromRgb(220, 226, 232);
        int lw = ClampLineWidth(style.StrokeWidth, matrix);
        ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.Line, [(x1, y1), (x2, y2)], IsFilled: false, FillColor: lineCol, LineColor: lineCol, LineWidth: lw, AreaPx: Math.Sqrt(dx * dx + dy * dy)));
    }

    private static void EmitPoly(XElement el, AffineMatrix2D matrix, InheritedStyle style, bool closed, ExtractionContext ctx)
    {
        double[] nums = AffineMatrix2D.ParseNumberList(el.Attribute("points")?.Value ?? string.Empty);
        if (nums.Length < 4) return;

        var raw = new List<(double X, double Y)>(nums.Length / 2);
        for (int i = 0; i + 1 < nums.Length; i += 2)
            raw.Add(matrix.TransformPoint(nums[i], nums[i + 1]));

        EmitSubpath(raw, closed, matrix, style, ctx);
    }

    private static void EmitPath(XElement el, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx)
    {
        List<PathSegment> segs = SvgPathParser.Parse(el.Attribute("d")?.Value);
        if (segs.Count == 0) return;

        var current = new List<(double X, double Y)>();
        double cx = 0, cy = 0;

        foreach (PathSegment seg in segs)
        {
            switch (seg.Kind)
            {
                case PathSegmentKind.MoveTo:
                    if (current.Count >= 2)
                        EmitSubpath(current, closed: false, matrix, style, ctx);
                    current.Clear();
                    cx = seg.X; cy = seg.Y;
                    current.Add(matrix.TransformPoint(cx, cy));
                    break;

                case PathSegmentKind.LineTo:
                    cx = seg.X; cy = seg.Y;
                    current.Add(matrix.TransformPoint(cx, cy));
                    break;

                case PathSegmentKind.CubicTo:
                {
                    const int steps = 8;
                    double sx = cx, sy = cy;
                    for (int s = 1; s <= steps; s++)
                    {
                        double t = s / (double)steps;
                        double u = 1.0 - t;
                        double bx = u * u * u * sx + 3 * u * u * t * seg.X1 + 3 * u * t * t * seg.X2 + t * t * t * seg.X;
                        double by = u * u * u * sy + 3 * u * u * t * seg.Y1 + 3 * u * t * t * seg.Y2 + t * t * t * seg.Y;
                        current.Add(matrix.TransformPoint(bx, by));
                    }
                    cx = seg.X; cy = seg.Y;
                    break;
                }

                case PathSegmentKind.Close:
                    if (current.Count >= 3)
                        EmitSubpath(current, closed: true, matrix, style, ctx);
                    else if (current.Count == 2)
                        EmitSubpath(current, closed: false, matrix, style, ctx);
                    current.Clear();
                    break;
            }
        }

        if (current.Count >= 2)
            EmitSubpath(current, closed: false, matrix, style, ctx);
    }

    private static void EmitSubpath(
        List<(double X, double Y)> rawPts, bool closed, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx)
    {
        if (rawPts.Count < 2) return;

        // Treat near-closed polylines (start == end within 1.5 px) as closed polygons so Fill->Color works on them too
        if (!closed && rawPts.Count >= 4)
        {
            var first = rawPts[0];
            var last = rawPts[^1];
            if (Math.Abs(first.X - last.X) <= 1.5 && Math.Abs(first.Y - last.Y) <= 1.5)
                closed = true;
        }

        List<(int X, int Y)> pts = DeduplicateIntPoints(rawPts);
        if (closed && pts.Count >= 2 && pts[0] == pts[^1])
            pts.RemoveAt(pts.Count - 1);

        if (closed)
        {
            if (pts.Count < 3 || IsTooSmall(pts, ctx.Options.MinShapeSizePx, out double area))
                return;

            var (isFilled, fillCol, lineCol, lw) = ResolvePaintForClosed(style, matrix, ctx.Options);

            // Axis-aligned 4-point rectangle shortcut -> native Citect DrawRectangle
            if (pts.Count == 4 && IsAxisAlignedRect(pts, out int rx1, out int ry1, out int rx2, out int ry2))
            {
                ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.Rectangle, [(rx1, ry1), (rx2, ry2)], isFilled, fillCol, lineCol, lw, AreaPx: area));
                return;
            }

            ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.ClosedPolygon, pts, isFilled, fillCol, lineCol, lw, AreaPx: area));
        }
        else
        {
            if (pts.Count < 2 || IsTooSmall(pts, ctx.Options.MinShapeSizePx, out _))
                return;

            HmiColor lineCol = style.Stroke ?? style.Fill ?? HmiColor.FromRgb(220, 226, 232);
            int lw = ClampLineWidth(style.StrokeWidth, matrix);
            double length = ComputePolylineLength(pts);

            if (pts.Count == 2)
                ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.Line, pts, IsFilled: false, FillColor: lineCol, LineColor: lineCol, LineWidth: lw, AreaPx: length));
            else
                ctx.Shapes.Add(new CitectVectorShape(CitectVectorShapeKind.OpenPolyline, pts, IsFilled: false, FillColor: lineCol, LineColor: lineCol, LineWidth: lw, AreaPx: length));
        }
    }

    private static void EmitText(XElement el, AffineMatrix2D matrix, InheritedStyle style, ExtractionContext ctx)
    {
        string text = el.Value.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        double x = ParseDouble(el.Attribute("x")?.Value, 0);
        double y = ParseDouble(el.Attribute("y")?.Value, 0);
        var pt = matrix.TransformPoint(x, y);
        int fontSz = Math.Clamp((int)Math.Round(style.FontSize * matrix.ApproximateScale()), 7, 48);
        HmiColor txtCol = style.Fill ?? style.Stroke ?? HmiColor.FromRgb(230, 235, 240);

        ctx.Shapes.Add(new CitectVectorShape(
            CitectVectorShapeKind.Text,
            [(ClampShort((int)Math.Round(pt.X)), ClampShort((int)Math.Round(pt.Y - fontSz)))],
            IsFilled: false,
            FillColor: txtCol,
            LineColor: txtCol,
            LineWidth: 1,
            Text: text,
            FontSize: fontSz,
            AreaPx: fontSz * text.Length));
    }

    private static (bool IsFilled, HmiColor FillColor, HmiColor LineColor, int LineWidth) ResolvePaintForClosed(
        InheritedStyle style, AffineMatrix2D matrix, CitectNativeVectorOptions opts)
    {
        bool isFilled = (style.HasFill && style.Fill.HasValue) || opts.AutoFillClosedWireframes;
        HmiColor fillCol = style.HasFill && style.Fill.HasValue
            ? style.Fill.Value
            : opts.DefaultWireframeFillColor;
        HmiColor lineCol = style.Stroke ?? fillCol;
        int lw = style.Stroke.HasValue ? ClampLineWidth(style.StrokeWidth, matrix) : 1;
        return (isFilled, fillCol, lineCol, lw);
    }

    private static int ClampLineWidth(double strokeWidth, AffineMatrix2D matrix) =>
        Math.Clamp((int)Math.Round(strokeWidth * Math.Max(0.5, matrix.ApproximateScale())), 1, 8);

    private static int ClampShort(int v) => Math.Clamp(v, -32000, 32000);

    private static List<(int X, int Y)> DeduplicateIntPoints(List<(double X, double Y)> raw)
    {
        var pts = new List<(int X, int Y)>(raw.Count);
        foreach (var (x, y) in raw)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
            var ip = (ClampShort((int)Math.Round(x)), ClampShort((int)Math.Round(y)));
            if (pts.Count == 0 || pts[^1] != ip)
                pts.Add(ip);
        }
        return pts;
    }

    private static List<(int X, int Y)> DecimatePoints(IReadOnlyList<(int X, int Y)> pts, int maxCount)
    {
        if (pts.Count <= maxCount) return [.. pts];
        var res = new List<(int X, int Y)>(maxCount);
        double step = (pts.Count - 1) / (double)(maxCount - 1);
        for (int i = 0; i < maxCount; i++)
        {
            int idx = Math.Min(pts.Count - 1, (int)Math.Round(i * step));
            var p = pts[idx];
            if (res.Count == 0 || res[^1] != p)
                res.Add(p);
        }
        return res;
    }

    private static bool IsTooSmall(IReadOnlyList<(int X, int Y)> pts, int minPx, out double area)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (var (x, y) in pts)
        {
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        int w = maxX - minX;
        int h = maxY - minY;
        area = Math.Max(1.0, (double)w * h);
        return w < minPx && h < minPx;
    }

    private static bool IsAxisAlignedRect(IReadOnlyList<(int X, int Y)> pts, out int x1, out int y1, out int x2, out int y2)
    {
        x1 = y1 = x2 = y2 = 0;
        if (pts.Count != 4) return false;
        var xs = pts.Select(p => p.X).Distinct().OrderBy(v => v).ToArray();
        var ys = pts.Select(p => p.Y).Distinct().OrderBy(v => v).ToArray();
        if (xs.Length != 2 || ys.Length != 2) return false;
        x1 = xs[0]; x2 = xs[1];
        y1 = ys[0]; y2 = ys[1];
        return true;
    }

    private static double ComputePolylineLength(IReadOnlyList<(int X, int Y)> pts)
    {
        double len = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i].X - pts[i - 1].X;
            double dy = pts[i].Y - pts[i - 1].Y;
            len += Math.Sqrt(dx * dx + dy * dy);
        }
        return len;
    }

    private static string FormatVbsRgb(HmiColor c) => $"RGB({c.R}, {c.G}, {c.B})";

    private static string EscapeVbsString(string s) =>
        s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ");

    private static string SanitizeLabel(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "symbol";
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.Trim())
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        string cleaned = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "symbol" : cleaned;
    }

    private static (double X, double Y, double W, double H) ParseViewBox(XElement root)
    {
        string? vb = root.Attribute("viewBox")?.Value;
        if (!string.IsNullOrWhiteSpace(vb))
        {
            double[] nums = AffineMatrix2D.ParseNumberList(vb);
            if (nums.Length >= 4 && nums[2] > 0 && nums[3] > 0)
                return (nums[0], nums[1], nums[2], nums[3]);
        }
        double w = ParseDouble(root.Attribute("width")?.Value, 128);
        double h = ParseDouble(root.Attribute("height")?.Value, 128);
        return (0, 0, Math.Max(1, w), Math.Max(1, h));
    }

    private static Dictionary<string, HmiColor> CollectGradientFallbackColors(XElement root)
    {
        var map = new Dictionary<string, HmiColor>(StringComparer.Ordinal);
        foreach (XElement grad in root.Descendants().Where(e => e.Name.LocalName is "linearGradient" or "radialGradient"))
        {
            string? id = grad.Attribute("id")?.Value;
            if (string.IsNullOrWhiteSpace(id)) continue;
            XElement? stop = grad.Elements().FirstOrDefault(e => e.Name.LocalName == "stop");
            if (stop is null) continue;
            var stProps = ParseInlineStyle(stop.Attribute("style")?.Value);
            string? colStr = GetAttrOrStyle(stop, stProps, "stop-color");
            if (colStr is not null && HmiColor.TryParse(colStr, out HmiColor c))
                map[id] = c;
        }
        return map;
    }

    private static Dictionary<string, XElement> CollectElementsById(XElement root)
    {
        var map = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement el in root.Descendants())
        {
            string? id = el.Attribute("id")?.Value;
            if (!string.IsNullOrWhiteSpace(id) && !map.ContainsKey(id))
                map[id] = el;
        }
        return map;
    }

    private static Dictionary<string, string> ParseInlineStyle(string? style)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(style)) return dict;
        foreach (string part in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0) continue;
            string k = part[..colon].Trim();
            string v = part[(colon + 1)..].Trim();
            if (k.Length > 0) dict[k] = v;
        }
        return dict;
    }

    private static string? GetAttrOrStyle(XElement el, Dictionary<string, string> styleProps, string name) =>
        styleProps.TryGetValue(name, out string? sv) ? sv : el.Attribute(name)?.Value;

    private static InheritedStyle ResolveStyle(
        XElement el, Dictionary<string, string> styleProps, InheritedStyle parent, Dictionary<string, HmiColor> gradients)
    {
        HmiColor? fill = parent.Fill;
        bool hasFill = parent.HasFill;
        string? fillStr = GetAttrOrStyle(el, styleProps, "fill")?.Trim();
        if (!string.IsNullOrEmpty(fillStr))
        {
            if (fillStr.Equals("none", StringComparison.OrdinalIgnoreCase) || fillStr.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            {
                fill = null;
                hasFill = false;
            }
            else if (fillStr.StartsWith("url(#", StringComparison.OrdinalIgnoreCase) && fillStr.EndsWith(')'))
            {
                string gid = fillStr[5..^1].Trim();
                if (gradients.TryGetValue(gid, out HmiColor gc))
                {
                    fill = gc;
                    hasFill = true;
                }
            }
            else if (HmiColor.TryParse(fillStr, out HmiColor fc))
            {
                fill = fc;
                hasFill = fc.A > 0;
            }
        }

        HmiColor? stroke = parent.Stroke;
        string? strokeStr = GetAttrOrStyle(el, styleProps, "stroke")?.Trim();
        if (!string.IsNullOrEmpty(strokeStr))
        {
            if (strokeStr.Equals("none", StringComparison.OrdinalIgnoreCase) || strokeStr.Equals("transparent", StringComparison.OrdinalIgnoreCase))
                stroke = null;
            else if (HmiColor.TryParse(strokeStr, out HmiColor sc))
                stroke = sc.A > 0 ? sc : null;
        }

        double sw = parent.StrokeWidth;
        string? swStr = GetAttrOrStyle(el, styleProps, "stroke-width");
        if (!string.IsNullOrWhiteSpace(swStr))
            sw = ParseDouble(swStr, sw);

        double fs = parent.FontSize;
        string? fsStr = GetAttrOrStyle(el, styleProps, "font-size");
        if (!string.IsNullOrWhiteSpace(fsStr))
            fs = ParseDouble(fsStr, fs);

        return new InheritedStyle(fill, hasFill, stroke, sw, fs);
    }

    private static double ParseDouble(string? raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string trimmed = raw.Trim().TrimEnd('%', 'p', 'x', 't', 'm', 'e');
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v)
            ? v
            : fallback;
    }
}

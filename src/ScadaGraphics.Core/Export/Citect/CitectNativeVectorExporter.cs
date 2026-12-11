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

    /// <summary>
    /// Traces the enclosed 2D outer body silhouette of wireframe CAD drawings (bridging T-junctions and
    /// small 1-2 px drafting gaps) and emits solid filled native Citect <c>Polygon</c>(s) behind the detail lines
    /// so there are zero hollow gaps when Citect <c>Fill -&gt; Color</c> recolors the group.
    /// </summary>
    public bool GenerateSolidBodySilhouette { get; set; } = true;

    /// <summary>
    /// Converts bright neon AutoCAD wireframe strokes (e.g. #00FF00 / #FF00FF) to dark charcoal contrast outlines
    /// when a solid body silhouette is generated, keeping internal machine details legible across all Citect state fill colors.
    /// </summary>
    public bool HighContrastWireframeLines { get; set; } = true;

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
        public int OriginalFilledShapeCount { get; set; }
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

        // For wireframe CAD drawings (T-junction lines / hollow main housings), trace solid outer body silhouette polygon(s)
        // so Citect Fill -> Color fills the ENTIRE equipment body cleanly with zero hollow gaps!
        // Skip if CadGeometryOptimizer already injected a #cad-body-silhouette polygon into the SVG.
        List<CitectVectorShape> silhouetteShapes = [];
        bool alreadyHasCadSilhouette = evaluatedSvg.Contains("cad-body-silhouette", StringComparison.OrdinalIgnoreCase);
        bool needsSilhouette = opts.GenerateSolidBodySilhouette &&
            !alreadyHasCadSilhouette &&
            openShapes.Count >= 3 &&
            (ctx.OriginalFilledShapeCount == 0 || openShapes.Count > ctx.OriginalFilledShapeCount * 2);

        if (needsSilhouette)
        {
            silhouetteShapes = ExtractOuterBodySilhouettePolygons(
                ctx.Shapes,
                opts.OriginX,
                opts.OriginY,
                outW,
                outH,
                opts.DefaultWireframeFillColor,
                maxVerts);

            if (silhouetteShapes.Count > 0 && opts.HighContrastWireframeLines)
            {
                HmiColor contrastOutline = HmiColor.FromRgb(28, 36, 46);
                HmiColor subtlePanelFill = HmiColor.FromRgb(166, 175, 186);
                for (int i = 0; i < closedShapes.Count; i++)
                {
                    closedShapes[i] = closedShapes[i] with
                    {
                        LineColor = contrastOutline,
                        FillColor = ctx.OriginalFilledShapeCount == 0 ? subtlePanelFill : closedShapes[i].FillColor
                    };
                }
                for (int i = 0; i < openShapes.Count; i++)
                {
                    openShapes[i] = openShapes[i] with { LineColor = contrastOutline, FillColor = contrastOutline };
                }
            }
        }

        int skipped = 0;
        var finalShapes = new List<CitectVectorShape>(Math.Min(silhouetteShapes.Count + ctx.Shapes.Count, maxShapes));
        finalShapes.AddRange(silhouetteShapes);
        int remainingBudget = Math.Max(0, maxShapes - finalShapes.Count);

        if (ctx.Shapes.Count <= remainingBudget)
        {
            finalShapes.AddRange(closedShapes.OrderByDescending(s => s.AreaPx));
            finalShapes.AddRange(openShapes);
            finalShapes.AddRange(textShapes);
        }
        else
        {
            // Keep up to 65% budget for largest closed filled shapes (for crisp Fill->Color), remainder for largest open detail lines & text
            int closedBudget = Math.Min(closedShapes.Count, (int)(remainingBudget * 0.65));
            int textBudget = Math.Min(textShapes.Count, Math.Max(0, Math.Min(20, remainingBudget - closedBudget)));
            int openBudget = Math.Max(0, remainingBudget - closedBudget - textBudget);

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
        if (style.HasFill && style.Fill.HasValue) ctx.OriginalFilledShapeCount++;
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
        if (style.HasFill && style.Fill.HasValue) ctx.OriginalFilledShapeCount++;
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

            if (style.HasFill && style.Fill.HasValue) ctx.OriginalFilledShapeCount++;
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

    /// <summary>
    /// Traces the exact enclosed 2D outer body silhouette polygon(s) of a wireframe CAD drawing:
    /// rasterizes all vector edges onto a 1-bit pixel grid (1px dilation bridges 1-2px CAD gaps and T-junctions),
    /// flood-fills the exterior from the border, erodes 1px to restore exact outer lines (removing 1px exterior whiskers),
    /// extracts clockwise crack-contour outer boundary loops, and simplifies each loop via closed-loop RDP.
    /// </summary>
    private static List<CitectVectorShape> ExtractOuterBodySilhouettePolygons(
        IReadOnlyList<CitectVectorShape> shapes,
        int originX,
        int originY,
        int outW,
        int outH,
        HmiColor bodyFillColor,
        int maxVerts)
    {
        const int pad = 4;
        int gw = Math.Clamp(outW + pad * 2 + 2, 16, 2048);
        int gh = Math.Clamp(outH + pad * 2 + 2, 16, 2048);
        int offX = originX - pad;
        int offY = originY - pad;

        var wall = new byte[gw * gh];

        void Stamp(int x, int y)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = y + dy;
                if ((uint)ny >= (uint)gh) continue;
                int row = ny * gw;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx;
                    if ((uint)nx < (uint)gw)
                        wall[row + nx] = 1;
                }
            }
        }

        void RasterLine(int x0, int y0, int x1, int y1)
        {
            x0 -= offX; y0 -= offY;
            x1 -= offX; y1 -= offY;
            int dx = Math.Abs(x1 - x0);
            int dy = Math.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx - dy;
            while (true)
            {
                Stamp(x0, y0);
                if (x0 == x1 && y0 == y1) break;
                int e2 = err * 2;
                if (e2 > -dy) { err -= dy; x0 += sx; }
                if (e2 < dx) { err += dx; y0 += sy; }
            }
        }

        foreach (CitectVectorShape sh in shapes)
        {
            switch (sh.Kind)
            {
                case CitectVectorShapeKind.Rectangle when sh.Points.Count >= 2:
                {
                    var (x1, y1) = sh.Points[0];
                    var (x2, y2) = sh.Points[1];
                    RasterLine(x1, y1, x2, y1);
                    RasterLine(x2, y1, x2, y2);
                    RasterLine(x2, y2, x1, y2);
                    RasterLine(x1, y2, x1, y1);
                    break;
                }
                case CitectVectorShapeKind.Ellipse when sh.Points.Count >= 2:
                {
                    var (x1, y1) = sh.Points[0];
                    var (x2, y2) = sh.Points[1];
                    double cx = (x1 + x2) * 0.5;
                    double cy = (y1 + y2) * 0.5;
                    double rx = Math.Abs(x2 - x1) * 0.5;
                    double ry = Math.Abs(y2 - y1) * 0.5;
                    const int segs = 28;
                    int px = (int)Math.Round(cx + rx);
                    int py = (int)Math.Round(cy);
                    for (int s = 1; s <= segs; s++)
                    {
                        double a = s * 2.0 * Math.PI / segs;
                        int nx = (int)Math.Round(cx + rx * Math.Cos(a));
                        int ny = (int)Math.Round(cy + ry * Math.Sin(a));
                        RasterLine(px, py, nx, ny);
                        px = nx; py = ny;
                    }
                    break;
                }
                case CitectVectorShapeKind.Line when sh.Points.Count >= 2:
                    RasterLine(sh.Points[0].X, sh.Points[0].Y, sh.Points[1].X, sh.Points[1].Y);
                    break;
                case CitectVectorShapeKind.OpenPolyline when sh.Points.Count >= 2:
                    for (int i = 1; i < sh.Points.Count; i++)
                        RasterLine(sh.Points[i - 1].X, sh.Points[i - 1].Y, sh.Points[i].X, sh.Points[i].Y);
                    break;
                case CitectVectorShapeKind.ClosedPolygon when sh.Points.Count >= 3:
                    for (int i = 0; i < sh.Points.Count; i++)
                    {
                        var a = sh.Points[i];
                        var b = sh.Points[(i + 1) % sh.Points.Count];
                        RasterLine(a.X, a.Y, b.X, b.Y);
                    }
                    break;
            }
        }

        // Exterior BFS flood-fill from border (0, 0)
        var outside = new byte[gw * gh];
        var queue = new int[gw * gh];
        int qHead = 0, qTail = 0;
        if (wall[0] == 0)
        {
            outside[0] = 1;
            queue[qTail++] = 0;
        }
        while (qHead < qTail)
        {
            int idx = queue[qHead++];
            int x = idx % gw;
            int y = idx / gw;
            if (x > 0 && outside[idx - 1] == 0 && wall[idx - 1] == 0) { outside[idx - 1] = 1; queue[qTail++] = idx - 1; }
            if (x + 1 < gw && outside[idx + 1] == 0 && wall[idx + 1] == 0) { outside[idx + 1] = 1; queue[qTail++] = idx + 1; }
            if (y > 0 && outside[idx - gw] == 0 && wall[idx - gw] == 0) { outside[idx - gw] = 1; queue[qTail++] = idx - gw; }
            if (y + 1 < gh && outside[idx + gw] == 0 && wall[idx + gw] == 0) { outside[idx + gw] = 1; queue[qTail++] = idx + gw; }
        }

        // Solid mask = everything NOT reachable from exterior, eroded by 1px to cancel initial 1px dilation
        var eroded = new byte[gw * gh];
        for (int y = 1; y < gh - 1; y++)
        {
            int row = y * gw;
            for (int x = 1; x < gw - 1; x++)
            {
                int idx = row + x;
                if (outside[idx] == 0 &&
                    outside[idx - 1] == 0 &&
                    outside[idx + 1] == 0 &&
                    outside[idx - gw] == 0 &&
                    outside[idx + gw] == 0)
                {
                    eroded[idx] = 1;
                }
            }
        }

        // Build directed crack-contour boundary edges around eroded solid pixels (clockwise around solid in Y-down)
        // Vertex key = (vy << 16) | vx; each outgoing entry encodes (nextVertexKey, dir: 0=R,1=D,2=L,3=U)
        var outgoing = new Dictionary<int, List<(int To, int Dir)>>();
        void AddEdge(int x0, int y0, int x1, int y1, int dir)
        {
            int fromKey = (y0 << 16) | x0;
            int toKey = (y1 << 16) | x1;
            if (!outgoing.TryGetValue(fromKey, out var list))
            {
                list = new List<(int, int)>(2);
                outgoing[fromKey] = list;
            }
            list.Add((toKey, dir));
        }

        for (int y = 1; y < gh - 1; y++)
        {
            int row = y * gw;
            for (int x = 1; x < gw - 1; x++)
            {
                if (eroded[row + x] == 0) continue;
                if (eroded[row - gw + x] == 0) AddEdge(x, y, x + 1, y, 0);         // Top -> Right
                if (eroded[row + x + 1] == 0) AddEdge(x + 1, y, x + 1, y + 1, 1);  // Right -> Down
                if (eroded[row + gw + x] == 0) AddEdge(x + 1, y + 1, x, y + 1, 2); // Bottom -> Left
                if (eroded[row + x - 1] == 0) AddEdge(x, y + 1, x, y, 3);          // Left -> Up
            }
        }

        var result = new List<CitectVectorShape>();
        HmiColor bodyOutline = HmiColor.FromRgb(28, 36, 46);

        // Trace all closed boundary loops
        var keys = outgoing.Keys.ToList();
        foreach (int startKey in keys)
        {
            while (outgoing.TryGetValue(startKey, out var startEdges) && startEdges.Count > 0)
            {
                var first = startEdges[^1];
                startEdges.RemoveAt(startEdges.Count - 1);

                var loop = new List<(int X, int Y)>();
                int cur = first.To;
                int prevDir = first.Dir;
                loop.Add((startKey & 0xFFFF, startKey >> 16));

                int guard = 0;
                while (cur != startKey && guard++ < gw * gh)
                {
                    int cx = cur & 0xFFFF;
                    int cy = cur >> 16;
                    if (!outgoing.TryGetValue(cur, out var nextEdges) || nextEdges.Count == 0)
                        break;

                    // At saddle vertices (2 outgoing edges), prefer right-most turn ((prevDir + 1) % 4) so loops never cross
                    int pickIdx = 0;
                    if (nextEdges.Count > 1)
                    {
                        int preferredDir = (prevDir + 1) & 3;
                        for (int i = 0; i < nextEdges.Count; i++)
                        {
                            if (nextEdges[i].Dir == preferredDir) { pickIdx = i; break; }
                        }
                    }

                    var chosen = nextEdges[pickIdx];
                    nextEdges.RemoveAt(pickIdx);
                    if (chosen.Dir != prevDir)
                        loop.Add((cx, cy));

                    cur = chosen.To;
                    prevDir = chosen.Dir;
                }

                if (cur != startKey || loop.Count < 3)
                    continue;

                // Signed area in Y-down space: CW outer silhouettes have positive area, CCW holes have negative area
                double area2 = 0;
                for (int i = 0; i < loop.Count; i++)
                {
                    var a = loop[i];
                    var b = loop[(i + 1) % loop.Count];
                    area2 += (double)a.X * b.Y - (double)b.X * a.Y;
                }
                double area = area2 * 0.5;
                if (area < 64.0)
                    continue;

                // Simplify cleanly via closed-loop RDP, escalating epsilon gently if needed to stay under Citect's vertex cap
                List<(int X, int Y)> simplified = SimplifyClosedPolygonRdp(loop, 1.35);
                double eps = 1.8;
                while (simplified.Count > maxVerts && eps <= 10.0)
                {
                    simplified = SimplifyClosedPolygonRdp(loop, eps);
                    eps *= 1.35;
                }
                if (simplified.Count > maxVerts)
                    simplified = DecimatePoints(simplified, maxVerts);
                if (simplified.Count < 3)
                    continue;

                var pagePts = new List<(int X, int Y)>(simplified.Count);
                foreach (var (gx, gy) in simplified)
                    pagePts.Add((ClampShort(offX + gx), ClampShort(offY + gy)));

                result.Add(new CitectVectorShape(
                    CitectVectorShapeKind.ClosedPolygon,
                    pagePts,
                    IsFilled: true,
                    FillColor: bodyFillColor,
                    LineColor: bodyOutline,
                    LineWidth: 1,
                    AreaPx: area));
            }
        }

        // Largest outer silhouette first
        return result.OrderByDescending(s => s.AreaPx).Take(8).ToList();
    }

    private static List<(int X, int Y)> SimplifyClosedPolygonRdp(IReadOnlyList<(int X, int Y)> loop, double epsilon)
    {
        if (loop.Count <= 4)
            return [.. loop];

        // Pick two farthest vertices as stable anchor endpoints for closed-loop RDP
        int a = 0, b = loop.Count / 2;
        double maxDistSq = -1;
        for (int i = 0; i < loop.Count; i++)
        {
            double dx = loop[i].X - loop[0].X;
            double dy = loop[i].Y - loop[0].Y;
            double d = dx * dx + dy * dy;
            if (d > maxDistSq) { maxDistSq = d; a = i; }
        }
        maxDistSq = -1;
        for (int i = 0; i < loop.Count; i++)
        {
            double dx = loop[i].X - loop[a].X;
            double dy = loop[i].Y - loop[a].Y;
            double d = dx * dx + dy * dy;
            if (d > maxDistSq) { maxDistSq = d; b = i; }
        }
        if (a == b) return [.. loop];

        var half1 = new List<(int X, int Y)>();
        for (int i = a; ; i = (i + 1) % loop.Count)
        {
            half1.Add(loop[i]);
            if (i == b) break;
        }
        var half2 = new List<(int X, int Y)>();
        for (int i = b; ; i = (i + 1) % loop.Count)
        {
            half2.Add(loop[i]);
            if (i == a) break;
        }

        var s1 = SimplifyOpenRdp(half1, epsilon);
        var s2 = SimplifyOpenRdp(half2, epsilon);

        var combined = new List<(int X, int Y)>(s1.Count + s2.Count);
        combined.AddRange(s1);
        for (int i = 1; i < s2.Count - 1; i++)
            combined.Add(s2[i]);
        return combined;
    }

    private static List<(int X, int Y)> SimplifyOpenRdp(IReadOnlyList<(int X, int Y)> pts, double epsilon)
    {
        int n = pts.Count;
        if (n <= 2) return [.. pts];

        var keep = new bool[n];
        keep[0] = true;
        keep[n - 1] = true;
        double epsSq = epsilon * epsilon;

        var stack = new Stack<(int Start, int End)>();
        stack.Push((0, n - 1));

        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            if (end <= start + 1) continue;

            double ax = pts[start].X, ay = pts[start].Y;
            double bx = pts[end].X, by = pts[end].Y;
            double dx = bx - ax, dy = by - ay;
            double lenSq = dx * dx + dy * dy;

            double bestDistSq = -1;
            int bestIdx = -1;
            for (int i = start + 1; i < end; i++)
            {
                double px = pts[i].X, py = pts[i].Y;
                double distSq;
                if (lenSq < 1e-9)
                {
                    distSq = (px - ax) * (px - ax) + (py - ay) * (py - ay);
                }
                else
                {
                    double t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
                    double projX = ax + t * dx;
                    double projY = ay + t * dy;
                    distSq = (px - projX) * (px - projX) + (py - projY) * (py - projY);
                }
                if (distSq > bestDistSq)
                {
                    bestDistSq = distSq;
                    bestIdx = i;
                }
            }

            if (bestIdx > 0 && bestDistSq > epsSq)
            {
                keep[bestIdx] = true;
                stack.Push((start, bestIdx));
                stack.Push((bestIdx, end));
            }
        }

        var res = new List<(int X, int Y)>();
        for (int i = 0; i < n; i++)
            if (keep[i]) res.Add(pts[i]);
        return res;
    }
}

using System.Globalization;
using System.Xml.Linq;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Export.Emf;

/// <summary>
/// Converts a clean standard SVG 1.1 XML document into a pure vector Windows Enhanced Metafile (<c>.emf</c>)
/// using <see cref="EmfWriter"/> (no Windows GDI / <c>System.Drawing</c> dependency).
/// Supports <c>&lt;clipPath&gt;</c> (<c>EMR_SELECTCLIPPATH</c>), cubic/quadratic/arc paths,
/// rotated rounded rectangles, dashed geometric pens, <c>&lt;use&gt;</c> references, and TrueType text.
/// </summary>
public static class SvgToEmfConverter
{
    private const double Kappa = 0.5522847498307936;
    private const int MaxUseDepth = 8;

    private sealed class RenderContext(
        Dictionary<string, HmiColor> gradients,
        Dictionary<string, XElement> clipPaths,
        Dictionary<string, XElement> elementsById)
    {
        public Dictionary<string, HmiColor> Gradients { get; } = gradients;
        public Dictionary<string, XElement> ClipPaths { get; } = clipPaths;
        public Dictionary<string, XElement> ElementsById { get; } = elementsById;
    }

    public static byte[] Convert(string standardSvgXml)
    {
        XDocument doc = RtpuSvgSimulator.ParseXmlSafely(standardSvgXml);
        XElement root = doc.Root ?? throw new InvalidDataException("SVG document has no root element.");

        var (vbX, vbY, vbW, vbH) = ParseViewBox(root);
        var ctx = new RenderContext(
            CollectGradientFallbackColors(root),
            CollectClipPaths(root),
            CollectElementsById(root));

        var writer = new EmfWriter(vbW, vbH, scaleFactor: 10.0, lockBoundsToViewport: true);
        var rootTransform = (vbX != 0 || vbY != 0)
            ? AffineMatrix2D.Translate(-vbX, -vbY)
            : AffineMatrix2D.Identity;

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
            FillRuleEvenOdd: false,
            FontFamily: "Arial",
            FontSize: 12.0,
            Bold: false,
            TextAnchor: "start",
            DominantBaseline: "auto");

        RenderChildren(root, writer, rootTransform, defaultStyle, ctx, useDepth: 0);
        return writer.ToBytes();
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
        bool FillRuleEvenOdd,
        string FontFamily,
        double FontSize,
        bool Bold,
        string TextAnchor,
        string DominantBaseline);

    private static void RenderChildren(
        XElement parent,
        EmfWriter writer,
        AffineMatrix2D matrix,
        InheritedStyle parentStyle,
        RenderContext ctx,
        int useDepth)
    {
        foreach (XElement el in parent.Elements())
        {
            RenderElement(el, writer, matrix, parentStyle, ctx, useDepth);
        }
    }

    private static void RenderElement(
        XElement el,
        EmfWriter writer,
        AffineMatrix2D matrix,
        InheritedStyle parentStyle,
        RenderContext ctx,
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

        AffineMatrix2D localMatrix = AffineMatrix2D.ParseSvgTransform(el.Attribute("transform")?.Value);
        AffineMatrix2D combined = AffineMatrix2D.Multiply(matrix, localMatrix);
        InheritedStyle style = ResolveStyle(el, styleProps, parentStyle, ctx.Gradients);

        // Apply SVG clip-path via GDI SaveDC + EMR_SELECTCLIPPATH + RestoreDC
        bool clipped = TryPushClipPath(el, styleProps, writer, combined, ctx);
        try
        {
            switch (local)
            {
                case "g":
                case "svg":
                    RenderChildren(el, writer, combined, style, ctx, useDepth);
                    break;
                case "use":
                    RenderUse(el, writer, combined, style, ctx, useDepth);
                    break;
                case "rect":
                    RenderRect(el, writer, combined, style);
                    break;
                case "circle":
                    RenderCircle(el, writer, combined, style);
                    break;
                case "ellipse":
                    RenderEllipse(el, writer, combined, style);
                    break;
                case "line":
                    RenderLine(el, writer, combined, style);
                    break;
                case "polygon":
                    RenderPoly(el, writer, combined, style, closed: true);
                    break;
                case "polyline":
                    RenderPoly(el, writer, combined, style, closed: false);
                    break;
                case "path":
                    RenderPath(el, writer, combined, style);
                    break;
                case "text":
                    RenderText(el, writer, combined, style);
                    break;
            }
        }
        finally
        {
            if (clipped)
                writer.RestoreDc(-1);
        }
    }

    private static bool TryPushClipPath(
        XElement el,
        Dictionary<string, string> styleProps,
        EmfWriter writer,
        AffineMatrix2D combinedMatrix,
        RenderContext ctx)
    {
        string? clipAttr = GetAttrOrStyle(el, styleProps, "clip-path");
        if (string.IsNullOrWhiteSpace(clipAttr))
            return false;

        string trimmed = clipAttr.Trim();
        if (!trimmed.StartsWith("url(#", StringComparison.OrdinalIgnoreCase) || !trimmed.EndsWith(')'))
            return false;

        string id = trimmed[5..^1].Trim();
        if (!ctx.ClipPaths.TryGetValue(id, out XElement? clipEl))
            return false;

        AffineMatrix2D clipTransform = AffineMatrix2D.Multiply(
            combinedMatrix,
            AffineMatrix2D.ParseSvgTransform(clipEl.Attribute("transform")?.Value));

        var figures = new List<IReadOnlyList<PathSegment>>();
        bool evenOdd = string.Equals(clipEl.Attribute("clip-rule")?.Value, "evenodd", StringComparison.OrdinalIgnoreCase);

        foreach (XElement shape in clipEl.Elements())
        {
            AffineMatrix2D shapeMatrix = AffineMatrix2D.Multiply(
                clipTransform,
                AffineMatrix2D.ParseSvgTransform(shape.Attribute("transform")?.Value));

            if (string.Equals(shape.Attribute("clip-rule")?.Value, "evenodd", StringComparison.OrdinalIgnoreCase))
                evenOdd = true;

            List<PathSegment>? segs = ExtractShapeAsPathSegments(shape, shapeMatrix);
            if (segs is { Count: > 0 })
                figures.Add(segs);
        }

        if (figures.Count == 0)
            return false;

        writer.SaveDc();
        writer.ApplyClipPath(figures, evenOdd);
        return true;
    }

    private static List<PathSegment>? ExtractShapeAsPathSegments(XElement shape, AffineMatrix2D m)
    {
        switch (shape.Name.LocalName)
        {
            case "path":
            {
                List<PathSegment> parsed = SvgPathParser.Parse(shape.Attribute("d")?.Value);
                if (parsed.Count == 0) return null;
                var transformed = new List<PathSegment>(parsed.Count);
                foreach (PathSegment s in parsed)
                    transformed.Add(TransformSeg(s, m));
                return transformed;
            }
            case "rect":
            {
                double x = ParseDouble(shape.Attribute("x")?.Value, 0);
                double y = ParseDouble(shape.Attribute("y")?.Value, 0);
                double w = ParseDouble(shape.Attribute("width")?.Value, 0);
                double h = ParseDouble(shape.Attribute("height")?.Value, 0);
                double rx = ParseDouble(shape.Attribute("rx")?.Value, 0);
                double ry = ParseDouble(shape.Attribute("ry")?.Value, rx);
                if (w <= 0 || h <= 0) return null;
                return BuildRectSegments(x, y, w, h, rx, ry, m);
            }
            case "circle":
            {
                double cx = ParseDouble(shape.Attribute("cx")?.Value, 0);
                double cy = ParseDouble(shape.Attribute("cy")?.Value, 0);
                double r = ParseDouble(shape.Attribute("r")?.Value, 0);
                if (r <= 0) return null;
                return BuildEllipseSegments(cx, cy, r, r, m);
            }
            case "ellipse":
            {
                double cx = ParseDouble(shape.Attribute("cx")?.Value, 0);
                double cy = ParseDouble(shape.Attribute("cy")?.Value, 0);
                double rx = ParseDouble(shape.Attribute("rx")?.Value, 0);
                double ry = ParseDouble(shape.Attribute("ry")?.Value, 0);
                if (rx <= 0 || ry <= 0) return null;
                return BuildEllipseSegments(cx, cy, rx, ry, m);
            }
            case "polygon":
            {
                double[] nums = AffineMatrix2D.ParseNumberList(shape.Attribute("points")?.Value ?? string.Empty);
                if (nums.Length < 6) return null;
                var segs = new List<PathSegment>(nums.Length / 2 + 1);
                var p0 = m.TransformPoint(nums[0], nums[1]);
                segs.Add(new PathSegment(PathSegmentKind.MoveTo, X: p0.X, Y: p0.Y));
                for (int i = 2; i + 1 < nums.Length; i += 2)
                {
                    var pt = m.TransformPoint(nums[i], nums[i + 1]);
                    segs.Add(new PathSegment(PathSegmentKind.LineTo, X: pt.X, Y: pt.Y));
                }
                segs.Add(new PathSegment(PathSegmentKind.Close));
                return segs;
            }
            default:
                return null;
        }
    }

    private static void RenderUse(
        XElement el,
        EmfWriter writer,
        AffineMatrix2D m,
        InheritedStyle style,
        RenderContext ctx,
        int useDepth)
    {
        if (useDepth >= MaxUseDepth)
            return;

        string? href = el.Attribute(SvgHmiNamespaces.Xlink + "href")?.Value ?? el.Attribute("href")?.Value;
        if (string.IsNullOrWhiteSpace(href) || !href.StartsWith('#'))
            return;

        string targetId = href[1..].Trim();
        if (!ctx.ElementsById.TryGetValue(targetId, out XElement? target))
            return;

        double ux = ParseDouble(el.Attribute("x")?.Value, 0);
        double uy = ParseDouble(el.Attribute("y")?.Value, 0);
        AffineMatrix2D useMatrix = (ux != 0 || uy != 0)
            ? AffineMatrix2D.Multiply(m, AffineMatrix2D.Translate(ux, uy))
            : m;

        if (target.Name.LocalName == "symbol")
        {
            RenderChildren(target, writer, useMatrix, style, ctx, useDepth + 1);
        }
        else
        {
            RenderElement(target, writer, useMatrix, style, ctx, useDepth + 1);
        }
    }

    private static void RenderRect(XElement el, EmfWriter writer, AffineMatrix2D m, InheritedStyle style)
    {
        double x = ParseDouble(el.Attribute("x")?.Value, 0);
        double y = ParseDouble(el.Attribute("y")?.Value, 0);
        double w = ParseDouble(el.Attribute("width")?.Value, 0);
        double h = ParseDouble(el.Attribute("height")?.Value, 0);
        double rx = ParseDouble(el.Attribute("rx")?.Value, 0);
        double ry = ParseDouble(el.Attribute("ry")?.Value, rx);
        if (w <= 0 || h <= 0) return;

        bool isAxisAligned = Math.Abs(m.B) < 1e-6 && Math.Abs(m.C) < 1e-6;
        WithPenAndBrush(writer, style, m.ApproximateScale(), (hasFill, hasStroke) =>
        {
            if (isAxisAligned && m.A > 0 && m.D > 0)
            {
                var (x1, y1) = m.TransformPoint(x, y);
                var (x2, y2) = m.TransformPoint(x + w, y + h);
                writer.DrawRect(x1, y1, x2 - x1, y2 - y1, rx * m.A, ry * m.D);
            }
            else if (rx > 0.01 || ry > 0.01)
            {
                // Preserve rounded corners even under rotation / reflection via Bezier path
                List<PathSegment> segs = BuildRectSegments(x, y, w, h, rx, ry, m);
                writer.DrawPath(segs, hasFill, hasStroke);
            }
            else
            {
                var pts = new List<(double, double)>
                {
                    m.TransformPoint(x, y),
                    m.TransformPoint(x + w, y),
                    m.TransformPoint(x + w, y + h),
                    m.TransformPoint(x, y + h)
                };
                writer.DrawPolygon(pts);
            }
        });
    }

    private static List<PathSegment> BuildRectSegments(
        double x, double y, double w, double h, double rxIn, double ryIn, AffineMatrix2D m)
    {
        double rx = Math.Min(Math.Max(0, rxIn), w * 0.5);
        double ry = Math.Min(Math.Max(0, ryIn), h * 0.5);
        if (rx <= 0.01 && ry <= 0.01)
        {
            return
            [
                TransformSeg(new PathSegment(PathSegmentKind.MoveTo, X: x, Y: y), m),
                TransformSeg(new PathSegment(PathSegmentKind.LineTo, X: x + w, Y: y), m),
                TransformSeg(new PathSegment(PathSegmentKind.LineTo, X: x + w, Y: y + h), m),
                TransformSeg(new PathSegment(PathSegmentKind.LineTo, X: x, Y: y + h), m),
                new PathSegment(PathSegmentKind.Close)
            ];
        }

        double kx = rx * Kappa;
        double ky = ry * Kappa;
        double x2 = x + w;
        double y2 = y + h;

        return
        [
            TransformSeg(new PathSegment(PathSegmentKind.MoveTo, X: x + rx, Y: y), m),
            TransformSeg(new PathSegment(PathSegmentKind.LineTo, X: x2 - rx, Y: y), m),
            TransformSeg(new PathSegment(PathSegmentKind.CubicTo, x2 - rx + kx, y, x2, y + ry - ky, x2, y + ry), m),
            TransformSeg(new PathSegment(PathSegmentKind.LineTo, X: x2, Y: y2 - ry), m),
            TransformSeg(new PathSegment(PathSegmentKind.CubicTo, x2, y2 - ry + ky, x2 - rx + kx, y2, x2 - rx, y2), m),
            TransformSeg(new PathSegment(PathSegmentKind.LineTo, X: x + rx, Y: y2), m),
            TransformSeg(new PathSegment(PathSegmentKind.CubicTo, x + rx - kx, y2, x, y2 - ry + ky, x, y2 - ry), m),
            TransformSeg(new PathSegment(PathSegmentKind.LineTo, X: x, Y: y + ry), m),
            TransformSeg(new PathSegment(PathSegmentKind.CubicTo, x, y + ry - ky, x + rx - kx, y, x + rx, y), m),
            new PathSegment(PathSegmentKind.Close)
        ];
    }

    private static List<PathSegment> BuildEllipseSegments(double cx, double cy, double rx, double ry, AffineMatrix2D m)
    {
        double kx = rx * Kappa, ky = ry * Kappa;
        return
        [
            TransformSeg(new PathSegment(PathSegmentKind.MoveTo, X: cx + rx, Y: cy), m),
            TransformSeg(new PathSegment(PathSegmentKind.CubicTo, cx + rx, cy + ky, cx + kx, cy + ry, cx, cy + ry), m),
            TransformSeg(new PathSegment(PathSegmentKind.CubicTo, cx - kx, cy + ry, cx - rx, cy + ky, cx - rx, cy), m),
            TransformSeg(new PathSegment(PathSegmentKind.CubicTo, cx - rx, cy - ky, cx - kx, cy - ry, cx, cy - ry), m),
            TransformSeg(new PathSegment(PathSegmentKind.CubicTo, cx + kx, cy - ry, cx + rx, cy - ky, cx + rx, cy), m),
            new PathSegment(PathSegmentKind.Close)
        ];
    }

    private static void RenderCircle(XElement el, EmfWriter writer, AffineMatrix2D m, InheritedStyle style)
    {
        double cx = ParseDouble(el.Attribute("cx")?.Value, 0);
        double cy = ParseDouble(el.Attribute("cy")?.Value, 0);
        double r = ParseDouble(el.Attribute("r")?.Value, 0);
        if (r <= 0) return;
        RenderEllipseGeometry(cx, cy, r, r, writer, m, style);
    }

    private static void RenderEllipse(XElement el, EmfWriter writer, AffineMatrix2D m, InheritedStyle style)
    {
        double cx = ParseDouble(el.Attribute("cx")?.Value, 0);
        double cy = ParseDouble(el.Attribute("cy")?.Value, 0);
        double rx = ParseDouble(el.Attribute("rx")?.Value, 0);
        double ry = ParseDouble(el.Attribute("ry")?.Value, 0);
        if (rx <= 0 || ry <= 0) return;
        RenderEllipseGeometry(cx, cy, rx, ry, writer, m, style);
    }

    private static void RenderEllipseGeometry(double cx, double cy, double rx, double ry, EmfWriter writer, AffineMatrix2D m, InheritedStyle style)
    {
        bool isAxisAligned = Math.Abs(m.B) < 1e-6 && Math.Abs(m.C) < 1e-6;
        WithPenAndBrush(writer, style, m.ApproximateScale(), (hasFill, hasStroke) =>
        {
            if (isAxisAligned)
            {
                var (tcx, tcy) = m.TransformPoint(cx, cy);
                writer.DrawEllipse(tcx, tcy, rx * Math.Abs(m.A), ry * Math.Abs(m.D));
            }
            else
            {
                List<PathSegment> segs = BuildEllipseSegments(cx, cy, rx, ry, m);
                writer.DrawPath(segs, hasFill, hasStroke);
            }
        });
    }

    private static void RenderLine(XElement el, EmfWriter writer, AffineMatrix2D m, InheritedStyle style)
    {
        double x1 = ParseDouble(el.Attribute("x1")?.Value, 0);
        double y1 = ParseDouble(el.Attribute("y1")?.Value, 0);
        double x2 = ParseDouble(el.Attribute("x2")?.Value, 0);
        double y2 = ParseDouble(el.Attribute("y2")?.Value, 0);

        InheritedStyle lineStyle = style with { HasFill = false, Fill = null };
        WithPenAndBrush(writer, lineStyle, m.ApproximateScale(), (_, _) =>
        {
            writer.DrawPolyline([m.TransformPoint(x1, y1), m.TransformPoint(x2, y2)]);
        });
    }

    private static void RenderPoly(XElement el, EmfWriter writer, AffineMatrix2D m, InheritedStyle style, bool closed)
    {
        double[] nums = AffineMatrix2D.ParseNumberList(el.Attribute("points")?.Value ?? string.Empty);
        if (nums.Length < 4) return;
        var pts = new List<(double, double)>(nums.Length / 2);
        for (int i = 0; i + 1 < nums.Length; i += 2)
            pts.Add(m.TransformPoint(nums[i], nums[i + 1]));

        InheritedStyle eff = closed ? style : style with { HasFill = false, Fill = null };
        WithPenAndBrush(writer, eff, m.ApproximateScale(), (_, _) =>
        {
            if (closed) writer.DrawPolygon(pts);
            else writer.DrawPolyline(pts);
        });
    }

    private static void RenderPath(XElement el, EmfWriter writer, AffineMatrix2D m, InheritedStyle style)
    {
        List<PathSegment> segs = SvgPathParser.Parse(el.Attribute("d")?.Value);
        if (segs.Count == 0) return;

        var transformed = new List<PathSegment>(segs.Count);
        foreach (PathSegment s in segs)
            transformed.Add(TransformSeg(s, m));

        if (style.FillRuleEvenOdd)
            writer.SetPolyFillMode(evenOdd: true);

        WithPenAndBrush(writer, style, m.ApproximateScale(), (hasFill, hasStroke) =>
        {
            writer.DrawPath(transformed, hasFill, hasStroke);
        });

        if (style.FillRuleEvenOdd)
            writer.SetPolyFillMode(evenOdd: false);
    }

    private static void RenderText(XElement el, EmfWriter writer, AffineMatrix2D m, InheritedStyle style)
    {
        string text = el.Value.Trim();
        if (string.IsNullOrEmpty(text)) return;

        double x = ParseDouble(el.Attribute("x")?.Value, 0);
        double y = ParseDouble(el.Attribute("y")?.Value, 0);
        var (tx, ty) = m.TransformPoint(x, y);
        double scaledSize = Math.Max(4.0, style.FontSize * m.ApproximateScale());
        HmiColor color = style.HasFill && style.Fill.HasValue ? style.Fill.Value : HmiColor.FromRgb(0, 0, 0);

        writer.DrawText(text, tx, ty, scaledSize, style.FontFamily, style.Bold, color, style.TextAnchor, style.DominantBaseline);
    }

    private static PathSegment TransformSeg(PathSegment s, AffineMatrix2D m) => s.Kind switch
    {
        PathSegmentKind.MoveTo => BuildMoved(PathSegmentKind.MoveTo, m.TransformPoint(s.X, s.Y)),
        PathSegmentKind.LineTo => BuildMoved(PathSegmentKind.LineTo, m.TransformPoint(s.X, s.Y)),
        PathSegmentKind.CubicTo => BuildCubic(
            m.TransformPoint(s.X1, s.Y1),
            m.TransformPoint(s.X2, s.Y2),
            m.TransformPoint(s.X, s.Y)),
        _ => s
    };

    private static PathSegment BuildMoved(PathSegmentKind kind, (double X, double Y) p) =>
        new(kind, X: p.X, Y: p.Y);

    private static PathSegment BuildCubic((double X, double Y) c1, (double X, double Y) c2, (double X, double Y) e) =>
        new(PathSegmentKind.CubicTo, c1.X, c1.Y, c2.X, c2.Y, e.X, e.Y);

    private static void WithPenAndBrush(
        EmfWriter writer, InheritedStyle style, double scale, Action<bool, bool> drawAction)
    {
        bool hasFill = style.HasFill && style.Fill.HasValue && style.Fill.Value.A > 0 && style.FillOpacity > 0.001;
        bool hasStroke = style.Stroke.HasValue && style.Stroke.Value.A > 0 && style.StrokeWidth > 0 && style.StrokeOpacity > 0.001;
        if (!hasFill && !hasStroke) return;

        double[]? scaledDash = null;
        if (hasStroke && style.StrokeDashArray is { Length: > 0 })
            scaledDash = style.StrokeDashArray.Select(d => d * scale).ToArray();

        uint brush = hasFill ? writer.CreateSolidBrush(style.Fill!.Value) : writer.CreateNullBrush();
        uint pen = writer.CreateExtPen(
            hasStroke ? style.Stroke : null,
            style.StrokeWidth * scale,
            style.StrokeLineCap,
            style.StrokeLineJoin,
            scaledDash);

        writer.SelectObject(brush);
        writer.SelectObject(pen);
        drawAction(hasFill, hasStroke);
        // Deselect stock objects before deleting GDI handles per MS-EMF / Win32 GDI spec
        writer.SelectObject(EmfWriter.STOCK_NULL_BRUSH);
        writer.SelectObject(EmfWriter.STOCK_NULL_PEN);
        writer.DeleteObject(brush);
        writer.DeleteObject(pen);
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

        bool evenOdd = parent.FillRuleEvenOdd;
        string? frStr = GetAttrOrStyle(el, inlineStyle, "fill-rule");
        if (frStr is not null)
            evenOdd = frStr.Equals("evenodd", StringComparison.OrdinalIgnoreCase);

        string ff = GetAttrOrStyle(el, inlineStyle, "font-family") ?? parent.FontFamily;
        double fs = ParseDouble(GetAttrOrStyle(el, inlineStyle, "font-size"), parent.FontSize);
        string? fw = GetAttrOrStyle(el, inlineStyle, "font-weight");
        bool bold = fw is not null
            ? (fw.Equals("bold", StringComparison.OrdinalIgnoreCase) || (int.TryParse(fw, out int wv) && wv >= 600))
            : parent.Bold;
        string anchor = GetAttrOrStyle(el, inlineStyle, "text-anchor") ?? parent.TextAnchor;
        string baseline = GetAttrOrStyle(el, inlineStyle, "dominant-baseline") ?? parent.DominantBaseline;

        return new InheritedStyle(
            fill, hasFill, fillOpacity, stroke, sw, strokeOpacity,
            lineCap, lineJoin, dashArray, evenOdd, ff, fs, bold, anchor, baseline);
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

            var stopColors = new List<HmiColor>();
            foreach (XElement stop in g.Elements().Where(e => e.Name.LocalName == "stop"))
            {
                var st = ParseInlineStyle(stop.Attribute("style")?.Value);
                string? sc = GetAttrOrStyle(stop, st, "stop-color");
                if (HmiColor.TryParse(sc, out HmiColor c))
                    stopColors.Add(c);
            }

            if (stopColors.Count > 0)
            {
                // Pick representative middle stop color so metallic/shaded bodies stay clean in GDI
                map[id] = stopColors[stopColors.Count / 2];
            }
        }
        return map;
    }

    private static Dictionary<string, XElement> CollectClipPaths(XElement root)
    {
        var map = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement cp in root.Descendants().Where(e => e.Name.LocalName == "clipPath"))
        {
            string? id = cp.Attribute("id")?.Value;
            if (!string.IsNullOrWhiteSpace(id))
                map[id] = cp;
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

    private static string? GetAttrOrStyle(XElement el, Dictionary<string, string> style, string name)
    {
        if (style.TryGetValue(name, out string? sv)) return sv;
        return el.Attribute(name)?.Value;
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
        if (cleaned.EndsWith("px", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[..^2];
        else if (cleaned.EndsWith("pt", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[..^2];
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
    }
}

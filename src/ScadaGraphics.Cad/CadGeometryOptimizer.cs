using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ScadaGraphics.Core.SvgHmi;

namespace ScadaGraphics.Cad;

internal abstract record CadPrimitive(string Layer, string StrokeHex, string? FillHex);

internal sealed record CadPolylinePrimitive(
    string Layer,
    string StrokeHex,
    string? FillHex,
    List<(double X, double Y)> Points,
    bool IsClosed,
    bool EvenOddFill = false) : CadPrimitive(Layer, StrokeHex, FillHex);

internal sealed record CadCompoundPathPrimitive(
    string Layer,
    string StrokeHex,
    string? FillHex,
    List<List<(double X, double Y)>> Loops,
    bool EvenOddFill = true) : CadPrimitive(Layer, StrokeHex, FillHex);

internal sealed record CadCirclePrimitive(
    string Layer,
    string StrokeHex,
    string? FillHex,
    double Cx,
    double Cy,
    double Radius) : CadPrimitive(Layer, StrokeHex, FillHex);

internal sealed record CadEllipsePrimitive(
    string Layer,
    string StrokeHex,
    string? FillHex,
    double Cx,
    double Cy,
    double Rx,
    double Ry,
    double RotationRad) : CadPrimitive(Layer, StrokeHex, FillHex);

internal sealed record CadTextPrimitive(
    string Layer,
    string TextColorHex,
    double X,
    double Y,
    double Height,
    double RotationDeg,
    string Text) : CadPrimitive(Layer, TextColorHex, TextColorHex);

/// <summary>
/// Optimizes raw AutoCAD geometry into lightweight, SCADA-ready SVG grouped cleanly by CAD layer
/// (<c>&lt;g id="layer-..."&gt;</c>): noisy-layer filtering, Y-axis normalization, tiny-segment culling,
/// Ramer-Douglas-Peucker polyline simplification, precision rounding, and layer path merging.
/// </summary>
public static partial class CadGeometryOptimizer
{
    public static bool IsNoisyLayerName(string layerName, IReadOnlyList<string> patterns)
    {
        if (string.IsNullOrWhiteSpace(layerName) || patterns.Count == 0)
            return false;

        string trimmed = layerName.Trim();
        foreach (string pattern in patterns)
        {
            if (MatchesWildcard(trimmed, pattern))
                return true;
        }
        return false;
    }

    public static bool MatchesWildcard(string text, string pattern)
    {
        if (string.IsNullOrEmpty(pattern))
            return false;

        int t = 0, p = 0, starIdx = -1, matchIdx = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
            {
                t++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                starIdx = p;
                matchIdx = t;
                p++;
            }
            else if (starIdx != -1)
            {
                p = starIdx + 1;
                matchIdx++;
                t = matchIdx;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;

        return p == pattern.Length;
    }

    /// <summary>
    /// Iterative Ramer-Douglas-Peucker polyline simplification (stack-safe for huge CAD splines/contours).
    /// </summary>
    public static List<(double X, double Y)> SimplifyPolylineRdp(
        IReadOnlyList<(double X, double Y)> points,
        double tolerance,
        bool isClosed)
    {
        if (points.Count <= 2 || tolerance <= 0)
            return [.. points];

        if (!isClosed)
            return RunIterativeRdp(points, tolerance);

        if (points.Count <= 3)
            return [.. points];

        // Split closed ring at vertex farthest from points[0] so both halves simplify cleanly
        int splitIdx = 1;
        double maxD2 = -1;
        for (int i = 1; i < points.Count; i++)
        {
            double dx = points[i].X - points[0].X;
            double dy = points[i].Y - points[0].Y;
            double d2 = dx * dx + dy * dy;
            if (d2 > maxD2)
            {
                maxD2 = d2;
                splitIdx = i;
            }
        }

        var firstHalf = new List<(double X, double Y)>(splitIdx + 1);
        for (int i = 0; i <= splitIdx; i++)
            firstHalf.Add(points[i]);

        var secondHalf = new List<(double X, double Y)>(points.Count - splitIdx + 1);
        for (int i = splitIdx; i < points.Count; i++)
            secondHalf.Add(points[i]);
        secondHalf.Add(points[0]);

        List<(double X, double Y)> s1 = RunIterativeRdp(firstHalf, tolerance);
        List<(double X, double Y)> s2 = RunIterativeRdp(secondHalf, tolerance);

        var combined = new List<(double X, double Y)>(s1.Count + s2.Count);
        combined.AddRange(s1);
        for (int i = 1; i < s2.Count - 1; i++)
            combined.Add(s2[i]);

        return combined.Count >= 3 ? combined : [.. points.Take(3)];
    }

    private static List<(double X, double Y)> RunIterativeRdp(IReadOnlyList<(double X, double Y)> pts, double tol)
    {
        int n = pts.Count;
        bool[] keep = new bool[n];
        keep[0] = true;
        keep[n - 1] = true;

        double tolSq = tol * tol;
        var stack = new Stack<(int Start, int End)>();
        stack.Push((0, n - 1));

        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            if (end <= start + 1)
                continue;

            double maxDistSq = -1;
            int maxIdx = start;
            var a = pts[start];
            var b = pts[end];

            for (int i = start + 1; i < end; i++)
            {
                double dSq = PerpendicularDistanceSquared(pts[i], a, b);
                if (dSq > maxDistSq)
                {
                    maxDistSq = dSq;
                    maxIdx = i;
                }
            }

            if (maxDistSq > tolSq)
            {
                keep[maxIdx] = true;
                stack.Push((start, maxIdx));
                stack.Push((maxIdx, end));
            }
        }

        var result = new List<(double X, double Y)>();
        for (int i = 0; i < n; i++)
        {
            if (keep[i])
                result.Add(pts[i]);
        }
        return result;
    }

    private static double PerpendicularDistanceSquared((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-12)
        {
            double px = p.X - a.X;
            double py = p.Y - a.Y;
            return px * px + py * py;
        }

        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        double projX = a.X + t * dx;
        double projY = a.Y + t * dy;
        double ex = p.X - projX;
        double ey = p.Y - projY;
        return ex * ex + ey * ey;
    }

    internal static (string SvgXml, CadImportStats Stats) OptimizeAndBuildSvg(
        IReadOnlyList<CadPrimitive> allRawPrimitives,
        IReadOnlyList<CadPrimitive> filteredPrimitives,
        IReadOnlyList<string> droppedNoisyLayers,
        string sourceBlockName,
        CadImportOptions options)
    {
        int rawEntities = allRawPrimitives.Count;
        int rawVertices = CountVertices(allRawPrimitives);
        int rawEstimatedBytes = EstimateRawSvgBytes(allRawPrimitives);

        double targetSize = Math.Clamp(options.TargetSize, 32, 4096);
        double padRatio = Math.Clamp(options.PaddingPercent, 0, 25) / 100.0;
        int decimals = Math.Clamp(options.DecimalPlaces, 0, 4);
        double simplifyTol = Math.Max(0, options.SimplifyTolerance);
        double minFeature = Math.Max(0, options.MinFeatureSize);
        double strokeWidth = Math.Clamp(options.StrokeWidth, 0.25, 16.0);

        // Compute world bounding box over filtered primitives
        if (!TryComputeWorldBounds(filteredPrimitives, out double minX, out double minY, out double maxX, out double maxY))
        {
            string emptySvg = BuildEmptySvg(targetSize, targetSize);
            int emptyBytes = Encoding.UTF8.GetByteCount(emptySvg);
            var emptyStats = new CadImportStats(
                rawEntities, 0, 0, rawVertices, 0,
                rawEstimatedBytes, emptyBytes,
                rawEstimatedBytes > 0 ? Math.Round((1.0 - (double)emptyBytes / rawEstimatedBytes) * 100.0, 1) : 0,
                rawVertices > 0 ? 100.0 : 0,
                droppedNoisyLayers, [], sourceBlockName, targetSize, targetSize);
            return (emptySvg, emptyStats);
        }

        double worldW = Math.Max(1e-6, maxX - minX);
        double worldH = Math.Max(1e-6, maxY - minY);
        double usable = targetSize * (1.0 - 2.0 * padRatio);
        double scale = usable / Math.Max(worldW, worldH);
        double pad = targetSize * padRatio;

        double vbW = Math.Max(16.0, Math.Round(worldW * scale + 2.0 * pad, decimals));
        double vbH = Math.Max(16.0, Math.Round(worldH * scale + 2.0 * pad, decimals));

        (double X, double Y) ToSvg(double cadX, double cadY) =>
            (pad + (cadX - minX) * scale, pad + (maxY - cadY) * scale);

        // Normalize + simplify + cull primitives grouped by CAD layer
        var layerOrder = new List<string>();
        var layerBuckets = new Dictionary<string, List<CadPrimitive>>(StringComparer.OrdinalIgnoreCase);

        void AddToLayer(CadPrimitive p)
        {
            if (!layerBuckets.TryGetValue(p.Layer, out var bucket))
            {
                bucket = [];
                layerBuckets[p.Layer] = bucket;
                layerOrder.Add(p.Layer);
            }
            bucket.Add(p);
        }

        int optimizedVertices = 0;

        foreach (CadPrimitive raw in filteredPrimitives)
        {
            switch (raw)
            {
                case CadPolylinePrimitive pl:
                {
                    if (pl.Points.Count < 2) continue;

                    var normPts = new List<(double X, double Y)>(pl.Points.Count);
                    double dedupDistSq = Math.Pow(Math.Max(1e-4, minFeature * 0.25), 2);
                    foreach (var pt in pl.Points)
                    {
                        var sp = ToSvg(pt.X, pt.Y);
                        if (normPts.Count == 0 || DistSq(normPts[^1], sp) > dedupDistSq)
                            normPts.Add(sp);
                    }

                    // Remove closing duplicate vertex if IsClosed
                    if (pl.IsClosed && normPts.Count > 2 && DistSq(normPts[0], normPts[^1]) <= dedupDistSq)
                        normPts.RemoveAt(normPts.Count - 1);

                    if ((pl.IsClosed && normPts.Count < 3) || (!pl.IsClosed && normPts.Count < 2))
                        continue;

                    // Cull tiny features
                    if (minFeature > 0 && MeasureExtent(normPts, pl.IsClosed) < minFeature)
                        continue;

                    List<(double X, double Y)> simplified = simplifyTol > 0
                        ? SimplifyPolylineRdp(normPts, simplifyTol, pl.IsClosed)
                        : normPts;

                    // Round coordinates and remove any vertices collapsed by rounding
                    var rounded = new List<(double X, double Y)>(simplified.Count);
                    foreach (var p in simplified)
                    {
                        var rp = (Math.Round(p.X, decimals), Math.Round(p.Y, decimals));
                        if (rounded.Count == 0 || rounded[^1] != rp)
                            rounded.Add(rp);
                    }
                    if (pl.IsClosed && rounded.Count > 2 && rounded[0] == rounded[^1])
                        rounded.RemoveAt(rounded.Count - 1);

                    if ((pl.IsClosed && rounded.Count < 3) || (!pl.IsClosed && rounded.Count < 2))
                        continue;

                    optimizedVertices += rounded.Count;
                    AddToLayer(pl with { Points = rounded });
                    break;
                }

                case CadCompoundPathPrimitive cp:
                {
                    if (cp.Loops.Count == 0) continue;
                    var optimizedLoops = new List<List<(double X, double Y)>>(cp.Loops.Count);
                    double dedupDistSq = Math.Pow(Math.Max(1e-4, minFeature * 0.25), 2);

                    foreach (var rawLoop in cp.Loops)
                    {
                        if (rawLoop.Count < 3) continue;
                        var normPts = new List<(double X, double Y)>(rawLoop.Count);
                        foreach (var pt in rawLoop)
                        {
                            var sp = ToSvg(pt.X, pt.Y);
                            if (normPts.Count == 0 || DistSq(normPts[^1], sp) > dedupDistSq)
                                normPts.Add(sp);
                        }
                        if (normPts.Count > 2 && DistSq(normPts[0], normPts[^1]) <= dedupDistSq)
                            normPts.RemoveAt(normPts.Count - 1);
                        if (normPts.Count < 3) continue;
                        if (minFeature > 0 && MeasureExtent(normPts, isClosed: true) < minFeature)
                            continue;

                        List<(double X, double Y)> simplified = simplifyTol > 0
                            ? SimplifyPolylineRdp(normPts, simplifyTol, isClosed: true)
                            : normPts;

                        var rounded = new List<(double X, double Y)>(simplified.Count);
                        foreach (var p in simplified)
                        {
                            var rp = (Math.Round(p.X, decimals), Math.Round(p.Y, decimals));
                            if (rounded.Count == 0 || rounded[^1] != rp)
                                rounded.Add(rp);
                        }
                        if (rounded.Count > 2 && rounded[0] == rounded[^1])
                            rounded.RemoveAt(rounded.Count - 1);
                        if (rounded.Count < 3) continue;

                        optimizedVertices += rounded.Count;
                        optimizedLoops.Add(rounded);
                    }

                    if (optimizedLoops.Count > 0)
                        AddToLayer(cp with { Loops = optimizedLoops });
                    break;
                }

                case CadCirclePrimitive c:
                {
                    double r = c.Radius * scale;
                    if (minFeature > 0 && r * 2.0 < minFeature)
                        continue;
                    double roundedR = Math.Round(r, decimals);
                    if (roundedR <= 0)
                        continue;
                    var (cx, cy) = ToSvg(c.Cx, c.Cy);
                    optimizedVertices += 4;
                    AddToLayer(c with
                    {
                        Cx = Math.Round(cx, decimals),
                        Cy = Math.Round(cy, decimals),
                        Radius = roundedR
                    });
                    break;
                }

                case CadEllipsePrimitive e:
                {
                    double rx = e.Rx * scale;
                    double ry = e.Ry * scale;
                    if (minFeature > 0 && Math.Max(rx, ry) * 2.0 < minFeature)
                        continue;
                    double roundedRx = Math.Round(rx, decimals);
                    double roundedRy = Math.Round(ry, decimals);
                    if (roundedRx <= 0 || roundedRy <= 0)
                        continue;
                    var (cx, cy) = ToSvg(e.Cx, e.Cy);
                    optimizedVertices += 4;
                    // Negate rotation because Y-axis flips from CAD Y-up to SVG Y-down
                    AddToLayer(e with
                    {
                        Cx = Math.Round(cx, decimals),
                        Cy = Math.Round(cy, decimals),
                        Rx = roundedRx,
                        Ry = roundedRy,
                        RotationRad = -e.RotationRad
                    });
                    break;
                }

                case CadTextPrimitive t:
                {
                    if (string.IsNullOrWhiteSpace(t.Text)) continue;
                    var (tx, ty) = ToSvg(t.X, t.Y);
                    double fontSize = Math.Clamp(t.Height * scale, 4.0, targetSize * 0.25);
                    if (minFeature > 0 && fontSize < Math.Max(2.0, minFeature))
                        continue;
                    optimizedVertices += 1;
                    AddToLayer(t with
                    {
                        X = Math.Round(tx, decimals),
                        Y = Math.Round(ty, decimals),
                        Height = Math.Round(fontSize, decimals),
                        RotationDeg = Math.Round(-t.RotationDeg, 1)
                    });
                    break;
                }
            }
        }

        // Build clean SVG DOM grouped by layer (<g id="layer-...">)
        var root = new XElement(SvgHmiNamespaces.Svg + "svg",
            new XAttribute("viewBox", $"0 0 {Fmt(vbW, decimals)} {Fmt(vbH, decimals)}"),
            new XAttribute("width", Fmt(vbW, decimals)),
            new XAttribute("height", Fmt(vbH, decimals)),
            new XAttribute("preserveAspectRatio", "xMidYMid"));

        int outputElements = 0;
        var usedLayerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var includedLayers = new List<string>();
        string swText = Fmt(strokeWidth, Math.Max(1, decimals));

        foreach (string layerName in layerOrder)
        {
            List<CadPrimitive> items = layerBuckets[layerName];
            if (items.Count == 0) continue;

            string layerId = AllocateUniqueLayerId(layerName, usedLayerIds);
            var layerGrp = new XElement(SvgHmiNamespaces.Svg + "g", new XAttribute("id", layerId));
            includedLayers.Add(layerName);

            if (options.MergePathsByStyle)
            {
                // Merge open stroke-only polylines sharing identical stroke color into one compact chained <path>
                var openStrokeByColor = new Dictionary<string, List<List<(double X, double Y)>>>(StringComparer.OrdinalIgnoreCase);

                foreach (CadPrimitive item in items)
                {
                    if (item is CadPolylinePrimitive pl && !pl.IsClosed && pl.FillHex is null)
                    {
                        if (!openStrokeByColor.TryGetValue(pl.StrokeHex, out var chains))
                        {
                            chains = [];
                            openStrokeByColor[pl.StrokeHex] = chains;
                        }
                        chains.Add(pl.Points);
                    }
                    else
                    {
                        XElement? el = BuildSingleElement(item, swText, decimals);
                        if (el is not null)
                        {
                            layerGrp.Add(el);
                            outputElements++;
                        }
                    }
                }

                foreach (var kv in openStrokeByColor)
                {
                    var (closedLoops, openPathData) = BuildChainedStrokePaths(kv.Value, decimals);

                    // Closed loops discovered by chaining touching CAD LINEs (e.g. 4-line square tanks)
                    // are emitted as clean closed <path ... Z> elements so 1-click BodyColor / FillLevelClip works on them.
                    foreach (string closedD in closedLoops)
                    {
                        layerGrp.Add(new XElement(SvgHmiNamespaces.Svg + "path",
                            new XAttribute("d", closedD),
                            new XAttribute("fill", "none"),
                            new XAttribute("stroke", kv.Key),
                            new XAttribute("stroke-width", swText),
                            new XAttribute("stroke-linecap", "round"),
                            new XAttribute("stroke-linejoin", "round")));
                        outputElements++;
                    }

                    if (!string.IsNullOrEmpty(openPathData))
                    {
                        layerGrp.Add(new XElement(SvgHmiNamespaces.Svg + "path",
                            new XAttribute("d", openPathData),
                            new XAttribute("fill", "none"),
                            new XAttribute("stroke", kv.Key),
                            new XAttribute("stroke-width", swText),
                            new XAttribute("stroke-linecap", "round"),
                            new XAttribute("stroke-linejoin", "round")));
                        outputElements++;
                    }
                }
            }
            else
            {
                foreach (CadPrimitive item in items)
                {
                    XElement? el = BuildSingleElement(item, swText, decimals);
                    if (el is not null)
                    {
                        layerGrp.Add(el);
                        outputElements++;
                    }
                }
            }

            if (layerGrp.HasElements)
                root.Add(layerGrp);
        }

        var xdoc = new XDocument(root);
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.Append(xdoc.ToString(SaveOptions.DisableFormatting));
        string svgXml = sb.ToString();

        int outputBytes = Encoding.UTF8.GetByteCount(svgXml);
        double sizeReduction = rawEstimatedBytes > 0
            ? Math.Round((1.0 - (double)outputBytes / rawEstimatedBytes) * 100.0, 1)
            : 0.0;
        double vertexReduction = rawVertices > 0
            ? Math.Round((1.0 - (double)optimizedVertices / rawVertices) * 100.0, 1)
            : 0.0;

        var stats = new CadImportStats(
            RawEntityCount: rawEntities,
            FilteredEntityCount: filteredPrimitives.Count,
            OutputElementCount: outputElements,
            RawVertexCount: rawVertices,
            OptimizedVertexCount: optimizedVertices,
            RawEstimatedSvgBytes: rawEstimatedBytes,
            OutputBytes: outputBytes,
            SizeReductionPercent: sizeReduction,
            VertexReductionPercent: vertexReduction,
            DroppedNoisyLayers: droppedNoisyLayers,
            IncludedLayers: includedLayers,
            SourceBlockName: sourceBlockName,
            ViewBoxWidth: vbW,
            ViewBoxHeight: vbH);

        return (svgXml, stats);
    }

    private static XElement? BuildSingleElement(CadPrimitive item, string swText, int decimals)
    {
        switch (item)
        {
            case CadPolylinePrimitive pl:
            {
                if (!pl.IsClosed && pl.Points.Count == 2 && pl.FillHex is null)
                {
                    return new XElement(SvgHmiNamespaces.Svg + "line",
                        new XAttribute("x1", Fmt(pl.Points[0].X, decimals)),
                        new XAttribute("y1", Fmt(pl.Points[0].Y, decimals)),
                        new XAttribute("x2", Fmt(pl.Points[1].X, decimals)),
                        new XAttribute("y2", Fmt(pl.Points[1].Y, decimals)),
                        new XAttribute("stroke", pl.StrokeHex),
                        new XAttribute("stroke-width", swText),
                        new XAttribute("stroke-linecap", "round"));
                }

                var d = new StringBuilder(pl.Points.Count * 10);
                d.Append('M').Append(Fmt(pl.Points[0].X, decimals)).Append(' ').Append(Fmt(pl.Points[0].Y, decimals));
                for (int i = 1; i < pl.Points.Count; i++)
                    d.Append('L').Append(Fmt(pl.Points[i].X, decimals)).Append(' ').Append(Fmt(pl.Points[i].Y, decimals));
                if (pl.IsClosed)
                    d.Append('Z');

                var el = new XElement(SvgHmiNamespaces.Svg + "path",
                    new XAttribute("d", d.ToString()),
                    new XAttribute("fill", pl.FillHex ?? "none"),
                    new XAttribute("stroke", pl.StrokeHex),
                    new XAttribute("stroke-width", swText),
                    new XAttribute("stroke-linejoin", "round"),
                    new XAttribute("stroke-linecap", "round"));
                if (pl.EvenOddFill)
                    el.SetAttributeValue("fill-rule", "evenodd");
                return el;
            }

            case CadCompoundPathPrimitive cp:
            {
                var d = new StringBuilder(cp.Loops.Count * 48);
                foreach (var loop in cp.Loops)
                {
                    if (loop.Count < 3) continue;
                    if (d.Length > 0) d.Append(' ');
                    d.Append('M').Append(Fmt(loop[0].X, decimals)).Append(' ').Append(Fmt(loop[0].Y, decimals));
                    for (int i = 1; i < loop.Count; i++)
                        d.Append('L').Append(Fmt(loop[i].X, decimals)).Append(' ').Append(Fmt(loop[i].Y, decimals));
                    d.Append('Z');
                }
                if (d.Length == 0) return null;

                var el = new XElement(SvgHmiNamespaces.Svg + "path",
                    new XAttribute("d", d.ToString()),
                    new XAttribute("fill", cp.FillHex ?? "none"),
                    new XAttribute("stroke", cp.StrokeHex),
                    new XAttribute("stroke-width", swText),
                    new XAttribute("stroke-linejoin", "round"),
                    new XAttribute("stroke-linecap", "round"));
                if (cp.EvenOddFill)
                    el.SetAttributeValue("fill-rule", "evenodd");
                return el;
            }

            case CadCirclePrimitive c:
                return new XElement(SvgHmiNamespaces.Svg + "circle",
                    new XAttribute("cx", Fmt(c.Cx, decimals)),
                    new XAttribute("cy", Fmt(c.Cy, decimals)),
                    new XAttribute("r", Fmt(c.Radius, decimals)),
                    new XAttribute("fill", c.FillHex ?? "none"),
                    new XAttribute("stroke", c.StrokeHex),
                    new XAttribute("stroke-width", swText));

            case CadEllipsePrimitive e:
            {
                var el = new XElement(SvgHmiNamespaces.Svg + "ellipse",
                    new XAttribute("cx", Fmt(e.Cx, decimals)),
                    new XAttribute("cy", Fmt(e.Cy, decimals)),
                    new XAttribute("rx", Fmt(e.Rx, decimals)),
                    new XAttribute("ry", Fmt(e.Ry, decimals)),
                    new XAttribute("fill", e.FillHex ?? "none"),
                    new XAttribute("stroke", e.StrokeHex),
                    new XAttribute("stroke-width", swText));
                double deg = e.RotationRad * 180.0 / Math.PI;
                if (Math.Abs(deg % 360.0) > 0.1)
                    el.SetAttributeValue("transform", $"rotate({Fmt(deg, 1)} {Fmt(e.Cx, decimals)} {Fmt(e.Cy, decimals)})");
                return el;
            }

            case CadTextPrimitive t:
            {
                var el = new XElement(SvgHmiNamespaces.Svg + "text",
                    new XAttribute("x", Fmt(t.X, decimals)),
                    new XAttribute("y", Fmt(t.Y, decimals)),
                    new XAttribute("font-family", "Arial, Helvetica, sans-serif"),
                    new XAttribute("font-size", Fmt(t.Height, decimals)),
                    new XAttribute("fill", t.TextColorHex),
                    t.Text);
                if (Math.Abs(t.RotationDeg % 360.0) > 0.1)
                    el.SetAttributeValue("transform", $"rotate({Fmt(t.RotationDeg, 1)} {Fmt(t.X, decimals)} {Fmt(t.Y, decimals)})");
                return el;
            }

            default:
                return null;
        }
    }

    private static (List<string> ClosedLoopPaths, string OpenStrokePathData) BuildChainedStrokePaths(
        List<List<(double X, double Y)>> chains, int decimals)
    {
        var closedLoopPaths = new List<string>();
        if (chains.Count == 0) return (closedLoopPaths, string.Empty);

        // O(N) spatial-bucket bidirectional endpoint chaining across the entire layer
        const double cellSize = 0.25;
        const double joinEpsSq = 0.01; // 0.1 SVG unit tolerance

        static (long Qx, long Qy) BucketKey((double X, double Y) pt) =>
            ((long)Math.Floor(pt.X / cellSize), (long)Math.Floor(pt.Y / cellSize));

        var endpointBuckets = new Dictionary<(long, long), List<int>>(chains.Count * 2);
        void IndexEndpoint((double X, double Y) pt, int idx)
        {
            var key = BucketKey(pt);
            if (!endpointBuckets.TryGetValue(key, out var list))
            {
                list = [];
                endpointBuckets[key] = list;
            }
            list.Add(idx);
        }

        var remaining = new bool[chains.Count];
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].Count >= 2)
            {
                remaining[i] = true;
                IndexEndpoint(chains[i][0], i);
                IndexEndpoint(chains[i][^1], i);
            }
        }

        bool TryPopMatchingChain((double X, double Y) target, out int matchedIdx, out bool reverse)
        {
            var (bx, by) = BucketKey(target);
            for (long dx = -1; dx <= 1; dx++)
            {
                for (long dy = -1; dy <= 1; dy++)
                {
                    if (!endpointBuckets.TryGetValue((bx + dx, by + dy), out var candidates))
                        continue;

                    foreach (int j in candidates)
                    {
                        if (!remaining[j]) continue;
                        var cand = chains[j];
                        if (DistSq(target, cand[0]) <= joinEpsSq)
                        {
                            remaining[j] = false;
                            matchedIdx = j;
                            reverse = false;
                            return true;
                        }
                        if (DistSq(target, cand[^1]) <= joinEpsSq)
                        {
                            remaining[j] = false;
                            matchedIdx = j;
                            reverse = true;
                            return true;
                        }
                    }
                }
            }

            matchedIdx = -1;
            reverse = false;
            return false;
        }

        var openSb = new StringBuilder(chains.Count * 16);

        for (int startIdx = 0; startIdx < chains.Count; startIdx++)
        {
            if (!remaining[startIdx]) continue;
            remaining[startIdx] = false;

            var merged = new List<(double X, double Y)>(chains[startIdx]);

            // Extend forward (tail)
            while (TryPopMatchingChain(merged[^1], out int nextIdx, out bool rev))
            {
                var cand = chains[nextIdx];
                if (!rev)
                {
                    for (int k = 1; k < cand.Count; k++)
                        merged.Add(cand[k]);
                }
                else
                {
                    for (int k = cand.Count - 2; k >= 0; k--)
                        merged.Add(cand[k]);
                }
            }

            // Extend backward (head) — reverse merged, extend tail, reverse back
            if (DistSq(merged[0], merged[^1]) > joinEpsSq)
            {
                merged.Reverse();
                while (TryPopMatchingChain(merged[^1], out int prevIdx, out bool rev))
                {
                    var cand = chains[prevIdx];
                    if (!rev)
                    {
                        for (int k = 1; k < cand.Count; k++)
                            merged.Add(cand[k]);
                    }
                    else
                    {
                        for (int k = cand.Count - 2; k >= 0; k--)
                            merged.Add(cand[k]);
                    }
                }
                merged.Reverse();
            }

            // Detect closed loop formed from chained LINE/Arc entities
            if (merged.Count >= 4 && DistSq(merged[0], merged[^1]) <= joinEpsSq)
            {
                int loopEnd = merged.Count - 1;
                var loopSb = new StringBuilder(loopEnd * 10);
                loopSb.Append('M').Append(Fmt(merged[0].X, decimals)).Append(' ').Append(Fmt(merged[0].Y, decimals));
                for (int i = 1; i < loopEnd; i++)
                    loopSb.Append('L').Append(Fmt(merged[i].X, decimals)).Append(' ').Append(Fmt(merged[i].Y, decimals));
                loopSb.Append('Z');
                closedLoopPaths.Add(loopSb.ToString());
            }
            else
            {
                openSb.Append('M').Append(Fmt(merged[0].X, decimals)).Append(' ').Append(Fmt(merged[0].Y, decimals));
                for (int i = 1; i < merged.Count; i++)
                    openSb.Append('L').Append(Fmt(merged[i].X, decimals)).Append(' ').Append(Fmt(merged[i].Y, decimals));
            }
        }

        return (closedLoopPaths, openSb.ToString());
    }

    private static bool TryComputeWorldBounds(
        IReadOnlyList<CadPrimitive> items,
        out double minX, out double minY, out double maxX, out double maxY)
    {
        double lx1 = double.PositiveInfinity;
        double ly1 = double.PositiveInfinity;
        double lx2 = double.NegativeInfinity;
        double ly2 = double.NegativeInfinity;

        void Expand(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            if (x < lx1) lx1 = x;
            if (y < ly1) ly1 = y;
            if (x > lx2) lx2 = x;
            if (y > ly2) ly2 = y;
        }

        foreach (CadPrimitive item in items)
        {
            switch (item)
            {
                case CadPolylinePrimitive pl:
                    foreach (var (x, y) in pl.Points)
                        Expand(x, y);
                    break;
                case CadCompoundPathPrimitive cp:
                    foreach (var loop in cp.Loops)
                    {
                        foreach (var (x, y) in loop)
                            Expand(x, y);
                    }
                    break;
                case CadCirclePrimitive c:
                    Expand(c.Cx - c.Radius, c.Cy - c.Radius);
                    Expand(c.Cx + c.Radius, c.Cy + c.Radius);
                    break;
                case CadEllipsePrimitive e:
                    double r = Math.Max(e.Rx, e.Ry);
                    Expand(e.Cx - r, e.Cy - r);
                    Expand(e.Cx + r, e.Cy + r);
                    break;
                case CadTextPrimitive t:
                    Expand(t.X, t.Y);
                    Expand(t.X + t.Text.Length * t.Height * 0.55, t.Y + t.Height);
                    break;
            }
        }

        minX = lx1;
        minY = ly1;
        maxX = lx2;
        maxY = ly2;
        return double.IsFinite(minX) && double.IsFinite(minY) && double.IsFinite(maxX) && double.IsFinite(maxY);
    }

    private static int CountVertices(IReadOnlyList<CadPrimitive> primitives)
    {
        int total = 0;
        foreach (CadPrimitive p in primitives)
        {
            total += p switch
            {
                CadPolylinePrimitive pl => pl.Points.Count,
                CadCompoundPathPrimitive cp => cp.Loops.Sum(l => l.Count),
                CadCirclePrimitive => 4,
                CadEllipsePrimitive => 4,
                CadTextPrimitive => 1,
                _ => 0
            };
        }
        return total;
    }

    private static int EstimateRawSvgBytes(IReadOnlyList<CadPrimitive> primitives)
    {
        // Baseline unoptimized SVG size: 1 element tag per CAD entity + 4-decimal unrounded coords + full attributes
        int bytes = 180;
        foreach (CadPrimitive p in primitives)
        {
            bytes += p switch
            {
                CadPolylinePrimitive pl => 115 + pl.Points.Count * 20,
                CadCompoundPathPrimitive cp => 130 + cp.Loops.Sum(l => l.Count) * 20,
                CadCirclePrimitive => 125,
                CadEllipsePrimitive => 145,
                CadTextPrimitive t => 140 + Encoding.UTF8.GetByteCount(t.Text),
                _ => 96
            };
        }
        return bytes;
    }

    private static double MeasureExtent(List<(double X, double Y)> pts, bool isClosed)
    {
        if (!isClosed)
        {
            double len = 0;
            for (int i = 1; i < pts.Count; i++)
                len += Math.Sqrt(DistSq(pts[i - 1], pts[i]));
            return len;
        }

        double x1 = pts[0].X, y1 = pts[0].Y, x2 = pts[0].X, y2 = pts[0].Y;
        for (int i = 1; i < pts.Count; i++)
        {
            if (pts[i].X < x1) x1 = pts[i].X;
            if (pts[i].Y < y1) y1 = pts[i].Y;
            if (pts[i].X > x2) x2 = pts[i].X;
            if (pts[i].Y > y2) y2 = pts[i].Y;
        }
        double dx = x2 - x1;
        double dy = y2 - y1;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double DistSq((double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        return dx * dx + dy * dy;
    }

    private static string AllocateUniqueLayerId(string layerName, HashSet<string> used)
    {
        string clean = SafeLayerIdRegex().Replace(layerName.Trim().ToLowerInvariant(), "-").Trim('-');
        if (string.IsNullOrEmpty(clean))
            clean = "0";
        string baseId = $"layer-{clean}";
        string id = baseId;
        int n = 2;
        while (!used.Add(id))
            id = $"{baseId}-{n++}";
        return id;
    }

    private static string BuildEmptySvg(double w, double h) =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {Fmt(w, 1)} {Fmt(h, 1)}\" width=\"{Fmt(w, 1)}\" height=\"{Fmt(h, 1)}\" preserveAspectRatio=\"xMidYMid\" />";

    private static string Fmt(double v, int decimals)
    {
        if (Math.Abs(v) < 1e-9) return "0";
        double r = Math.Round(v, decimals);
        if (Math.Abs(r - Math.Round(r)) < 1e-6)
            return ((long)Math.Round(r)).ToString(CultureInfo.InvariantCulture);

        string fmt = decimals switch
        {
            0 => "0",
            1 => "0.#",
            2 => "0.##",
            3 => "0.###",
            _ => "0.####"
        };
        return r.ToString(fmt, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"[^a-z0-9_]+")]
    private static partial Regex SafeLayerIdRegex();
}

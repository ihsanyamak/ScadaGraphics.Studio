using ACadSharp;

namespace ScadaGraphics.Cad;

public enum CadCropMode
{
    /// <summary>
    /// AutoCAD Window selection (left-to-right drag): keeps only primitives fully enclosed inside
    /// the crop rectangle, automatically excluding external flow pipes extending outside.
    /// </summary>
    WindowInside,

    /// <summary>
    /// AutoCAD Crossing selection (right-to-left drag): keeps any primitive intersecting the crop rectangle.
    /// </summary>
    Crossing
}

public readonly record struct CadWorldBounds(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public double Area => Math.Max(0, Width) * Math.Max(0, Height);
    public bool IsValid =>
        double.IsFinite(MinX) && double.IsFinite(MinY) &&
        double.IsFinite(MaxX) && double.IsFinite(MaxY) &&
        MaxX >= MinX && MaxY >= MinY;

    public static CadWorldBounds Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

    public CadWorldBounds Normalized() => new(
        Math.Min(MinX, MaxX),
        Math.Min(MinY, MaxY),
        Math.Max(MinX, MaxX),
        Math.Max(MinY, MaxY));

    public bool ContainsPoint(double x, double y) =>
        x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;

    public bool ContainsBounds(CadWorldBounds inner) =>
        inner.MinX >= MinX && inner.MaxX <= MaxX &&
        inner.MinY >= MinY && inner.MaxY <= MaxY;

    public bool Intersects(CadWorldBounds other) =>
        other.MaxX >= MinX && other.MinX <= MaxX &&
        other.MaxY >= MinY && other.MinY <= MaxY;

    public CadWorldBounds Union(CadWorldBounds other)
    {
        if (!IsValid) return other;
        if (!other.IsValid) return this;
        return new CadWorldBounds(
            Math.Min(MinX, other.MinX),
            Math.Min(MinY, other.MinY),
            Math.Max(MaxX, other.MaxX),
            Math.Max(MaxY, other.MaxY));
    }

    public CadWorldBounds Inflate(double margin) =>
        new(MinX - margin, MinY - margin, MaxX + margin, MaxY + margin);
}

public sealed record CadBlockInstanceBox(
    string BlockName,
    int PrimitiveCount,
    CadWorldBounds Bounds,
    int Depth);

public sealed record CadViewportPolyline(
    string Layer,
    string StrokeHex,
    string? FillHex,
    float[] PointsXY,
    bool IsClosed,
    float MinX,
    float MinY,
    float MaxX,
    float MaxY);

public sealed record CadViewportCircle(
    string Layer,
    string StrokeHex,
    string? FillHex,
    float Cx,
    float Cy,
    float Radius);

public sealed record CadViewportEllipse(
    string Layer,
    string StrokeHex,
    string? FillHex,
    float Cx,
    float Cy,
    float Rx,
    float Ry,
    float RotationDeg);

public sealed record CadViewportText(
    string Layer,
    string ColorHex,
    float X,
    float Y,
    float Height,
    float RotationDeg,
    string Text);

/// <summary>
/// Lightweight vector scene in native CAD world coordinates (Y-up) for razor-sharp,
/// frustum-culled GPU/Skia rendering at arbitrary zoom levels plus instant block hit-testing.
/// </summary>
public sealed class CadViewportScene
{
    public CadWorldBounds WorldBounds { get; }
    public IReadOnlyList<CadViewportPolyline> Polylines { get; }
    public IReadOnlyList<CadViewportCircle> Circles { get; }
    public IReadOnlyList<CadViewportEllipse> Ellipses { get; }
    public IReadOnlyList<CadViewportText> Texts { get; }
    public IReadOnlyList<CadBlockInstanceBox> BlockInstances { get; }
    public int TotalPrimitiveCount => Polylines.Count + Circles.Count + Ellipses.Count + Texts.Count;

    public CadViewportScene(
        CadWorldBounds worldBounds,
        IReadOnlyList<CadViewportPolyline> polylines,
        IReadOnlyList<CadViewportCircle> circles,
        IReadOnlyList<CadViewportEllipse> ellipses,
        IReadOnlyList<CadViewportText> texts,
        IReadOnlyList<CadBlockInstanceBox> blockInstances)
    {
        WorldBounds = worldBounds;
        Polylines = polylines;
        Circles = circles;
        Ellipses = ellipses;
        Texts = texts;
        BlockInstances = blockInstances;
    }

    /// <summary>
    /// Finds the smallest-area AutoCAD INSERT block instance enclosing the given CAD world coordinate.
    /// </summary>
    public CadBlockInstanceBox? HitTestBlock(double worldX, double worldY)
    {
        CadBlockInstanceBox? best = null;
        double bestArea = double.PositiveInfinity;

        foreach (CadBlockInstanceBox box in BlockInstances)
        {
            if (box.PrimitiveCount < 1 || !box.Bounds.IsValid || box.Bounds.Area <= 1e-6)
                continue;
            if (!box.Bounds.ContainsPoint(worldX, worldY))
                continue;

            // Ignore giant sheet-sized blocks covering >85% of the whole drawing unless nothing smaller matches
            double area = box.Bounds.Area;
            if (area < bestArea)
            {
                bestArea = area;
                best = box;
            }
        }

        return best;
    }
}

public sealed class CadImportOptions
{
    /// <summary>
    /// Optional named CAD block to extract instead of ModelSpace (null or <c>*Model_Space</c> imports ModelSpace).
    /// </summary>
    public string? BlockName { get; set; }

    /// <summary>
    /// Optional world-space bounding box crop (in native CAD coordinates) to extract a single machine
    /// or equipment sub-drawing out of a large plant flowsheet.
    /// </summary>
    public CadWorldBounds? CropBounds { get; set; }

    /// <summary>
    /// Controls whether <see cref="CropBounds"/> uses AutoCAD Window (fully inside) or Crossing (intersecting) matching.
    /// </summary>
    public CadCropMode CropMode { get; set; } = CadCropMode.WindowInside;

    /// <summary>
    /// Optional explicit layer allowlist (case-insensitive). When non-empty, only these layers are imported.
    /// </summary>
    public HashSet<string>? IncludedLayers { get; set; }

    /// <summary>
    /// Optional explicit layer denylist (case-insensitive).
    /// </summary>
    public HashSet<string>? ExcludedLayers { get; set; }

    /// <summary>
    /// Automatically filters common noisy drafting layers (dimensions, borders, title blocks, grids, DEFPOINTS).
    /// </summary>
    public bool FilterNoisyLayers { get; set; } = true;

    public List<string> NoisyLayerPatterns { get; set; } =
    [
        "DEFPOINTS",
        "*DIM*",
        "*TITLE*",
        "*BORDER*",
        "*FRAME*",
        "*GRID*",
        "*AXIS*"
    ];

    public bool SkipHiddenLayers { get; set; } = true;
    public bool IncludeText { get; set; } = true;
    public bool IncludeHatches { get; set; } = true;

    /// <summary>
    /// Target maximum SVG viewBox dimension (width or height) after aspect-preserving normalization.
    /// </summary>
    public double TargetSize { get; set; } = 256.0;

    /// <summary>
    /// Outer margin percentage around normalized geometry.
    /// </summary>
    public double PaddingPercent { get; set; } = 4.0;

    /// <summary>
    /// Ramer-Douglas-Peucker simplification tolerance in normalized SVG units (0 disables simplification).
    /// </summary>
    public double SimplifyTolerance { get; set; } = 0.5;

    /// <summary>
    /// Culls degenerate segments, micro-polylines, and tiny circles smaller than this size in normalized SVG units.
    /// </summary>
    public double MinFeatureSize { get; set; } = 0.35;

    /// <summary>
    /// Coordinate decimal rounding precision (0..4). Lower values significantly reduce SVG byte size.
    /// </summary>
    public int DecimalPlaces { get; set; } = 1;

    /// <summary>
    /// Merges open stroke paths with identical style inside each layer into single compact <c>&lt;path&gt;</c> elements.
    /// </summary>
    public bool MergePathsByStyle { get; set; } = true;

    /// <summary>
    /// Default stroke width (in normalized SVG units) applied to CAD linework.
    /// </summary>
    public double StrokeWidth { get; set; } = 1.4;

    /// <summary>
    /// Remaps AutoCAD white / ACI-7 line colors to dark slate (<c>#2B323A</c>) so CAD linework stays crisp on light SCADA screens.
    /// </summary>
    public bool AutoRemapAciWhite { get; set; } = true;

    /// <summary>
    /// Traces the enclosed 2D outer body silhouette of wireframe CAD drawings (bridging T-junctions and
    /// small 1-2 px drafting gaps) and inserts a solid filled <c>&lt;g id="layer-body-silhouette"&gt;</c>
    /// polygon behind the CAD linework so WinCC <c>BodyColor</c>/<c>State</c>, WinCC OA <c>backCol</c>,
    /// and Citect <c>Fill -&gt; Color</c> recolor the entire equipment body with zero hollow gaps.
    /// </summary>
    public bool GenerateSolidBodySilhouette { get; set; }

    /// <summary>
    /// When <see cref="GenerateSolidBodySilhouette"/> emits a solid body polygon, converts neon CAD wireframe
    /// strokes to dark charcoal (<c>#1C242E</c>) so internal equipment details stay readable across all SCADA state colors.
    /// </summary>
    public bool HighContrastLinesOnSolidBody { get; set; } = true;

    /// <summary>Default fill color applied to the generated outer body silhouette polygon.</summary>
    public string SolidBodyFillHex { get; set; } = "#98A2AD";

    /// <summary>
    /// Curve sampling density (segments per spline / arc / hatch edge) prior to RDP simplification.
    /// </summary>
    public int CurveSamplePrecision { get; set; } = 24;

    /// <summary>
    /// Maximum nested <c>INSERT</c> block recursion depth to prevent runaway expansion.
    /// </summary>
    public int MaxBlockRecursionDepth { get; set; } = 16;
}

public sealed record CadLayerInfo(
    string Name,
    int EntityCount,
    string ColorHex,
    bool IsOn,
    bool IsFrozen,
    bool IsNoisyByDefault);

public sealed record CadBlockInfo(
    string Name,
    int EntityCount)
{
    public string DisplayLabel => Name.Equals(CadImporter.ModelSpaceName, StringComparison.OrdinalIgnoreCase)
        ? $"Full Drawing ({EntityCount:N0})"
        : $"{Name} ({EntityCount:N0})";
}

public sealed record CadDrawingSummary(
    string FileName,
    string Format,
    string CadVersion,
    IReadOnlyList<CadLayerInfo> Layers,
    IReadOnlyList<CadBlockInfo> Blocks,
    int TotalModelSpaceEntities);

public sealed record CadImportStats(
    int RawEntityCount,
    int FilteredEntityCount,
    int OutputElementCount,
    int RawVertexCount,
    int OptimizedVertexCount,
    int RawEstimatedSvgBytes,
    int OutputBytes,
    double SizeReductionPercent,
    double VertexReductionPercent,
    IReadOnlyList<string> DroppedNoisyLayers,
    IReadOnlyList<string> IncludedLayers,
    string SourceBlockName,
    double ViewBoxWidth,
    double ViewBoxHeight);

public sealed record CadImportResult(
    string SvgXml,
    CadImportStats Stats,
    CadDrawingSummary Summary,
    IReadOnlyList<string> Warnings);

internal sealed record CadExtractedCacheEntry(
    string SourceBlockName,
    List<CadPrimitive> Primitives,
    List<CadBlockInstanceBox> BlockInstances,
    List<string> Warnings);

/// <summary>
/// Holds a parsed <see cref="CadDocument"/> and extracted primitive caches in memory so desktop UI
/// can pan, zoom, box-crop, toggle layers, and tune RDP tolerances instantaneously without re-reading disk.
/// </summary>
public sealed class CadLoadedDocument
{
    public CadDocument Document { get; }
    public CadDrawingSummary Summary { get; }
    public IReadOnlyList<string> LoadWarnings { get; }

    internal Dictionary<string, CadExtractedCacheEntry> ExtractionCache { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal CadLoadedDocument(CadDocument document, CadDrawingSummary summary, IReadOnlyList<string> loadWarnings)
    {
        Document = document;
        Summary = summary;
        LoadWarnings = loadWarnings;
    }
}

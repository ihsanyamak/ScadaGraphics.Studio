using ACadSharp;

namespace ScadaGraphics.Cad;

public sealed class CadImportOptions
{
    /// <summary>
    /// Optional named CAD block to extract instead of ModelSpace (null or <c>*Model_Space</c> imports ModelSpace).
    /// </summary>
    public string? BlockName { get; set; }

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
    int EntityCount);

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

/// <summary>
/// Holds a parsed <see cref="CadDocument"/> in memory so desktop UI or batch pipelines can adjust
/// layer filters, target block, and RDP optimization tolerances instantaneously without re-reading disk.
/// </summary>
public sealed class CadLoadedDocument
{
    public CadDocument Document { get; }
    public CadDrawingSummary Summary { get; }
    public IReadOnlyList<string> LoadWarnings { get; }

    internal CadLoadedDocument(CadDocument document, CadDrawingSummary summary, IReadOnlyList<string> loadWarnings)
    {
        Document = document;
        Summary = summary;
        LoadWarnings = loadWarnings;
    }
}

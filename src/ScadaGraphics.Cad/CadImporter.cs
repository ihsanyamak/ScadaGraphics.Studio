using System.Text.RegularExpressions;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.SvgHmi;

namespace ScadaGraphics.Cad;

/// <summary>
/// Reads AutoCAD <c>.dwg</c> (R13–2018+) and <c>.dxf</c> (ASCII/Binary) drawings via MIT-licensed
/// <c>ACadSharp</c> without AutoCAD installed, extracts vector entities grouped by CAD layer (or a
/// selected named <c>BLOCK</c>), and optimizes them for lightweight SCADA HMI deployment.
/// </summary>
public static partial class CadImporter
{
    public const string ModelSpaceName = "*Model_Space";
    private const string DefaultCadStrokeHex = "#2B323A";

    public static CadLoadedDocument Load(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("CAD file path cannot be empty.", nameof(filePath));
        if (!File.Exists(filePath))
            throw new FileNotFoundException("AutoCAD .dwg/.dxf file not found.", filePath);

        string fileName = Path.GetFileName(filePath);
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        var warnings = new List<string>();

        void OnNotify(object? sender, NotificationEventArgs e)
        {
            if (warnings.Count < 50 && !string.IsNullOrWhiteSpace(e.Message))
                warnings.Add(e.Message);
        }

        CadDocument doc;
        string format;
        if (ext == ".dwg" || (ext != ".dxf" && LooksLikeDwgFile(filePath)))
        {
            format = "DWG";
            doc = DwgReader.Read(filePath, OnNotify);
        }
        else if (ext == ".dxf")
        {
            format = "DXF";
            doc = DxfReader.Read(filePath, OnNotify);
        }
        else
        {
            throw new NotSupportedException($"Unsupported CAD extension '{ext}'. Expected .dwg or .dxf.");
        }

        CadDrawingSummary summary = BuildSummary(doc, fileName, format);
        return new CadLoadedDocument(doc, summary, warnings);
    }

    public static CadLoadedDocument Load(Stream stream, string fileName)
    {
        ArgumentNullException.ThrowIfNull(stream);
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        var warnings = new List<string>();

        void OnNotify(object? sender, NotificationEventArgs e)
        {
            if (warnings.Count < 50 && !string.IsNullOrWhiteSpace(e.Message))
                warnings.Add(e.Message);
        }

        CadDocument doc;
        string format;
        if (ext == ".dwg")
        {
            format = "DWG";
            doc = DwgReader.Read(stream, OnNotify);
        }
        else if (ext == ".dxf")
        {
            format = "DXF";
            doc = DxfReader.Read(stream, OnNotify);
        }
        else if (stream.CanSeek && LooksLikeDwgStream(stream))
        {
            format = "DWG";
            doc = DwgReader.Read(stream, OnNotify);
        }
        else
        {
            throw new NotSupportedException($"Unsupported CAD extension '{ext}'. Expected .dwg or .dxf.");
        }

        CadDrawingSummary summary = BuildSummary(doc, fileName, format);
        return new CadLoadedDocument(doc, summary, warnings);
    }

    public static CadLoadedDocument FromDocument(CadDocument document, string fileName = "drawing.dwg")
    {
        ArgumentNullException.ThrowIfNull(document);
        string format = Path.GetExtension(fileName).Equals(".dxf", StringComparison.OrdinalIgnoreCase) ? "DXF" : "DWG";
        CadDrawingSummary summary = BuildSummary(document, fileName, format);
        return new CadLoadedDocument(document, summary, []);
    }

    public static CadDrawingSummary Inspect(string filePath) => Load(filePath).Summary;

    public static CadImportResult Import(string filePath, CadImportOptions? options = null) =>
        Import(Load(filePath), options);

    public static CadImportResult Import(CadLoadedDocument loaded, CadImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        CadImportOptions opts = options ?? new CadImportOptions();
        CadDocument doc = loaded.Document;

        var warnings = new List<string>(loaded.LoadWarnings);

        // Select source container (ModelSpace or named user Block)
        IEnumerable<Entity> sourceEntities;
        string sourceBlockName;
        if (string.IsNullOrWhiteSpace(opts.BlockName) ||
            opts.BlockName.Equals(ModelSpaceName, StringComparison.OrdinalIgnoreCase) ||
            opts.BlockName.Equals("ModelSpace", StringComparison.OrdinalIgnoreCase))
        {
            sourceEntities = doc.ModelSpace.Entities;
            sourceBlockName = ModelSpaceName;
        }
        else
        {
            BlockRecord? targetBlock = doc.BlockRecords
                .FirstOrDefault(b => string.Equals(b.Name, opts.BlockName, StringComparison.OrdinalIgnoreCase));
            if (targetBlock is null)
                throw new KeyNotFoundException($"CAD block '{opts.BlockName}' not found in '{loaded.Summary.FileName}'.");

            sourceEntities = targetBlock.Entities;
            sourceBlockName = targetBlock.Name;
        }

        var allRaw = new List<CadPrimitive>();
        var activeBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!sourceBlockName.Equals(ModelSpaceName, StringComparison.OrdinalIgnoreCase))
            activeBlocks.Add(sourceBlockName);

        ExtractEntityList(
            sourceEntities,
            AffineMatrix2D.Identity,
            parentLayer: null,
            parentLayerDef: null,
            parentColorHex: DefaultCadStrokeHex,
            depth: 0,
            activeBlocks,
            opts,
            allRaw,
            warnings);

        // Build layer visibility map from document table
        var layerTable = new Dictionary<string, Layer>(StringComparer.OrdinalIgnoreCase);
        foreach (Layer l in doc.Layers)
            layerTable[l.Name] = l;

        var droppedNoisy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filtered = new List<CadPrimitive>(allRaw.Count);

        bool hasIncludeSet = opts.IncludedLayers is not null;
        bool hasExcludeSet = opts.ExcludedLayers is { Count: > 0 };

        foreach (CadPrimitive prim in allRaw)
        {
            string layerName = prim.Layer;

            if (hasIncludeSet)
            {
                if (!opts.IncludedLayers!.Contains(layerName))
                    continue;
            }
            else
            {
                if (opts.SkipHiddenLayers &&
                    layerTable.TryGetValue(layerName, out Layer? layerDef) &&
                    (!layerDef.IsOn || layerDef.Flags.HasFlag(LayerFlags.Frozen)))
                {
                    continue;
                }

                if (opts.FilterNoisyLayers && CadGeometryOptimizer.IsNoisyLayerName(layerName, opts.NoisyLayerPatterns))
                {
                    droppedNoisy.Add(layerName);
                    continue;
                }
            }

            if (hasExcludeSet && opts.ExcludedLayers!.Contains(layerName))
                continue;

            filtered.Add(prim);
        }

        var (svgXml, stats) = CadGeometryOptimizer.OptimizeAndBuildSvg(
            allRaw,
            filtered,
            droppedNoisy.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            sourceBlockName,
            opts);

        return new CadImportResult(svgXml, stats, loaded.Summary, warnings);
    }

    public static (CadImportResult CadResult, DynamicBindResult? BindResult, string FinalXml) ImportAndBind(
        CadLoadedDocument loaded,
        CadImportOptions? cadOptions = null,
        DynamicBindOptions? bindOptions = null)
    {
        CadImportResult cadRes = Import(loaded, cadOptions);
        if (bindOptions is null)
            return (cadRes, null, cadRes.SvgXml);

        DynamicBindResult bindRes = SvgDynamicBinder.ApplyBinding(cadRes.SvgXml, bindOptions);
        return (cadRes, bindRes, bindRes.BoundXml);
    }

    /// <summary>
    /// Computes accurate layer statistics for either ModelSpace (<c>null</c> / <c>*Model_Space</c>)
    /// or a specific named <c>BLOCK</c> in <paramref name="loaded"/>.
    /// </summary>
    public static IReadOnlyList<CadLayerInfo> GetLayersForBlock(CadLoadedDocument loaded, string? blockName)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        CadDocument doc = loaded.Document;

        IEnumerable<Entity> entities;
        var initialActive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(blockName) ||
            blockName.Equals(ModelSpaceName, StringComparison.OrdinalIgnoreCase) ||
            blockName.Equals("ModelSpace", StringComparison.OrdinalIgnoreCase))
        {
            entities = doc.ModelSpace.Entities;
        }
        else
        {
            BlockRecord? target = doc.BlockRecords
                .FirstOrDefault(b => string.Equals(b.Name, blockName, StringComparison.OrdinalIgnoreCase));
            if (target is null)
                return loaded.Summary.Layers;
            entities = target.Entities;
            initialActive.Add(target.Name);
        }

        return BuildLayerList(doc, entities, initialActive);
    }

    private static CadDrawingSummary BuildSummary(CadDocument doc, string fileName, string format)
    {
        List<CadLayerInfo> layers = BuildLayerList(doc, doc.ModelSpace.Entities, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var blocks = new List<CadBlockInfo>
        {
            new(ModelSpaceName, doc.ModelSpace.Entities.Count)
        };

        foreach (BlockRecord br in doc.BlockRecords)
        {
            if (string.IsNullOrWhiteSpace(br.Name) ||
                br.IsAnonymous ||
                br.Name.StartsWith('*'))
            {
                continue;
            }
            if (br.Entities.Count == 0)
                continue;
            blocks.Add(new CadBlockInfo(br.Name, br.Entities.Count));
        }

        string version = doc.Header?.Version.ToString() ?? "Unknown";
        return new CadDrawingSummary(fileName, format, version, layers, blocks, doc.ModelSpace.Entities.Count);
    }

    private static List<CadLayerInfo> BuildLayerList(CadDocument doc, IEnumerable<Entity> sourceEntities, HashSet<string> initialActive)
    {
        var defaultOpts = new CadImportOptions();
        var layerCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        CountEntitiesByLayer(sourceEntities, parentLayer: null, depth: 0, initialActive, layerCounts);

        var layers = new List<CadLayerInfo>();
        var seenLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Layer layer in doc.Layers)
        {
            seenLayers.Add(layer.Name);
            layerCounts.TryGetValue(layer.Name, out int count);
            string hex = ResolveCadColorHex(layer.Color, null, DefaultCadStrokeHex, autoRemapWhite: true);
            bool frozen = layer.Flags.HasFlag(LayerFlags.Frozen);
            bool noisy = CadGeometryOptimizer.IsNoisyLayerName(layer.Name, defaultOpts.NoisyLayerPatterns);
            layers.Add(new CadLayerInfo(layer.Name, count, hex, layer.IsOn, frozen, noisy));
        }

        foreach (var kv in layerCounts)
        {
            if (seenLayers.Add(kv.Key))
            {
                bool noisy = CadGeometryOptimizer.IsNoisyLayerName(kv.Key, defaultOpts.NoisyLayerPatterns);
                layers.Add(new CadLayerInfo(kv.Key, kv.Value, DefaultCadStrokeHex, IsOn: true, IsFrozen: false, noisy));
            }
        }

        layers.Sort((a, b) =>
        {
            int cmp = b.EntityCount.CompareTo(a.EntityCount);
            return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        return layers;
    }

    private static void CountEntitiesByLayer(
        IEnumerable<Entity> entities,
        string? parentLayer,
        int depth,
        HashSet<string> activeBlocks,
        Dictionary<string, int> counts)
    {
        if (depth > 16) return;
        foreach (Entity e in entities)
        {
            if (e.IsInvisible) continue;
            string rawLayer = e.Layer?.Name ?? "0";
            string effLayer = (parentLayer is not null && rawLayer == "0") ? parentLayer : rawLayer;

            if (e is Insert ins && ins.Block is not null && ins.Block.Entities.Count > 0)
            {
                string bn = ins.Block.Name ?? string.Empty;
                if (activeBlocks.Add(bn))
                {
                    try
                    {
                        CountEntitiesByLayer(ins.Block.Entities, effLayer, depth + 1, activeBlocks, counts);
                    }
                    finally
                    {
                        activeBlocks.Remove(bn);
                    }
                }
            }
            else
            {
                counts[effLayer] = counts.TryGetValue(effLayer, out int c) ? c + 1 : 1;
            }
        }
    }

    private static void ExtractEntityList(
        IEnumerable<Entity> entities,
        AffineMatrix2D transform,
        string? parentLayer,
        Layer? parentLayerDef,
        string parentColorHex,
        int depth,
        HashSet<string> activeBlocks,
        CadImportOptions options,
        List<CadPrimitive> output,
        List<string> warnings)
    {
        int curvePrecision = Math.Clamp(options.CurveSamplePrecision, 8, 96);

        foreach (Entity entity in entities)
        {
            if (entity.IsInvisible)
                continue;

            // Inside an INSERT block expansion, skip non-constant AttributeDefinitions (template tags);
            // real values are rendered via Insert.Attributes instead. Also skip hidden attributes everywhere.
            if (entity is AttributeDefinition attDef)
            {
                if (attDef.Flags.HasFlag(AttributeFlags.Hidden))
                    continue;
                if (depth > 0 && !attDef.Flags.HasFlag(AttributeFlags.Constant))
                    continue;
            }
            else if (entity is AttributeEntity attEnt && attEnt.Flags.HasFlag(AttributeFlags.Hidden))
            {
                continue;
            }

            string rawLayer = entity.Layer?.Name ?? "0";
            // AutoCAD convention: layer "0" inside a BLOCK inherits BOTH the INSERT's layer name AND layer definition/color
            bool inheritsInsertLayer = parentLayer is not null && rawLayer == "0";
            string effectiveLayer = inheritsInsertLayer ? parentLayer! : rawLayer;
            Layer? effectiveLayerDef = inheritsInsertLayer ? (parentLayerDef ?? entity.Layer) : entity.Layer;
            string effectiveColor = ResolveCadColorHex(entity.Color, effectiveLayerDef, parentColorHex, options.AutoRemapAciWhite);

            switch (entity)
            {
                case Line line:
                {
                    var p1 = transform.TransformPoint(line.StartPoint.X, line.StartPoint.Y);
                    var p2 = transform.TransformPoint(line.EndPoint.X, line.EndPoint.Y);
                    output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, [p1, p2], IsClosed: false));
                    break;
                }

                case LwPolyline lwp:
                {
                    if (lwp.Vertices.Count < 2) break;
                    AffineMatrix2D entTransform = ComposeWithOcs(transform, lwp.Normal, lwp.Elevation);
                    var pts = ExtractLwPolylinePoints(lwp, entTransform, curvePrecision);
                    if (pts.Count >= 2)
                        output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, pts, lwp.IsClosed));
                    break;
                }

                case Polyline2D p2d:
                {
                    var verts = p2d.Vertices.ToList();
                    if (verts.Count < 2) break;
                    AffineMatrix2D entTransform = ComposeWithOcs(transform, p2d.Normal, p2d.Elevation);
                    var pts = ExtractPolyline2DPoints(verts, p2d.IsClosed, entTransform, curvePrecision);
                    if (pts.Count >= 2)
                        output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, pts, p2d.IsClosed));
                    break;
                }

                case Polyline3D p3d:
                {
                    var pts = p3d.Vertices.Select(v => transform.TransformPoint(v.Location.X, v.Location.Y)).ToList();
                    if (pts.Count >= 2)
                        output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, pts, p3d.IsClosed));
                    break;
                }

                case Arc arc:
                {
                    AffineMatrix2D entTransform = ComposeWithOcs(transform, arc.Normal, arc.Center.Z);
                    var pts = SampleArcPoints(arc.Center.X, arc.Center.Y, arc.Radius, arc.StartAngle, arc.EndAngle, entTransform, curvePrecision);
                    if (pts.Count >= 2)
                        output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, pts, IsClosed: false));
                    break;
                }

                case Circle circle:
                {
                    if (circle.Radius <= 0) break;
                    AffineMatrix2D entTransform = ComposeWithOcs(transform, circle.Normal, circle.Center.Z);
                    if (IsUniformOrthogonalTransform(entTransform, out double uniformScale))
                    {
                        var (cx, cy) = entTransform.TransformPoint(circle.Center.X, circle.Center.Y);
                        output.Add(new CadCirclePrimitive(effectiveLayer, effectiveColor, null, cx, cy, circle.Radius * uniformScale));
                    }
                    else
                    {
                        var pts = SampleCirclePoints(circle.Center.X, circle.Center.Y, circle.Radius, entTransform, Math.Max(24, curvePrecision));
                        output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, pts, IsClosed: true));
                    }
                    break;
                }

                case Ellipse ellipse:
                {
                    // ACadSharp Ellipse.MajorAxis / MinorAxis are FULL axis lengths (diameters); semi-axes are half!
                    double semiMajor = ellipse.MajorAxis * 0.5;
                    double semiMinor = ellipse.MinorAxis * 0.5;
                    if (semiMajor <= 0 || semiMinor <= 0) break;
                    double det = transform.A * transform.D - transform.B * transform.C;
                    if (ellipse.IsFullEllipse &&
                        det > 0 &&
                        IsStandardZNormal(ellipse.Normal) &&
                        IsUniformOrthogonalTransform(transform, out double uniformScale))
                    {
                        var (cx, cy) = transform.TransformPoint(ellipse.Center.X, ellipse.Center.Y);
                        double transformRot = Math.Atan2(transform.B, transform.A);
                        output.Add(new CadEllipsePrimitive(
                            effectiveLayer, effectiveColor, null,
                            cx, cy,
                            semiMajor * uniformScale,
                            semiMinor * uniformScale,
                            ellipse.Rotation + transformRot));
                    }
                    else
                    {
                        List<XYZ> poly = ellipse.PolygonalVertexes(Math.Max(24, curvePrecision));
                        var pts = poly.Select(v => transform.TransformPoint(v.X, v.Y)).ToList();
                        if (pts.Count >= 2)
                            output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, pts, ellipse.IsFullEllipse));
                    }
                    break;
                }

                case Spline spline:
                {
                    List<(double X, double Y)> pts = ExtractSplinePoints(spline, transform, Math.Max(24, curvePrecision));
                    if (pts.Count >= 2)
                        output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, pts, spline.IsClosed));
                    break;
                }

                case Solid solid:
                {
                    // AutoCAD SOLID vertices are in OCS and follow bowtie ordering: 1, 2, 4, 3
                    var c1 = TransformOcsPoint(solid.FirstCorner, solid.Normal, transform);
                    var c2 = TransformOcsPoint(solid.SecondCorner, solid.Normal, transform);
                    var c3 = TransformOcsPoint(solid.ThirdCorner, solid.Normal, transform);
                    var c4 = TransformOcsPoint(solid.FourthCorner, solid.Normal, transform);
                    var pts = new List<(double X, double Y)> { c1, c2 };
                    if (Math.Abs(c3.X - c4.X) > 1e-6 || Math.Abs(c3.Y - c4.Y) > 1e-6)
                    {
                        pts.Add(c4);
                        pts.Add(c3);
                    }
                    else
                    {
                        pts.Add(c3);
                    }
                    output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, effectiveColor, pts, IsClosed: true));
                    break;
                }

                case Face3D face:
                {
                    var c1 = transform.TransformPoint(face.FirstCorner.X, face.FirstCorner.Y);
                    var c2 = transform.TransformPoint(face.SecondCorner.X, face.SecondCorner.Y);
                    var c3 = transform.TransformPoint(face.ThirdCorner.X, face.ThirdCorner.Y);
                    var c4 = transform.TransformPoint(face.FourthCorner.X, face.FourthCorner.Y);
                    var pts = new List<(double X, double Y)> { c1, c2, c3 };
                    if (Math.Abs(c3.X - c4.X) > 1e-6 || Math.Abs(c3.Y - c4.Y) > 1e-6)
                        pts.Add(c4);
                    output.Add(new CadPolylinePrimitive(effectiveLayer, effectiveColor, null, pts, IsClosed: true));
                    break;
                }

                case Hatch hatch when options.IncludeHatches:
                {
                    AffineMatrix2D entTransform = ComposeWithOcs(transform, hatch.Normal, hatch.Elevation);
                    ExtractHatchPrimitives(hatch, entTransform, effectiveLayer, effectiveColor, curvePrecision, output);
                    break;
                }

                case TextEntity text when options.IncludeText:
                {
                    string cleaned = CleanCadText(text.Value);
                    if (string.IsNullOrWhiteSpace(cleaned)) break;
                    AffineMatrix2D entTransform = ComposeWithOcs(transform, text.Normal, text.InsertPoint.Z);
                    var (tx, ty) = entTransform.TransformPoint(text.InsertPoint.X, text.InsertPoint.Y);
                    double totalRotDeg = (text.Rotation + Math.Atan2(entTransform.B, entTransform.A)) * 180.0 / Math.PI;
                    double h = Math.Max(0.1, text.Height * entTransform.ApproximateScale());
                    output.Add(new CadTextPrimitive(effectiveLayer, effectiveColor, tx, ty, h, totalRotDeg, cleaned));
                    break;
                }

                case MText mtext when options.IncludeText:
                {
                    string cleaned = CleanCadText(string.IsNullOrWhiteSpace(mtext.PlainText) ? mtext.Value : mtext.PlainText);
                    if (string.IsNullOrWhiteSpace(cleaned)) break;
                    var (tx, ty) = transform.TransformPoint(mtext.InsertPoint.X, mtext.InsertPoint.Y);
                    double totalRotDeg = (mtext.Rotation + Math.Atan2(transform.B, transform.A)) * 180.0 / Math.PI;
                    double h = Math.Max(0.1, mtext.Height * transform.ApproximateScale());
                    output.Add(new CadTextPrimitive(effectiveLayer, effectiveColor, tx, ty, h, totalRotDeg, cleaned));
                    break;
                }

                case Insert insert:
                {
                    ExpandInsert(insert, transform, effectiveLayer, effectiveLayerDef, effectiveColor, depth, activeBlocks, options, output, warnings);
                    break;
                }
            }
        }
    }

    private static void ExpandInsert(
        Insert insert,
        AffineMatrix2D parentTransform,
        string insertLayer,
        Layer? insertLayerDef,
        string insertColorHex,
        int depth,
        HashSet<string> activeBlocks,
        CadImportOptions options,
        List<CadPrimitive> output,
        List<string> warnings)
    {
        BlockRecord? block = insert.Block;
        if (block is null || (block.Entities.Count == 0 && insert.Attributes.Count == 0))
            return;

        string bName = block.Name ?? string.Empty;
        if (depth >= options.MaxBlockRecursionDepth)
        {
            warnings.Add($"Skipped nested INSERT '{bName}': exceeded max recursion depth ({options.MaxBlockRecursionDepth}).");
            return;
        }
        if (!activeBlocks.Add(bName))
        {
            warnings.Add($"Detected and skipped cyclic INSERT reference to block '{bName}'.");
            return;
        }

        try
        {
            int rows = Math.Max(1, (int)insert.RowCount);
            int cols = Math.Max(1, (int)insert.ColumnCount);
            if (rows * cols > 1024)
            {
                warnings.Add($"Clamped large MINSERT array '{bName}' ({rows}x{cols}) to single instance.");
                rows = 1;
                cols = 1;
            }

            double rotDeg = insert.Rotation * 180.0 / Math.PI;
            double sx = Math.Abs(insert.XScale) < 1e-9 ? 1.0 : insert.XScale;
            double sy = Math.Abs(insert.YScale) < 1e-9 ? 1.0 : insert.YScale;
            XYZ basePt = block.BlockEntity?.BasePoint ?? XYZ.Zero;

            AffineMatrix2D ocsTransform = ComposeWithOcs(parentTransform, insert.Normal, insert.InsertPoint.Z);
            AffineMatrix2D baseOffset = AffineMatrix2D.Translate(-basePt.X, -basePt.Y);
            AffineMatrix2D scaleM = AffineMatrix2D.Scale(sx, sy);
            AffineMatrix2D rotM = AffineMatrix2D.Rotate(rotDeg);
            AffineMatrix2D localBody = AffineMatrix2D.Multiply(rotM, AffineMatrix2D.Multiply(scaleM, baseOffset));

            double cosR = Math.Cos(insert.Rotation);
            double sinR = Math.Sin(insert.Rotation);

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    double dx = c * insert.ColumnSpacing;
                    double dy = r * insert.RowSpacing;
                    double tx = insert.InsertPoint.X + dx * cosR - dy * sinR;
                    double ty = insert.InsertPoint.Y + dx * sinR + dy * cosR;

                    AffineMatrix2D insertM = AffineMatrix2D.Multiply(AffineMatrix2D.Translate(tx, ty), localBody);
                    AffineMatrix2D combined = AffineMatrix2D.Multiply(ocsTransform, insertM);

                    ExtractEntityList(
                        block.Entities,
                        combined,
                        insertLayer,
                        insertLayerDef,
                        insertColorHex,
                        depth + 1,
                        activeBlocks,
                        options,
                        output,
                        warnings);
                }
            }

            // Render visible AttributeEntity tags attached to this INSERT (stored in INSERT's parent space)
            if (options.IncludeText && insert.Attributes.Count > 0)
            {
                ExtractEntityList(
                    insert.Attributes,
                    parentTransform,
                    insertLayer,
                    insertLayerDef,
                    insertColorHex,
                    depth + 1,
                    activeBlocks,
                    options,
                    output,
                    warnings);
            }
        }
        finally
        {
            activeBlocks.Remove(bName);
        }
    }

    private static List<(double X, double Y)> ExtractLwPolylinePoints(
        LwPolyline lwp, AffineMatrix2D transform, int curvePrecision)
    {
        var pts = new List<(double X, double Y)>(lwp.Vertices.Count * 2);
        int count = lwp.Vertices.Count;
        int segCount = lwp.IsClosed ? count : count - 1;

        for (int i = 0; i < segCount; i++)
        {
            var v1 = lwp.Vertices[i];
            var v2 = lwp.Vertices[(i + 1) % count];
            if (i == 0)
                pts.Add(transform.TransformPoint(v1.Location.X, v1.Location.Y));

            AppendSegmentWithBulge(v1.Location.X, v1.Location.Y, v2.Location.X, v2.Location.Y, v1.Bulge, transform, curvePrecision, pts);
        }

        return pts;
    }

    private static List<(double X, double Y)> ExtractPolyline2DPoints(
        List<Vertex2D> verts, bool isClosed, AffineMatrix2D transform, int curvePrecision)
    {
        var pts = new List<(double X, double Y)>(verts.Count * 2);
        int count = verts.Count;
        int segCount = isClosed ? count : count - 1;

        for (int i = 0; i < segCount; i++)
        {
            var v1 = verts[i];
            var v2 = verts[(i + 1) % count];
            if (i == 0)
                pts.Add(transform.TransformPoint(v1.Location.X, v1.Location.Y));

            AppendSegmentWithBulge(v1.Location.X, v1.Location.Y, v2.Location.X, v2.Location.Y, v1.Bulge, transform, curvePrecision, pts);
        }

        return pts;
    }

    private static void AppendSegmentWithBulge(
        double x1, double y1, double x2, double y2, double bulge,
        AffineMatrix2D transform, int curvePrecision, List<(double X, double Y)> pts)
    {
        if (Math.Abs(bulge) < 1e-6)
        {
            pts.Add(transform.TransformPoint(x2, y2));
            return;
        }

        double dx = x2 - x1;
        double dy = y2 - y1;
        double chord = Math.Sqrt(dx * dx + dy * dy);
        if (chord < 1e-9)
            return;

        double theta = 4.0 * Math.Atan(bulge);
        double halfSin = Math.Sin(Math.Abs(theta) * 0.5);
        if (halfSin < 1e-9)
        {
            pts.Add(transform.TransformPoint(x2, y2));
            return;
        }

        double radius = chord / (2.0 * halfSin);
        double h = chord * (1.0 - bulge * bulge) / (4.0 * bulge);
        double mx = (x1 + x2) * 0.5;
        double my = (y1 + y2) * 0.5;
        double cx = mx + (-dy / chord) * h;
        double cy = my + (dx / chord) * h;

        double startAngle = Math.Atan2(y1 - cy, x1 - cx);
        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(theta) / (Math.PI / 12.0)), 4, curvePrecision);

        for (int s = 1; s <= steps; s++)
        {
            double a = startAngle + theta * (s / (double)steps);
            pts.Add(transform.TransformPoint(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
        }
    }

    private static List<(double X, double Y)> SampleArcPoints(
        double cx, double cy, double radius, double startAngle, double endAngle,
        AffineMatrix2D transform, int curvePrecision)
    {
        double sweep = endAngle - startAngle;
        while (sweep <= 0) sweep += 2.0 * Math.PI;
        if (sweep > 2.0 * Math.PI + 1e-6) sweep %= 2.0 * Math.PI;

        int steps = Math.Clamp((int)Math.Ceiling(sweep / (Math.PI / 12.0)), 4, curvePrecision);
        var pts = new List<(double X, double Y)>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double a = startAngle + sweep * (i / (double)steps);
            pts.Add(transform.TransformPoint(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
        }
        return pts;
    }

    private static List<(double X, double Y)> SampleCirclePoints(
        double cx, double cy, double radius, AffineMatrix2D transform, int segments)
    {
        var pts = new List<(double X, double Y)>(segments);
        for (int i = 0; i < segments; i++)
        {
            double a = i * 2.0 * Math.PI / segments;
            pts.Add(transform.TransformPoint(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
        }
        return pts;
    }

    private static List<(double X, double Y)> ExtractSplinePoints(Spline spline, AffineMatrix2D transform, int precision)
    {
        if (spline.TryPolygonalVertexes(precision, out List<XYZ> poly) && poly is { Count: >= 2 })
        {
            return poly.Select(p => transform.TransformPoint(p.X, p.Y)).ToList();
        }
        if (spline.FitPoints.Count >= 2)
        {
            return spline.FitPoints.Select(p => transform.TransformPoint(p.X, p.Y)).ToList();
        }
        if (spline.ControlPoints.Count >= 2)
        {
            return spline.ControlPoints.Select(p => transform.TransformPoint(p.X, p.Y)).ToList();
        }
        return [];
    }

    private static void ExtractHatchPrimitives(
        Hatch hatch,
        AffineMatrix2D transform,
        string layer,
        string colorHex,
        int curvePrecision,
        List<CadPrimitive> output)
    {
        string? fillHex = hatch.IsSolid ? colorHex : null;
        var loops = new List<List<(double X, double Y)>>(hatch.Paths.Count);

        foreach (Hatch.BoundaryPath path in hatch.Paths)
        {
            var pts = new List<(double X, double Y)>();
            try
            {
                foreach (XY p in path.GetPoints(curvePrecision))
                    pts.Add(transform.TransformPoint(p.X, p.Y));
            }
            catch
            {
                // Fallback to explicit boundary edge traversal if ACadSharp GetPoints throws on malformed edges
                pts.Clear();
                foreach (Hatch.BoundaryPath.Edge edge in path.Edges)
                {
                    switch (edge)
                    {
                        case Hatch.BoundaryPath.Polyline polyEdge when polyEdge.Vertices.Count >= 2:
                        {
                            int cnt = polyEdge.Vertices.Count;
                            int segs = polyEdge.IsClosed ? cnt : cnt - 1;
                            for (int i = 0; i < segs; i++)
                            {
                                XYZ v1 = polyEdge.Vertices[i];
                                XYZ v2 = polyEdge.Vertices[(i + 1) % cnt];
                                if (i == 0) pts.Add(transform.TransformPoint(v1.X, v1.Y));
                                AppendSegmentWithBulge(v1.X, v1.Y, v2.X, v2.Y, v1.Z, transform, curvePrecision, pts);
                            }
                            break;
                        }
                        case Hatch.BoundaryPath.Line lineEdge:
                        {
                            if (pts.Count == 0) pts.Add(transform.TransformPoint(lineEdge.Start.X, lineEdge.Start.Y));
                            pts.Add(transform.TransformPoint(lineEdge.End.X, lineEdge.End.Y));
                            break;
                        }
                        case Hatch.BoundaryPath.Arc arcEdge:
                        {
                            double sa = arcEdge.CounterClockWise ? arcEdge.StartAngle : -arcEdge.EndAngle;
                            double ea = arcEdge.CounterClockWise ? arcEdge.EndAngle : -arcEdge.StartAngle;
                            var arcPts = SampleArcPoints(arcEdge.Center.X, arcEdge.Center.Y, arcEdge.Radius,
                                sa, ea, transform, curvePrecision);
                            if (!arcEdge.CounterClockWise)
                                arcPts.Reverse();
                            pts.AddRange(arcPts);
                            break;
                        }
                    }
                }
            }

            if (pts.Count >= 3)
                loops.Add(pts);
        }

        if (loops.Count == 1)
        {
            output.Add(new CadPolylinePrimitive(layer, colorHex, fillHex, loops[0], IsClosed: true, EvenOddFill: true));
        }
        else if (loops.Count > 1)
        {
            // Combine outer boundary + island holes into a single compound evenodd path so islands cut out cleanly
            output.Add(new CadCompoundPathPrimitive(layer, colorHex, fillHex, loops, EvenOddFill: true));
        }
    }

    private static bool IsStandardZNormal(XYZ normal)
    {
        double lenSq = normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z;
        if (lenSq < 1e-12) return true;
        return Math.Abs(normal.X) < 1e-6 && Math.Abs(normal.Y) < 1e-6 && normal.Z > 0;
    }

    /// <summary>
    /// AutoCAD Arbitrary Axis Algorithm (DXF specification): maps 2D OCS points at the given elevation
    /// to WCS XY coordinates (handles mirrored Normal=(0,0,-1) and tilted 3D planes accurately).
    /// </summary>
    private static AffineMatrix2D ComposeWithOcs(AffineMatrix2D parentTransform, XYZ normal, double elevation)
    {
        if (IsStandardZNormal(normal))
            return parentTransform;

        var (ax, ay, nz) = ComputeOcsBasis(normal);
        var ocs2D = new AffineMatrix2D(
            ax.X, ax.Y,
            ay.X, ay.Y,
            elevation * nz.X, elevation * nz.Y);
        return AffineMatrix2D.Multiply(parentTransform, ocs2D);
    }

    private static (double X, double Y) TransformOcsPoint(XYZ ocsPt, XYZ normal, AffineMatrix2D parentTransform)
    {
        if (IsStandardZNormal(normal))
            return parentTransform.TransformPoint(ocsPt.X, ocsPt.Y);

        var (ax, ay, nz) = ComputeOcsBasis(normal);
        double wx = ocsPt.X * ax.X + ocsPt.Y * ay.X + ocsPt.Z * nz.X;
        double wy = ocsPt.X * ax.Y + ocsPt.Y * ay.Y + ocsPt.Z * nz.Y;
        return parentTransform.TransformPoint(wx, wy);
    }

    private static ((double X, double Y, double Z) Ax, (double X, double Y, double Z) Ay, (double X, double Y, double Z) Az) ComputeOcsBasis(XYZ normal)
    {
        double len = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
        if (len < 1e-12)
            return ((1, 0, 0), (0, 1, 0), (0, 0, 1));

        double nx = normal.X / len;
        double ny = normal.Y / len;
        double nz = normal.Z / len;

        const double threshold = 1.0 / 64.0;
        double axx, axy, axz;
        if (Math.Abs(nx) < threshold && Math.Abs(ny) < threshold)
        {
            // (0, 1, 0) x N = (nz, 0, -nx)
            axx = nz;
            axy = 0.0;
            axz = -nx;
        }
        else
        {
            // (0, 0, 1) x N = (-ny, nx, 0)
            axx = -ny;
            axy = nx;
            axz = 0.0;
        }

        double axLen = Math.Sqrt(axx * axx + axy * axy + axz * axz);
        if (axLen > 1e-12)
        {
            axx /= axLen;
            axy /= axLen;
            axz /= axLen;
        }

        // Ay = N x Ax
        double ayx = ny * axz - nz * axy;
        double ayy = nz * axx - nx * axz;
        double ayz = nx * axy - ny * axx;
        double ayLen = Math.Sqrt(ayx * ayx + ayy * ayy + ayz * ayz);
        if (ayLen > 1e-12)
        {
            ayx /= ayLen;
            ayy /= ayLen;
            ayz /= ayLen;
        }

        return ((axx, axy, axz), (ayx, ayy, ayz), (nx, ny, nz));
    }

    private static bool IsUniformOrthogonalTransform(AffineMatrix2D m, out double uniformScale)
    {
        double sx = Math.Sqrt(m.A * m.A + m.B * m.B);
        double sy = Math.Sqrt(m.C * m.C + m.D * m.D);
        double dot = m.A * m.C + m.B * m.D;
        uniformScale = sx;
        return sx > 1e-9 && Math.Abs(sx - sy) / sx < 1e-4 && Math.Abs(dot) < 1e-4 * sx * sy;
    }

    private static string ResolveCadColorHex(ACadSharp.Color color, Layer? layer, string parentColorHex, bool autoRemapWhite)
    {
        ACadSharp.Color resolved = color;
        if (resolved.IsByBlock)
            return parentColorHex;
        if (resolved.IsByLayer)
        {
            if (layer is not null)
                resolved = layer.Color;
            else
                return DefaultCadStrokeHex;
        }

        if (autoRemapWhite && !resolved.IsTrueColor && resolved.Index is 7 or 0 or 256)
            return DefaultCadStrokeHex;

        byte r = resolved.R;
        byte g = resolved.G;
        byte b = resolved.B;

        if (autoRemapWhite && r >= 245 && g >= 245 && b >= 245)
            return DefaultCadStrokeHex;

        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static string CleanCadText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw
            .Replace("\\P", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("%%c", "Ø", StringComparison.OrdinalIgnoreCase)
            .Replace("%%d", "°", StringComparison.OrdinalIgnoreCase)
            .Replace("%%p", "±", StringComparison.OrdinalIgnoreCase)
            .Replace("%%u", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("%%o", string.Empty, StringComparison.OrdinalIgnoreCase);
        s = MTextFormatCodeRegex().Replace(s, string.Empty);
        s = s.Replace("{", string.Empty).Replace("}", string.Empty);
        return MultiWhitespaceRegex().Replace(s, " ").Trim();
    }

    private static bool LooksLikeDwgFile(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return LooksLikeDwgStream(fs);
    }

    private static bool LooksLikeDwgStream(Stream stream)
    {
        long pos = stream.Position;
        try
        {
            Span<byte> hdr = stackalloc byte[4];
            if (stream.Read(hdr) < 4) return false;
            return hdr[0] == 'A' && hdr[1] == 'C' && hdr[2] == '1' && hdr[3] == '0';
        }
        finally
        {
            stream.Position = pos;
        }
    }

    [GeneratedRegex(@"\\[A-Za-z][^;]*;")]
    private static partial Regex MTextFormatCodeRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();
}

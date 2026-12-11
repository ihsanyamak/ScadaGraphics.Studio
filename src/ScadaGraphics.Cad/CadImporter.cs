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

        CadExtractedCacheEntry extracted = GetOrExtractPrimitives(loaded, opts);
        var warnings = new List<string>(loaded.LoadWarnings.Count + extracted.Warnings.Count);
        warnings.AddRange(loaded.LoadWarnings);
        warnings.AddRange(extracted.Warnings);

        var (filtered, droppedNoisy) = FilterPrimitives(doc, extracted.Primitives, opts, applyCrop: true);
        IReadOnlyList<CadPrimitive> rawBaseline = opts.CropBounds.HasValue ? filtered : extracted.Primitives;

        var (svgXml, stats) = CadGeometryOptimizer.OptimizeAndBuildSvg(
            rawBaseline,
            filtered,
            droppedNoisy,
            extracted.SourceBlockName,
            opts);

        return new CadImportResult(svgXml, stats, loaded.Summary, warnings);
    }

    /// <summary>
    /// Builds a lightweight world-coordinate vector scene (<see cref="CadViewportScene"/>) filtered by active layers
    /// (without applying crop) for razor-sharp, zoomable Skia viewport rendering and click-to-pick block hit-testing.
    /// </summary>
    public static CadViewportScene BuildViewportScene(CadLoadedDocument loaded, CadImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        CadImportOptions opts = options ?? new CadImportOptions();
        CadDocument doc = loaded.Document;

        CadExtractedCacheEntry extracted = GetOrExtractPrimitives(loaded, opts);
        var (visiblePrims, _) = FilterPrimitives(doc, extracted.Primitives, opts, applyCrop: false);

        var polylines = new List<CadViewportPolyline>(visiblePrims.Count);
        var circles = new List<CadViewportCircle>();
        var ellipses = new List<CadViewportEllipse>();
        var texts = new List<CadViewportText>();
        CadWorldBounds worldBounds = CadWorldBounds.Empty;

        foreach (CadPrimitive prim in visiblePrims)
        {
            switch (prim)
            {
                case CadPolylinePrimitive poly when poly.Points.Count >= 2:
                {
                    var xy = new float[poly.Points.Count * 2];
                    float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
                    float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
                    for (int i = 0; i < poly.Points.Count; i++)
                    {
                        float px = (float)poly.Points[i].X;
                        float py = (float)poly.Points[i].Y;
                        xy[i * 2] = px;
                        xy[i * 2 + 1] = py;
                        if (px < minX) minX = px;
                        if (px > maxX) maxX = px;
                        if (py < minY) minY = py;
                        if (py > maxY) maxY = py;
                    }
                    if (float.IsFinite(minX) && float.IsFinite(maxX))
                    {
                        polylines.Add(new CadViewportPolyline(poly.Layer, poly.StrokeHex, poly.FillHex, xy, poly.IsClosed, minX, minY, maxX, maxY));
                        worldBounds = worldBounds.Union(new CadWorldBounds(minX, minY, maxX, maxY));
                    }
                    break;
                }
                case CadCompoundPathPrimitive cp:
                {
                    foreach (var loop in cp.Loops)
                    {
                        if (loop.Count < 2) continue;
                        var xy = new float[loop.Count * 2];
                        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
                        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
                        for (int i = 0; i < loop.Count; i++)
                        {
                            float px = (float)loop[i].X;
                            float py = (float)loop[i].Y;
                            xy[i * 2] = px;
                            xy[i * 2 + 1] = py;
                            if (px < minX) minX = px;
                            if (px > maxX) maxX = px;
                            if (py < minY) minY = py;
                            if (py > maxY) maxY = py;
                        }
                        if (float.IsFinite(minX) && float.IsFinite(maxX))
                        {
                            polylines.Add(new CadViewportPolyline(cp.Layer, cp.StrokeHex, cp.FillHex, xy, IsClosed: true, minX, minY, maxX, maxY));
                            worldBounds = worldBounds.Union(new CadWorldBounds(minX, minY, maxX, maxY));
                        }
                    }
                    break;
                }
                case CadCirclePrimitive circ when circ.Radius > 0:
                {
                    circles.Add(new CadViewportCircle(circ.Layer, circ.StrokeHex, circ.FillHex, (float)circ.Cx, (float)circ.Cy, (float)circ.Radius));
                    worldBounds = worldBounds.Union(new CadWorldBounds(circ.Cx - circ.Radius, circ.Cy - circ.Radius, circ.Cx + circ.Radius, circ.Cy + circ.Radius));
                    break;
                }
                case CadEllipsePrimitive ell when ell.Rx > 0 && ell.Ry > 0:
                {
                    ellipses.Add(new CadViewportEllipse(ell.Layer, ell.StrokeHex, ell.FillHex, (float)ell.Cx, (float)ell.Cy, (float)ell.Rx, (float)ell.Ry, (float)(ell.RotationRad * 180.0 / Math.PI)));
                    CadWorldBounds eb = ComputePrimitiveBounds(ell);
                    worldBounds = worldBounds.Union(eb);
                    break;
                }
                case CadTextPrimitive txt:
                {
                    texts.Add(new CadViewportText(txt.Layer, txt.TextColorHex, (float)txt.X, (float)txt.Y, (float)txt.Height, (float)txt.RotationDeg, txt.Text));
                    worldBounds = worldBounds.Union(ComputePrimitiveBounds(txt));
                    break;
                }
            }
        }

        if (!worldBounds.IsValid)
            worldBounds = new CadWorldBounds(0, 0, 100, 100);

        return new CadViewportScene(worldBounds, polylines, circles, ellipses, texts, extracted.BlockInstances);
    }

    private static CadExtractedCacheEntry GetOrExtractPrimitives(CadLoadedDocument loaded, CadImportOptions opts)
    {
        CadDocument doc = loaded.Document;
        string sourceBlockName;
        IEnumerable<Entity> sourceEntities;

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

        int curvePrec = Math.Clamp(opts.CurveSamplePrecision, 8, 96);
        string cacheKey = $"{sourceBlockName}|{opts.IncludeText}|{opts.IncludeHatches}|{opts.AutoRemapAciWhite}|{curvePrec}|{opts.MaxBlockRecursionDepth}";
        if (loaded.ExtractionCache.TryGetValue(cacheKey, out CadExtractedCacheEntry? cached))
            return cached;

        var allRaw = new List<CadPrimitive>();
        var blockInstances = new List<CadBlockInstanceBox>();
        var extractWarnings = new List<string>();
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
            extractWarnings,
            blockInstances);

        var entry = new CadExtractedCacheEntry(sourceBlockName, allRaw, blockInstances, extractWarnings);
        loaded.ExtractionCache[cacheKey] = entry;
        return entry;
    }

    private static (List<CadPrimitive> Filtered, List<string> DroppedNoisy) FilterPrimitives(
        CadDocument doc,
        List<CadPrimitive> allRaw,
        CadImportOptions opts,
        bool applyCrop)
    {
        var layerTable = new Dictionary<string, Layer>(StringComparer.OrdinalIgnoreCase);
        foreach (Layer l in doc.Layers)
            layerTable[l.Name] = l;

        var droppedNoisy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filtered = new List<CadPrimitive>(allRaw.Count);

        bool hasIncludeSet = opts.IncludedLayers is not null;
        bool hasExcludeSet = opts.ExcludedLayers is { Count: > 0 };
        bool hasCrop = applyCrop && opts.CropBounds.HasValue && opts.CropBounds.Value.Normalized().IsValid;
        CadWorldBounds crop = hasCrop ? opts.CropBounds!.Value.Normalized() : CadWorldBounds.Empty;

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

            if (hasCrop)
            {
                CadWorldBounds pb = ComputePrimitiveBounds(prim);
                if (!pb.IsValid)
                    continue;

                if (opts.CropMode == CadCropMode.WindowInside)
                {
                    bool inside = prim is CadTextPrimitive txt
                        ? crop.ContainsPoint(txt.X, txt.Y)
                        : crop.ContainsBounds(pb);
                    if (!inside)
                        continue;
                }
                else
                {
                    if (!crop.Intersects(pb))
                        continue;
                }
            }

            filtered.Add(prim);
        }

        return (filtered, droppedNoisy.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList());
    }

    internal static CadWorldBounds ComputePrimitiveBounds(CadPrimitive prim)
    {
        switch (prim)
        {
            case CadPolylinePrimitive poly when poly.Points.Count > 0:
            {
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
                foreach (var (px, py) in poly.Points)
                {
                    if (!double.IsFinite(px) || !double.IsFinite(py)) continue;
                    if (px < minX) minX = px;
                    if (px > maxX) maxX = px;
                    if (py < minY) minY = py;
                    if (py > maxY) maxY = py;
                }
                return new CadWorldBounds(minX, minY, maxX, maxY);
            }
            case CadCompoundPathPrimitive cp:
            {
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
                foreach (var loop in cp.Loops)
                {
                    foreach (var (px, py) in loop)
                    {
                        if (!double.IsFinite(px) || !double.IsFinite(py)) continue;
                        if (px < minX) minX = px;
                        if (px > maxX) maxX = px;
                        if (py < minY) minY = py;
                        if (py > maxY) maxY = py;
                    }
                }
                return new CadWorldBounds(minX, minY, maxX, maxY);
            }
            case CadCirclePrimitive c:
                return new CadWorldBounds(c.Cx - c.Radius, c.Cy - c.Radius, c.Cx + c.Radius, c.Cy + c.Radius);
            case CadEllipsePrimitive e:
            {
                double cos = Math.Cos(e.RotationRad);
                double sin = Math.Sin(e.RotationRad);
                double hx = Math.Sqrt(e.Rx * e.Rx * cos * cos + e.Ry * e.Ry * sin * sin);
                double hy = Math.Sqrt(e.Rx * e.Rx * sin * sin + e.Ry * e.Ry * cos * cos);
                return new CadWorldBounds(e.Cx - hx, e.Cy - hy, e.Cx + hx, e.Cy + hy);
            }
            case CadTextPrimitive t:
            {
                double approxW = Math.Max(t.Height, t.Text.Length * t.Height * 0.55);
                return new CadWorldBounds(t.X, t.Y, t.X + approxW, t.Y + t.Height);
            }
            default:
                return CadWorldBounds.Empty;
        }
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

        var userBlocks = new List<CadBlockInfo>();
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
            userBlocks.Add(new CadBlockInfo(br.Name, br.Entities.Count));
        }

        blocks.AddRange(userBlocks
            .OrderByDescending(b => b.EntityCount)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase));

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
        List<string> warnings,
        List<CadBlockInstanceBox>? blockInstances = null)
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
                    ExpandInsert(insert, transform, effectiveLayer, effectiveLayerDef, effectiveColor, depth, activeBlocks, options, output, warnings, blockInstances);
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
        List<string> warnings,
        List<CadBlockInstanceBox>? blockInstances = null)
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

                    int startIdx = output.Count;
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
                        warnings,
                        blockInstances);

                    if (blockInstances is not null && depth <= 2 && output.Count > startIdx && !string.IsNullOrWhiteSpace(bName))
                    {
                        CadWorldBounds instBounds = CadWorldBounds.Empty;
                        for (int idx = startIdx; idx < output.Count; idx++)
                            instBounds = instBounds.Union(ComputePrimitiveBounds(output[idx]));

                        if (instBounds.IsValid && (instBounds.Width > 1e-6 || instBounds.Height > 1e-6))
                            blockInstances.Add(new CadBlockInstanceBox(bName, output.Count - startIdx, instBounds, depth));
                    }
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
                    warnings,
                    blockInstances);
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
                            if (i == 0)
                                AppendHatchPoint(pts, transform.TransformPoint(v1.X, v1.Y));
                            AppendSegmentWithBulge(v1.X, v1.Y, v2.X, v2.Y, v1.Z, transform, curvePrecision, pts);
                        }
                        break;
                    }
                    case Hatch.BoundaryPath.Line lineEdge:
                    {
                        AppendHatchPoint(pts, transform.TransformPoint(lineEdge.Start.X, lineEdge.Start.Y));
                        AppendHatchPoint(pts, transform.TransformPoint(lineEdge.End.X, lineEdge.End.Y));
                        break;
                    }
                    case Hatch.BoundaryPath.Arc arcEdge when arcEdge.Radius > 1e-9:
                    {
                        double sa = arcEdge.CounterClockWise ? arcEdge.StartAngle : -arcEdge.EndAngle;
                        double ea = arcEdge.CounterClockWise ? arcEdge.EndAngle : -arcEdge.StartAngle;
                        var arcPts = SampleArcPoints(arcEdge.Center.X, arcEdge.Center.Y, arcEdge.Radius,
                            sa, ea, transform, curvePrecision);
                        if (!arcEdge.CounterClockWise)
                            arcPts.Reverse();
                        foreach (var pt in arcPts)
                            AppendHatchPoint(pts, pt);
                        break;
                    }
                    case Hatch.BoundaryPath.Ellipse ellEdge:
                    {
                        var ellPts = SampleHatchEllipseEdge(ellEdge, transform, curvePrecision);
                        foreach (var pt in ellPts)
                            AppendHatchPoint(pts, pt);
                        break;
                    }
                    case Hatch.BoundaryPath.Spline splineEdge:
                    {
                        var spPts = SampleHatchSplineEdge(splineEdge, transform, curvePrecision);
                        foreach (var pt in spPts)
                            AppendHatchPoint(pts, pt);
                        break;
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

    private static void AppendHatchPoint(List<(double X, double Y)> pts, (double X, double Y) pt)
    {
        if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
            return;
        if (pts.Count > 0)
        {
            var prev = pts[^1];
            if (Math.Abs(prev.X - pt.X) < 1e-6 && Math.Abs(prev.Y - pt.Y) < 1e-6)
                return;
        }
        pts.Add(pt);
    }

    private static List<(double X, double Y)> SampleHatchEllipseEdge(
        Hatch.BoundaryPath.Ellipse ellEdge, AffineMatrix2D transform, int curvePrecision)
    {
        double majX = ellEdge.MajorAxisEndPoint.X;
        double majY = ellEdge.MajorAxisEndPoint.Y;
        double a = Math.Sqrt(majX * majX + majY * majY);
        double b = a * Math.Abs(ellEdge.RadiusRatio);
        if (a < 1e-9 || b < 1e-9)
            return [];

        double rot = Math.Atan2(majY, majX);
        double cosR = Math.Cos(rot);
        double sinR = Math.Sin(rot);

        double sa = ellEdge.CounterClockWise ? ellEdge.StartAngle : -ellEdge.EndAngle;
        double ea = ellEdge.CounterClockWise ? ellEdge.EndAngle : -ellEdge.StartAngle;
        double sweep = ea - sa;
        while (sweep <= 0) sweep += 2.0 * Math.PI;
        if (sweep > 2.0 * Math.PI + 1e-6) sweep %= 2.0 * Math.PI;

        int steps = Math.Clamp((int)Math.Ceiling(sweep / (Math.PI / 12.0)), 6, curvePrecision);
        var pts = new List<(double X, double Y)>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double t = sa + sweep * (i / (double)steps);
            double lx = a * Math.Cos(t);
            double ly = b * Math.Sin(t);
            double wx = ellEdge.Center.X + lx * cosR - ly * sinR;
            double wy = ellEdge.Center.Y + lx * sinR + ly * cosR;
            pts.Add(transform.TransformPoint(wx, wy));
        }

        if (!ellEdge.CounterClockWise)
            pts.Reverse();
        return pts;
    }

    private static List<(double X, double Y)> SampleHatchSplineEdge(
        Hatch.BoundaryPath.Spline splineEdge, AffineMatrix2D transform, int curvePrecision)
    {
        var ctrl = splineEdge.ControlPoints;
        if (ctrl is null || ctrl.Count < 2)
        {
            if (splineEdge.FitPoints is { Count: >= 2 })
                return splineEdge.FitPoints.Select(p => transform.TransformPoint(p.X, p.Y)).ToList();
            return [];
        }

        int n = ctrl.Count;
        int p = Math.Clamp(splineEdge.Degree, 1, n - 1);
        var knots = splineEdge.Knots;

        // Evaluate NURBS / B-spline directly via Cox-de Boor (avoids ACadSharp GetPoints emitting (0,0) on hatch splines)
        if (knots is null || knots.Count != n + p + 1 || knots[n] <= knots[p] + 1e-12)
            return ctrl.Select(c => transform.TransformPoint(c.X, c.Y)).ToList();

        double uMin = knots[p];
        double uMax = knots[n];
        int steps = Math.Clamp(Math.Max(curvePrecision, n * 2), 8, 96);
        var basis = new double[n + 1];
        var result = new List<(double X, double Y)>(steps + 1);

        for (int s = 0; s <= steps; s++)
        {
            if (s == 0)
            {
                result.Add(transform.TransformPoint(ctrl[0].X, ctrl[0].Y));
                continue;
            }
            if (s == steps)
            {
                result.Add(transform.TransformPoint(ctrl[n - 1].X, ctrl[n - 1].Y));
                continue;
            }

            double u = uMin + (uMax - uMin) * (s / (double)steps);
            Array.Clear(basis, 0, n + 1);

            for (int i = 0; i < n; i++)
                basis[i] = (u >= knots[i] && u < knots[i + 1]) ? 1.0 : 0.0;

            for (int k = 1; k <= p; k++)
            {
                for (int i = 0; i < n; i++)
                {
                    double left = 0.0;
                    double denom1 = knots[i + k] - knots[i];
                    if (denom1 > 1e-12 && basis[i] != 0.0)
                        left = ((u - knots[i]) / denom1) * basis[i];

                    double right = 0.0;
                    double denom2 = knots[i + k + 1] - knots[i + 1];
                    if (denom2 > 1e-12 && basis[i + 1] != 0.0)
                        right = ((knots[i + k + 1] - u) / denom2) * basis[i + 1];

                    basis[i] = left + right;
                }
            }

            double sumX = 0.0, sumY = 0.0, sumW = 0.0;
            for (int i = 0; i < n; i++)
            {
                double bVal = basis[i];
                if (bVal <= 0.0) continue;
                double w = splineEdge.IsRational && ctrl[i].Z > 1e-9 ? ctrl[i].Z : 1.0;
                double bw = bVal * w;
                sumX += ctrl[i].X * bw;
                sumY += ctrl[i].Y * bw;
                sumW += bw;
            }

            if (sumW > 1e-9 && double.IsFinite(sumX) && double.IsFinite(sumY))
                result.Add(transform.TransformPoint(sumX / sumW, sumY / sumW));
        }

        return result.Count >= 2 ? result : ctrl.Select(c => transform.TransformPoint(c.X, c.Y)).ToList();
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

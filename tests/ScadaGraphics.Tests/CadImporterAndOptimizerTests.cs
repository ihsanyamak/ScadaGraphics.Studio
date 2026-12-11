using System.Xml.Linq;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using ScadaGraphics.Cad;
using ScadaGraphics.Core.Export.WinCcOa;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class CadImporterAndOptimizerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ScadaCadTests_{Guid.NewGuid():N}");

    public CadImporterAndOptimizerTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup races on Windows
        }
    }

    internal static CadDocument CreateIndustrialTestCadDocument()
    {
        var doc = new CadDocument(ACadVersion.AC1027);

        var bodyLayer = new Layer("EQUIP_BODY") { Color = new Color(51, 102, 153) };
        var pipingLayer = new Layer("PIPING") { Color = Color.Green };
        var dimLayer = new Layer("DIM_DIMENSIONS") { Color = Color.Yellow };
        var borderLayer = new Layer("A-BORDER") { Color = Color.Red };
        var titleLayer = new Layer("TITLE_BLOCK") { Color = Color.Cyan };
        var defpointsLayer = new Layer("DEFPOINTS") { Color = Color.DarkGray };
        var hiddenLayer = new Layer("HIDDEN_CONST") { Color = Color.Magenta, IsOn = false };

        foreach (Layer l in new[] { bodyLayer, pipingLayer, dimLayer, borderLayer, titleLayer, defpointsLayer, hiddenLayer })
            doc.Layers.Add(l);

        // 1. Closed LwPolyline with bulge arc (rounded equipment housing) on EQUIP_BODY
        var housing = new LwPolyline { Layer = bodyLayer, IsClosed = true };
        housing.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
        housing.Vertices.Add(new LwPolyline.Vertex(new XY(100, 0)) { Bulge = 0.4 });
        housing.Vertices.Add(new LwPolyline.Vertex(new XY(100, 80)));
        housing.Vertices.Add(new LwPolyline.Vertex(new XY(0, 80)));
        doc.Entities.Add(housing);

        // 2. Circle & Arc & Ellipse & Spline on EQUIP_BODY
        doc.Entities.Add(new Circle { Layer = bodyLayer, Center = new XYZ(50, 40, 0), Radius = 18 });
        doc.Entities.Add(new Arc { Layer = bodyLayer, Center = new XYZ(50, 40, 0), Radius = 25, StartAngle = 0, EndAngle = Math.PI });
        doc.Entities.Add(new Ellipse
        {
            Layer = bodyLayer,
            Center = new XYZ(50, 120, 0),
            MajorAxisEndPoint = new XYZ(20, 0, 0),
            RadiusRatio = 0.5,
            StartParameter = 0,
            EndParameter = Math.PI * 2
        });

        var spline = new Spline { Layer = bodyLayer, Degree = 3 };
        spline.ControlPoints.Add(new XYZ(0, 100, 0));
        spline.ControlPoints.Add(new XYZ(30, 140, 0));
        spline.ControlPoints.Add(new XYZ(70, 140, 0));
        spline.ControlPoints.Add(new XYZ(100, 100, 0));
        spline.Knots.AddRange([0, 0, 0, 0, 1, 1, 1, 1]);
        doc.Entities.Add(spline);

        // 3. Solid quad (bowtie order 1,2,3,4) & Hatch closed boundary
        doc.Entities.Add(new Solid
        {
            Layer = bodyLayer,
            FirstCorner = new XYZ(10, 10, 0),
            SecondCorner = new XYZ(25, 10, 0),
            ThirdCorner = new XYZ(10, 25, 0),
            FourthCorner = new XYZ(25, 25, 0)
        });

        var hatch = new Hatch { Layer = bodyLayer, IsSolid = true };
        var bp = new Hatch.BoundaryPath();
        var polyEdge = new Hatch.BoundaryPath.Polyline { IsClosed = true };
        polyEdge.Vertices.Add(new XYZ(75, 10, 0));
        polyEdge.Vertices.Add(new XYZ(90, 10, 0));
        polyEdge.Vertices.Add(new XYZ(90, 25, 0));
        polyEdge.Vertices.Add(new XYZ(75, 25, 0));
        bp.Edges.Add(polyEdge);
        hatch.Paths.Add(bp);
        doc.Entities.Add(hatch);

        // 4. Touching Line segments + Polyline2D + Polyline3D on PIPING
        doc.Entities.Add(new Line(new XYZ(100, 40, 0), new XYZ(140, 40, 0)) { Layer = pipingLayer });
        doc.Entities.Add(new Line(new XYZ(140, 40, 0), new XYZ(140, 90, 0)) { Layer = pipingLayer });
        doc.Entities.Add(new Line(new XYZ(140, 90, 0), new XYZ(180, 90, 0)) { Layer = pipingLayer });

        var p2d = new Polyline2D { Layer = pipingLayer, IsClosed = false };
        p2d.Vertices.Add(new Vertex2D(new XYZ(0, 40, 0)));
        p2d.Vertices.Add(new Vertex2D(new XYZ(-30, 40, 0)));
        doc.Entities.Add(p2d);

        var p3d = new Polyline3D { Layer = pipingLayer, IsClosed = false };
        p3d.Vertices.Add(new Vertex3D(new XYZ(-30, 40, 0)));
        p3d.Vertices.Add(new Vertex3D(new XYZ(-30, 80, 10)));
        doc.Entities.Add(p3d);

        // 5. Dense 300-vertex near-collinear contour to exercise RDP simplification
        var dense = new LwPolyline { Layer = pipingLayer, IsClosed = false };
        for (int i = 0; i <= 300; i++)
        {
            double x = -20 + i * 0.6;
            double y = -20 + Math.Sin(i * 0.1) * 0.05; // tiny micro-jitter on a straight pipe run
            dense.Vertices.Add(new LwPolyline.Vertex(new XY(x, y)));
        }
        doc.Entities.Add(dense);

        // 6. Tiny sub-pixel degenerate line segment that should be culled
        doc.Entities.Add(new Line(new XYZ(50, 50, 0), new XYZ(50.001, 50.001, 0)) { Layer = pipingLayer });

        // 7. Text & MText with AutoCAD formatting codes
        doc.Entities.Add(new TextEntity { Layer = bodyLayer, Value = "P-101 %%c50", InsertPoint = new XYZ(50, -5, 0), Height = 8 });
        doc.Entities.Add(new MText { Layer = bodyLayer, Value = "{\\fArial;MAIN PUMP\\P90%%d}", InsertPoint = new XYZ(50, 150, 0), Height = 6 });

        // 8. Named BLOCK ("VALVE_BLOCK") inserted via INSERT with rotation & scale
        var valveBlock = new BlockRecord("VALVE_BLOCK");
        var vPoly = new LwPolyline { IsClosed = true }; // Layer "0" inherits INSERT's layer!
        vPoly.Vertices.Add(new LwPolyline.Vertex(new XY(-10, -8)));
        vPoly.Vertices.Add(new LwPolyline.Vertex(new XY(10, 8)));
        vPoly.Vertices.Add(new LwPolyline.Vertex(new XY(10, -8)));
        vPoly.Vertices.Add(new LwPolyline.Vertex(new XY(-10, 8)));
        valveBlock.Entities.Add(vPoly);
        valveBlock.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 4 });
        doc.BlockRecords.Add(valveBlock);

        doc.Entities.Add(new Insert(valveBlock)
        {
            Layer = pipingLayer,
            InsertPoint = new XYZ(140, 65, 0),
            Rotation = Math.PI * 0.5,
            XScale = 1.2,
            YScale = 1.2
        });

        // 9. Noisy & hidden layers (must be filtered out by default)
        doc.Entities.Add(new Line(new XYZ(-500, -500, 0), new XYZ(500, -500, 0)) { Layer = borderLayer });
        doc.Entities.Add(new Line(new XYZ(500, -500, 0), new XYZ(500, 500, 0)) { Layer = borderLayer });
        doc.Entities.Add(new TextEntity { Layer = titleLayer, Value = "DWG REV 4", InsertPoint = new XYZ(400, -450, 0), Height = 20 });
        doc.Entities.Add(new Line(new XYZ(0, -100, 0), new XYZ(100, -100, 0)) { Layer = dimLayer });
        doc.Entities.Add(new Circle { Layer = defpointsLayer, Center = new XYZ(0, 0, 0), Radius = 1 });
        doc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(200, 200, 0)) { Layer = hiddenLayer });

        return doc;
    }

    [Theory]
    [InlineData(".dxf")]
    [InlineData(".dwg")]
    public void CadImporter_ReadsDxfAndDwg_FiltersNoisyLayers_OptimizesSize_AndRendersCleanly(string ext)
    {
        string cadPath = Path.Combine(_tempRoot, $"plant_pump{ext}");
        CadDocument doc = CreateIndustrialTestCadDocument();
        if (ext == ".dxf")
            DxfWriter.Write(cadPath, doc, binary: false);
        else
            DwgWriter.Write(cadPath, doc);

        // 1. Inspect drawing summary
        CadLoadedDocument loaded = CadImporter.Load(cadPath);
        Assert.Equal(ext == ".dwg" ? "DWG" : "DXF", loaded.Summary.Format);
        Assert.Contains(loaded.Summary.Layers, l => l.Name == "EQUIP_BODY" && !l.IsNoisyByDefault);
        Assert.Contains(loaded.Summary.Layers, l => l.Name == "DIM_DIMENSIONS" && l.IsNoisyByDefault);
        Assert.Contains(loaded.Summary.Layers, l => l.Name == "A-BORDER" && l.IsNoisyByDefault);
        Assert.Contains(loaded.Summary.Layers, l => l.Name == "DEFPOINTS" && l.IsNoisyByDefault);
        Assert.Contains(loaded.Summary.Blocks, b => b.Name == "VALVE_BLOCK" && b.EntityCount == 2);

        // 2. Import with default SCADA optimizer
        CadImportResult res = CadImporter.Import(loaded, new CadImportOptions
        {
            FilterNoisyLayers = true,
            SimplifyTolerance = 0.5,
            MinFeatureSize = 0.35,
            DecimalPlaces = 1,
            MergePathsByStyle = true
        });

        Assert.True(res.Stats.RawEntityCount >= 18);
        Assert.True(res.Stats.OutputElementCount > 0);
        Assert.True(res.Stats.VertexReductionPercent > 50.0,
            $"Expected >50% vertex reduction from dense polyline RDP, got {res.Stats.VertexReductionPercent}%");
        Assert.True(res.Stats.SizeReductionPercent > 40.0,
            $"Expected >40% byte reduction vs raw baseline, got {res.Stats.SizeReductionPercent}%");

        // Noisy layers must be dropped and reported
        Assert.Contains("DIM_DIMENSIONS", res.Stats.DroppedNoisyLayers);
        Assert.Contains("A-BORDER", res.Stats.DroppedNoisyLayers);
        Assert.Contains("TITLE_BLOCK", res.Stats.DroppedNoisyLayers);
        Assert.Contains("DEFPOINTS", res.Stats.DroppedNoisyLayers);
        Assert.DoesNotContain("layer-a-border", res.SvgXml);
        Assert.DoesNotContain("layer-dim_dimensions", res.SvgXml);
        Assert.DoesNotContain("layer-hidden_const", res.SvgXml);

        // Equipment layers must be preserved cleanly
        Assert.Contains("id=\"layer-equip_body\"", res.SvgXml);
        Assert.Contains("id=\"layer-piping\"", res.SvgXml);
        // AutoCAD special codes cleaned
        Assert.Contains("Ø50", res.SvgXml);
        Assert.Contains("90°", res.SvgXml);

        // Sanitizer + Portal V20 Linter -> 0 errors
        SanitizeResult san = SvgHmiSanitizer.Sanitize(res.SvgXml, wrapAsWidget: true, widgetName: "CadPump");
        Assert.True(san.RemainingDiagnostics.IsValid,
            string.Join("; ", san.RemainingDiagnostics.Diagnostics.Select(d => d.Message)));
        Assert.Equal(0, san.RemainingDiagnostics.ErrorCount);

        // Renders cleanly to PNG via SkiaSharp
        var renderer = new SkiaSvgRenderer();
        byte[] png = renderer.RenderPng(res.SvgXml, 128, 128);
        Assert.True(png.Length > 200);
    }

    [Fact]
    public void CadImporter_NamedBlockExtraction_AndYAxisFlipNormalization_AreAccurate()
    {
        string dxfPath = Path.Combine(_tempRoot, "block_and_y.dxf");
        var doc = new CadDocument(ACadVersion.AC1027);

        // Two horizontal lines: TOP at CAD Y=100, BOTTOM at CAD Y=0
        var topLayer = new Layer("TOP_LINE") { Color = Color.Red };
        var botLayer = new Layer("BOT_LINE") { Color = Color.Blue };
        doc.Layers.Add(topLayer);
        doc.Layers.Add(botLayer);
        doc.Entities.Add(new Line(new XYZ(0, 100, 0), new XYZ(100, 100, 0)) { Layer = topLayer });
        doc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(100, 0, 0)) { Layer = botLayer });

        // Add named block
        var blk = new BlockRecord("CUSTOM_MOTOR");
        blk.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 30 });
        blk.Entities.Add(new TextEntity { Value = "M", InsertPoint = new XYZ(0, 0, 0), Height = 12 });
        doc.BlockRecords.Add(blk);

        DxfWriter.Write(dxfPath, doc, binary: false);

        // 1. Verify Y-axis flip (CAD Y=100 must map to SMALLER SVG Y than CAD Y=0)
        CadImportResult msRes = CadImporter.Import(dxfPath, new CadImportOptions { MergePathsByStyle = false });
        XDocument xdoc = RtpuSvgSimulator.ParseXmlSafely(msRes.SvgXml);
        XElement topLine = xdoc.Descendants().First(e => e.Attribute("id")?.Value == "layer-top_line").Elements().First();
        XElement botLine = xdoc.Descendants().First(e => e.Attribute("id")?.Value == "layer-bot_line").Elements().First();
        double topSvgY = double.Parse(topLine.Attribute("y1")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        double botSvgY = double.Parse(botLine.Attribute("y1")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(topSvgY < botSvgY, $"Expected CAD top Y=100 ({topSvgY}) < CAD bottom Y=0 ({botSvgY}) in SVG Y-down space.");

        // 2. Extract ONLY named block "CUSTOM_MOTOR"
        CadImportResult blkRes = CadImporter.Import(dxfPath, new CadImportOptions { BlockName = "CUSTOM_MOTOR" });
        Assert.Equal("CUSTOM_MOTOR", blkRes.Stats.SourceBlockName);
        Assert.Contains("<circle", blkRes.SvgXml);
        Assert.Contains(">M<", blkRes.SvgXml);
        Assert.DoesNotContain("layer-top_line", blkRes.SvgXml);
    }

    [Fact]
    public void CadImporter_CyclicBlockInsert_AndEmptyDrawing_AreHandledSafely()
    {
        // 1. Cyclic block guard (A -> B -> A) loaded from real ASCII DXF must NOT stack overflow
        string cyclePath = Path.Combine(_tempRoot, "cyclic.dxf");
        var baseDoc = new CadDocument(ACadVersion.AC1027);
        var blkA = new BlockRecord("CYCLE_A");
        var blkB = new BlockRecord("CYCLE_B");
        blkA.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 10 });
        blkB.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 10, 0)));
        baseDoc.BlockRecords.Add(blkB);
        blkA.Entities.Add(new Insert(blkB) { InsertPoint = new XYZ(20, 0, 0) });
        baseDoc.BlockRecords.Add(blkA);
        baseDoc.Entities.Add(new Insert(blkA));
        DxfWriter.Write(cyclePath, baseDoc, binary: false);

        // Close the cycle by adding an INSERT of CYCLE_A inside CYCLE_B's BLOCK definition in the DXF BLOCKS section
        string dxfText = File.ReadAllText(cyclePath).Replace("\r\n", "\n");
        int blocksSec = dxfText.IndexOf("\nBLOCKS\n", StringComparison.Ordinal);
        Assert.True(blocksSec > 0);
        int blkBIdx = dxfText.IndexOf("\nCYCLE_B\n", blocksSec, StringComparison.Ordinal);
        int blkBEnd = dxfText.IndexOf("\nENDBLK\n", blkBIdx, StringComparison.Ordinal);
        Assert.True(blkBIdx > blocksSec && blkBEnd > blkBIdx);
        int insertPos = dxfText.LastIndexOf("\n  0\n", blkBEnd, StringComparison.Ordinal);
        if (insertPos < blkBIdx) insertPos = dxfText.LastIndexOf("\n0\n", blkBEnd, StringComparison.Ordinal);
        Assert.True(insertPos > blkBIdx);

        string cyclicInsertDxf =
            "\n0\nINSERT\n5\nFFFF\n100\nAcDbEntity\n8\n0\n100\nAcDbBlockReference\n2\nCYCLE_A\n10\n20.0\n20\n0.0\n30\n0.0";
        File.WriteAllText(cyclePath, dxfText.Insert(insertPos, cyclicInsertDxf));

        CadImportResult cycleRes = CadImporter.Import(cyclePath);
        Assert.True(cycleRes.Stats.OutputElementCount >= 2);
        Assert.Contains(cycleRes.Warnings, w => w.Contains("cyclic", StringComparison.OrdinalIgnoreCase));

        // 2. Empty CAD drawing produces valid empty SVG
        string emptyPath = Path.Combine(_tempRoot, "empty.dxf");
        DxfWriter.Write(emptyPath, new CadDocument(ACadVersion.AC1027), binary: false);
        CadImportResult emptyRes = CadImporter.Import(emptyPath);
        Assert.Equal(0, emptyRes.Stats.OutputElementCount);
        Assert.Contains("<svg", emptyRes.SvgXml);

        // 3. Error paths
        Assert.Throws<FileNotFoundException>(() => CadImporter.Import(Path.Combine(_tempRoot, "missing.dwg")));
        string badExt = Path.Combine(_tempRoot, "notcad.txt");
        File.WriteAllText(badExt, "hello");
        Assert.Throws<NotSupportedException>(() => CadImporter.Import(badExt));
        Assert.Throws<KeyNotFoundException>(() => CadImporter.Import(cyclePath, new CadImportOptions { BlockName = "NO_SUCH_BLOCK" }));

        // 4. Explicit empty IncludedLayers set must yield 0 elements (e.g., when user unchecks all layers in Studio)
        CadImportResult noneSelected = CadImporter.Import(cyclePath, new CadImportOptions { IncludedLayers = [] });
        Assert.Equal(0, noneSelected.Stats.OutputElementCount);
    }

    [Fact]
    public void CadGeometryOptimizer_HigherRdpTolerance_MonotonicallyReducesVertices()
    {
        var pts = new List<(double X, double Y)>();
        for (int i = 0; i <= 200; i++)
            pts.Add((i, Math.Sin(i * 0.15) * 4.0));

        var tol0 = CadGeometryOptimizer.SimplifyPolylineRdp(pts, 0.0, isClosed: false);
        var tolLow = CadGeometryOptimizer.SimplifyPolylineRdp(pts, 0.25, isClosed: false);
        var tolHigh = CadGeometryOptimizer.SimplifyPolylineRdp(pts, 2.5, isClosed: false);

        Assert.Equal(pts.Count, tol0.Count);
        Assert.True(tolLow.Count < tol0.Count);
        Assert.True(tolHigh.Count < tolLow.Count);
        Assert.Equal(pts[0], tolHigh[0]);
        Assert.Equal(pts[^1], tolHigh[^1]);
    }

    [Fact]
    public void CadImporter_EllipseSemiAxes_MirroredOcsNormal_ByLayerInBlock_AndBinaryDxf_AreAccurate()
    {
        var doc = new CadDocument(ACadVersion.AC1027);
        var pipingLayer = new Layer("PIPING") { Color = Color.Green };
        doc.Layers.Add(pipingLayer);

        // 1. Circle (r=10) inside a BLOCK on Layer "0" (Color.ByLayer) inserted onto Green PIPING layer
        var blk = new BlockRecord("VALVE_BYLAYER");
        blk.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 10 });
        doc.BlockRecords.Add(blk);
        doc.Entities.Add(new Insert(blk) { Layer = pipingLayer, InsertPoint = new XYZ(50, 50, 0) });

        // 2. Full Ellipse with semi-major = 20 (MajorAxis=40), semi-minor = 10 (MinorAxis=20)
        doc.Entities.Add(new Ellipse
        {
            Layer = pipingLayer,
            Center = new XYZ(50, 50, 0),
            MajorAxisEndPoint = new XYZ(20, 0, 0),
            RadiusRatio = 0.5,
            StartParameter = 0,
            EndParameter = Math.PI * 2
        });

        // Write & read as BINARY DXF
        string binDxfPath = Path.Combine(_tempRoot, "binary_test.dxf");
        DxfWriter.Write(binDxfPath, doc, binary: true);

        CadImportResult res = CadImporter.Import(binDxfPath, new CadImportOptions { DecimalPlaces = 2 });
        XDocument xdoc = RtpuSvgSimulator.ParseXmlSafely(res.SvgXml);

        XElement circleEl = xdoc.Descendants().First(e => e.Name.LocalName == "circle");
        XElement ellipseEl = xdoc.Descendants().First(e => e.Name.LocalName == "ellipse");

        // Block Layer "0" ByLayer entity MUST inherit PIPING's green (#00FF00), NOT Layer 0's default slate
        Assert.Equal("#00FF00", circleEl.Attribute("stroke")?.Value);

        // Ellipse rx MUST be 2x circle r (semi-major=20 vs r=10), and ry MUST equal circle r (semi-minor=10)
        double r = double.Parse(circleEl.Attribute("r")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        double rx = double.Parse(ellipseEl.Attribute("rx")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        double ry = double.Parse(ellipseEl.Attribute("ry")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(rx / r, 1.98, 2.02);
        Assert.InRange(ry / r, 0.98, 1.02);

        // 3. Mirrored OCS Circle (Normal = (0,0,-1)): OCS (-80, 0) maps to WCS (+80, 0), right side of Line(0..100)
        var ocsDoc = new CadDocument(ACadVersion.AC1027);
        ocsDoc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(100, 0, 0)));
        ocsDoc.Entities.Add(new Circle { Normal = new XYZ(0, 0, -1), Center = new XYZ(-80, 0, 0), Radius = 10 });
        CadImportResult ocsRes = CadImporter.Import(CadImporter.FromDocument(ocsDoc), new CadImportOptions { MergePathsByStyle = false });
        XDocument ocsSvg = RtpuSvgSimulator.ParseXmlSafely(ocsRes.SvgXml);
        XElement lineEl = ocsSvg.Descendants().First(e => e.Name.LocalName == "line");
        XElement ocsCircleEl = ocsSvg.Descendants().First(e => e.Name.LocalName == "circle");
        double lx1 = double.Parse(lineEl.Attribute("x1")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        double lx2 = double.Parse(lineEl.Attribute("x2")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        double cx = double.Parse(ocsCircleEl.Attribute("cx")!.Value, System.Globalization.CultureInfo.InvariantCulture);
        double lineMidX = (lx1 + lx2) * 0.5;
        Assert.True(cx > lineMidX, $"Mirrored OCS Circle at OCS (-80,0) -> WCS (+80,0) must land on right half (> {lineMidX}), got cx={cx}.");
    }

    [Fact]
    public void CadImporter_MultiLoopHatchIslandHole_4LineClosedLoop_BlockAttributes_AndGetLayersForBlock()
    {
        // 1. Solid Hatch with outer ring + inner island hole must emit ONE compound path with evenodd rule
        var hDoc = new CadDocument(ACadVersion.AC1027);
        var hatch = new Hatch { IsSolid = true };
        var outer = new Hatch.BoundaryPath();
        var outerPoly = new Hatch.BoundaryPath.Polyline { IsClosed = true };
        outerPoly.Vertices.AddRange([new XYZ(0, 0, 0), new XYZ(100, 0, 0), new XYZ(100, 100, 0), new XYZ(0, 100, 0)]);
        outer.Edges.Add(outerPoly);
        var island = new Hatch.BoundaryPath();
        var islandPoly = new Hatch.BoundaryPath.Polyline { IsClosed = true };
        islandPoly.Vertices.AddRange([new XYZ(30, 30, 0), new XYZ(70, 30, 0), new XYZ(70, 70, 0), new XYZ(30, 70, 0)]);
        island.Edges.Add(islandPoly);
        hatch.Paths.Add(outer);
        hatch.Paths.Add(island);
        hDoc.Entities.Add(hatch);

        CadImportResult hRes = CadImporter.Import(CadImporter.FromDocument(hDoc));
        Assert.Equal(1, hRes.Stats.OutputElementCount);
        XDocument hSvg = RtpuSvgSimulator.ParseXmlSafely(hRes.SvgXml);
        XElement hPath = hSvg.Descendants().Single(e => e.Name.LocalName == "path");
        Assert.Equal("evenodd", hPath.Attribute("fill-rule")?.Value);
        Assert.Equal(2, hPath.Attribute("d")!.Value.Count(ch => ch == 'Z'));

        // 2. 4 individual CAD LINEs forming a closed square tank + 1 open inlet pipe line
        var lineDoc = new CadDocument(ACadVersion.AC1027);
        lineDoc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(100, 0, 0)));
        lineDoc.Entities.Add(new Line(new XYZ(100, 0, 0), new XYZ(100, 100, 0)));
        lineDoc.Entities.Add(new Line(new XYZ(100, 100, 0), new XYZ(0, 100, 0)));
        lineDoc.Entities.Add(new Line(new XYZ(0, 100, 0), new XYZ(0, 0, 0)));
        lineDoc.Entities.Add(new Line(new XYZ(120, 50, 0), new XYZ(160, 50, 0))); // Disjoint open pipe

        CadImportResult lineRes = CadImporter.Import(CadImporter.FromDocument(lineDoc), new CadImportOptions { MergePathsByStyle = true });
        XDocument lineSvg = RtpuSvgSimulator.ParseXmlSafely(lineRes.SvgXml);
        var linePaths = lineSvg.Descendants().Where(e => e.Name.LocalName == "path").ToList();
        Assert.Equal(2, linePaths.Count); // 1 closed loop path (with Z) + 1 open stroke path
        Assert.Single(linePaths, p => p.Attribute("d")!.Value.EndsWith('Z'));

        // DirectBodyColor binds ONLY the closed 4-line square tank, leaving the open pipe untouched!
        DynamicBindResult tankBind = SvgDynamicBinder.ApplyBinding(lineRes.SvgXml, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectBodyColor,
            TargetKind = BindTargetKind.AllShapes
        });
        Assert.Equal(1, tankBind.BoundElementCount);
        Assert.Equal(0, tankBind.LintReport.ErrorCount);

        // 3. Block with AttributeDefinition template + Insert with real AttributeEntity value + GetLayersForBlock
        var attDoc = new CadDocument(ACadVersion.AC1027);
        var blkLayer = new Layer("BLK_ONLY_LAYER") { Color = Color.Cyan };
        attDoc.Layers.Add(blkLayer);
        var tagBlk = new BlockRecord("TAGGED_PUMP");
        tagBlk.Entities.Add(new Circle { Layer = blkLayer, Center = new XYZ(0, 0, 0), Radius = 15 });
        tagBlk.Entities.Add(new AttributeDefinition { Tag = "TAG_NO", Value = "TEMPLATE_TAG", InsertPoint = new XYZ(0, 0, 0), Height = 5 });
        attDoc.BlockRecords.Add(tagBlk);

        var ins = new Insert(tagBlk) { InsertPoint = new XYZ(40, 40, 0) };
        ins.Attributes.Clear();
        ins.Attributes.Add(new AttributeEntity { Tag = "TAG_NO", Value = "P-202", InsertPoint = new XYZ(40, 40, 0), Height = 5 });
        attDoc.Entities.Add(ins);

        CadLoadedDocument loadedAtt = CadImporter.FromDocument(attDoc);
        CadImportResult attRes = CadImporter.Import(loadedAtt);
        Assert.Contains(">P-202<", attRes.SvgXml);
        Assert.DoesNotContain("TEMPLATE_TAG", attRes.SvgXml);

        IReadOnlyList<CadLayerInfo> blockLayers = CadImporter.GetLayersForBlock(loadedAtt, "TAGGED_PUMP");
        Assert.Contains(blockLayers, l => l.Name == "BLK_ONLY_LAYER" && l.EntityCount == 1);
    }

    [Fact]
    public void CadImporter_BoxCropWindowVsCrossing_AndViewportSceneHitTestBlock_IsolateEquipmentCleanly()
    {
        // Build a synthetic two-machine factory flowsheet with:
        //  - Giant outer plant frame INSERT ("PLANT_FRAME") spanning (-200,-200)..(600,300)
        //  - Machine A ("MILL_UNIT_A") inserted at (50, 50) spanning (30,30)..(70,70)
        //  - Machine B ("SILO_UNIT_B") inserted at (350, 50) spanning (330,30)..(370,70)
        //  - Long external process pipe running from Machine A (70,50) to Machine B (330,50)
        //  - Local text tag "M-101" inside Machine A and "S-202" inside Machine B
        var doc = new CadDocument(ACadVersion.AC1027);
        var equipLayer = new Layer("EQUIPMENT") { Color = new Color(255, 255, 255) };
        var pipeLayer = new Layer("PROCESS_PIPE") { Color = Color.Cyan };
        var frameLayer = new Layer("PLANT_OUTLINE") { Color = Color.DarkGray };
        doc.Layers.Add(equipLayer);
        doc.Layers.Add(pipeLayer);
        doc.Layers.Add(frameLayer);

        var frameBlk = new BlockRecord("PLANT_FRAME");
        var framePoly = new LwPolyline { Layer = frameLayer, IsClosed = true };
        framePoly.Vertices.Add(new LwPolyline.Vertex(new XY(-200, -200)));
        framePoly.Vertices.Add(new LwPolyline.Vertex(new XY(600, -200)));
        framePoly.Vertices.Add(new LwPolyline.Vertex(new XY(600, 300)));
        framePoly.Vertices.Add(new LwPolyline.Vertex(new XY(-200, 300)));
        frameBlk.Entities.Add(framePoly);
        doc.BlockRecords.Add(frameBlk);

        var millBlk = new BlockRecord("MILL_UNIT_A");
        var millBody = new LwPolyline { Layer = equipLayer, IsClosed = true };
        millBody.Vertices.Add(new LwPolyline.Vertex(new XY(-20, -20)));
        millBody.Vertices.Add(new LwPolyline.Vertex(new XY(20, -20)));
        millBody.Vertices.Add(new LwPolyline.Vertex(new XY(20, 20)));
        millBody.Vertices.Add(new LwPolyline.Vertex(new XY(-20, 20)));
        millBlk.Entities.Add(millBody);
        millBlk.Entities.Add(new Circle { Layer = equipLayer, Center = new XYZ(0, 0, 0), Radius = 10 });
        doc.BlockRecords.Add(millBlk);

        var siloBlk = new BlockRecord("SILO_UNIT_B");
        siloBlk.Entities.Add(new Circle { Layer = equipLayer, Center = new XYZ(0, 0, 0), Radius = 20 });
        doc.BlockRecords.Add(siloBlk);

        doc.Entities.Add(new Insert(frameBlk) { Layer = frameLayer, InsertPoint = new XYZ(0, 0, 0) });
        doc.Entities.Add(new Insert(millBlk) { Layer = equipLayer, InsertPoint = new XYZ(50, 50, 0) });
        doc.Entities.Add(new Insert(siloBlk) { Layer = equipLayer, InsertPoint = new XYZ(350, 50, 0) });
        doc.Entities.Add(new Line(new XYZ(70, 50, 0), new XYZ(330, 50, 0)) { Layer = pipeLayer });
        doc.Entities.Add(new TextEntity { Layer = equipLayer, Value = "M-101", InsertPoint = new XYZ(50, 50, 0), Height = 5 });
        doc.Entities.Add(new TextEntity { Layer = equipLayer, Value = "S-202", InsertPoint = new XYZ(350, 50, 0), Height = 5 });

        CadLoadedDocument loaded = CadImporter.FromDocument(doc);

        // 1. BuildViewportScene & HitTestBlock: clicking inside Machine A (50,50) must select MILL_UNIT_A,
        //    NOT the giant enclosing PLANT_FRAME!
        CadViewportScene scene = CadImporter.BuildViewportScene(loaded);
        Assert.True(scene.WorldBounds.IsValid);
        Assert.True(scene.BlockInstances.Count >= 3);

        CadBlockInstanceBox? hitA = scene.HitTestBlock(50, 50);
        Assert.NotNull(hitA);
        Assert.Equal("MILL_UNIT_A", hitA!.BlockName);

        CadBlockInstanceBox? hitB = scene.HitTestBlock(350, 50);
        Assert.NotNull(hitB);
        Assert.Equal("SILO_UNIT_B", hitB!.BlockName);

        // Clicking far outside both machines but inside PLANT_FRAME returns PLANT_FRAME
        CadBlockInstanceBox? hitFrame = scene.HitTestBlock(-150, -150);
        Assert.NotNull(hitFrame);
        Assert.Equal("PLANT_FRAME", hitFrame!.BlockName);

        // 2. WindowInside box crop around Machine A (20,20)..(80,80):
        //    Must keep Machine A + "M-101", and EXCLUDE the long external pipe (70..330), PLANT_FRAME, and Machine B!
        var cropA = new CadWorldBounds(20, 20, 80, 80);
        CadImportResult winRes = CadImporter.Import(loaded, new CadImportOptions
        {
            CropBounds = cropA,
            CropMode = CadCropMode.WindowInside,
            MergePathsByStyle = false
        });
        Assert.Contains("layer-equipment", winRes.SvgXml);
        Assert.Contains(">M-101<", winRes.SvgXml);
        Assert.DoesNotContain("layer-process_pipe", winRes.SvgXml);
        Assert.DoesNotContain("layer-plant_outline", winRes.SvgXml);
        Assert.DoesNotContain(">S-202<", winRes.SvgXml);

        // 3. Crossing box crop with the EXACT same rectangle (20,20)..(80,80):
        //    Must INCLUDE the touching external process pipe (starts at x=70) AND Machine A, while still excluding Machine B!
        CadImportResult crossRes = CadImporter.Import(loaded, new CadImportOptions
        {
            CropBounds = cropA,
            CropMode = CadCropMode.Crossing,
            MergePathsByStyle = false
        });
        Assert.Contains("layer-equipment", crossRes.SvgXml);
        Assert.Contains("layer-process_pipe", crossRes.SvgXml);
        Assert.Contains(">M-101<", crossRes.SvgXml);
        Assert.DoesNotContain(">S-202<", crossRes.SvgXml);

        // 4. Cropped telemetry measures the cropped selection (not full drawing), and reversed drag coords match identically
        Assert.True(winRes.Stats.RawEntityCount < crossRes.Stats.RawEntityCount);
        CadImportResult revRes = CadImporter.Import(loaded, new CadImportOptions
        {
            CropBounds = new CadWorldBounds(80, 80, 20, 20),
            CropMode = CadCropMode.WindowInside,
            MergePathsByStyle = false
        });
        Assert.Equal(winRes.Stats.OutputElementCount, revRes.Stats.OutputElementCount);
        Assert.Equal(winRes.Stats.RawEntityCount, revRes.Stats.RawEntityCount);
    }

    [Fact]
    public void CadImporter_HatchSplineBoundaryEdge_EvaluatesCoxDeBoorWithoutOriginArtifacts()
    {
        // Regression test: Hatch boundary paths with cubic B-spline edges far from (0,0) must NEVER emit (0,0) rays
        var doc = new CadDocument(ACadVersion.AC1027);
        var hatch = new Hatch { IsSolid = true };
        var bp = new Hatch.BoundaryPath();

        var sp = new Hatch.BoundaryPath.Spline { Degree = 3, IsRational = false };
        sp.ControlPoints.AddRange(
        [
            new XYZ(25000, 5000, 1),
            new XYZ(25040, 5080, 1),
            new XYZ(25080, 5080, 1),
            new XYZ(25120, 5000, 1)
        ]);
        sp.Knots.AddRange([0, 0, 0, 0, 1, 1, 1, 1]);
        bp.Edges.Add(sp);
        bp.Edges.Add(new Hatch.BoundaryPath.Line { Start = new XY(25120, 5000), End = new XY(25000, 5000) });
        hatch.Paths.Add(bp);
        doc.Entities.Add(hatch);

        CadViewportScene scene = CadImporter.BuildViewportScene(CadImporter.FromDocument(doc));
        Assert.Single(scene.Polylines);
        Assert.True(scene.WorldBounds.MinX >= 24999.0, $"Expected spline hatch MinX >= 24999, got {scene.WorldBounds.MinX}");
        Assert.True(scene.WorldBounds.MinY >= 4999.0, $"Expected spline hatch MinY >= 4999, got {scene.WorldBounds.MinY}");
        Assert.True(scene.WorldBounds.MaxX <= 25121.0, $"Expected spline hatch MaxX <= 25121, got {scene.WorldBounds.MaxX}");
    }

    [Fact]
    public void CadImporter_SolidBodySilhouette_WorksEndToEndForWinCcSvghmiAndWinCcOaPanel()
    {
        // L-shaped CAD wireframe built from separate open LINEs with internal T-junction dividers
        var doc = new CadDocument(ACadVersion.AC1027);
        var layer = new Layer("MACHINE") { Color = Color.Green };
        doc.Layers.Add(layer);
        doc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(200, 0, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(200, 0, 0), new XYZ(200, 80, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(200, 80, 0), new XYZ(120, 80, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(120, 80, 0), new XYZ(120, 160, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(120, 160, 0), new XYZ(0, 160, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(0, 160, 0), new XYZ(0, 0, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(0, 80, 0), new XYZ(120, 80, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(60, 0, 0), new XYZ(60, 160, 0)) { Layer = layer });

        CadImportResult res = CadImporter.Import(CadImporter.FromDocument(doc), new CadImportOptions
        {
            GenerateSolidBodySilhouette = true,
            HighContrastLinesOnSolidBody = true,
            MergePathsByStyle = false
        });

        Assert.Contains("id=\"layer-body-silhouette\"", res.SvgXml);
        Assert.Contains("id=\"cad-body-silhouette\"", res.SvgXml);
        Assert.Contains("stroke=\"#1C242E\"", res.SvgXml);
        Assert.DoesNotContain("#00FF00", res.SvgXml);

        // 1. WinCC Unified / RT Prof V20 dynamic BodyColor binding -> 0 Portal V20 XSD lint errors
        DynamicBindResult bound = SvgDynamicBinder.ApplyBinding(res.SvgXml, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectBodyColor,
            TargetKind = BindTargetKind.AllShapes,
            WidgetName = "SolidMachine"
        });
        Assert.True(bound.BoundElementCount >= 1);
        Assert.Equal(0, bound.LintReport.ErrorCount);
        Assert.Contains("hmi-bind:fill", bound.BoundXml);

        // 2. WinCC OA native XML panel -> #cad-body-silhouette becomes an editable POLYGON with dynamic backCol
        WinCcOaPanelExportResult oa = WinCcOaPanelExporter.ExportPanel(bound.BoundXml, "SolidMachine");
        Assert.Contains(oa.Shapes, s => s.Name.Contains("cad_body_silhouette", StringComparison.OrdinalIgnoreCase) && s.ShapeType == "POLYGON" && s.IsDynamicFill);
    }
}

using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using ScadaGraphics.Cad;
using ScadaGraphics.Cli;
using ScadaGraphics.Core.Catalog;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Export.Citect;
using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class CitectNativeVectorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ScadaCitectVecTests_{Guid.NewGuid():N}");

    public CitectNativeVectorTests()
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

    [Fact]
    public void CitectNativeVectorExporter_EmitsNativeIGraphicsBuilder2Shapes_FilledAndGrouped()
    {
        ScadaSymbolDocument sym = SymbolCatalog.Generate("centrifugal-pump", ScadaThemeRegistry.ClassicWinCc, "P-101");
        string svghmi = SvgHmiCompiler.CompileWidget(sym, SvgHmiDtdVersion.Svg14);

        CitectNativeVectorResult res = CitectNativeVectorExporter.Export(svghmi, "centrifugal-pump", new CitectNativeVectorOptions
        {
            TargetSizePx = 240,
            OriginX = 100,
            OriginY = 100,
            GroupShapes = true,
            FillOnOffExpression = "P101_RUN"
        });

        Assert.True(res.Shapes.Count >= 4);
        Assert.True(res.FilledShapeCount >= 2);
        Assert.Contains("GraphicsBuilder.Application", res.VbScript);
        Assert.Contains("gb.OptionDisplayPropertiesOnNew = False", res.VbScript);
        Assert.Contains("gb.AttributeSetFill = 1", res.VbScript);
        Assert.Contains("gb.AttributeFillOnColourEx =", res.VbScript);
        Assert.Contains("gb.PageGroupSelectedObjects", res.VbScript);
        Assert.Contains("gb.PropertiesFillColourPut 0, \"P101_RUN\"", res.VbScript);
        Assert.DoesNotContain("PageImport", res.VbScript);
        Assert.Contains("SysWOW64\\cscript.exe", res.LauncherCmd);
    }

    [Fact]
    public void CitectNativeVectorExporter_AutoFillsClosedAutoCadWireframe_ForCitectFillColor()
    {
        // Pure AutoCAD wireframe: closed 4-corner machine housing + inner circle + open inlet pipe
        var doc = new CadDocument(ACadVersion.AC1027);
        var layer = new Layer("EQUIP") { Color = Color.Green };
        doc.Layers.Add(layer);

        var body = new LwPolyline { Layer = layer, IsClosed = true };
        body.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
        body.Vertices.Add(new LwPolyline.Vertex(new XY(100, 0)));
        body.Vertices.Add(new LwPolyline.Vertex(new XY(100, 80)));
        body.Vertices.Add(new LwPolyline.Vertex(new XY(0, 80)));
        doc.Entities.Add(body);
        doc.Entities.Add(new Circle { Layer = layer, Center = new XYZ(50, 40, 0), Radius = 15 });
        doc.Entities.Add(new Line(new XYZ(100, 40, 0), new XYZ(140, 40, 0)) { Layer = layer });

        CadImportResult cad = CadImporter.Import(CadImporter.FromDocument(doc));

        CitectNativeVectorResult vec = CitectNativeVectorExporter.Export(cad.SvgXml, "wireframe_mill", new CitectNativeVectorOptions
        {
            TargetSizePx = 260,
            AutoFillClosedWireframes = true,
            GroupShapes = true
        });

        // Both the closed housing and circle must be emitted as filled native shapes (Fill -> Color enabled)
        Assert.True(vec.FilledShapeCount >= 2, $"Expected >=2 filled closed wireframe shapes, got {vec.FilledShapeCount}.");
        Assert.True(vec.OpenShapeCount >= 1, $"Expected >=1 open pipe line, got {vec.OpenShapeCount}.");
        Assert.Contains("AddRect ", vec.VbScript);
        Assert.Contains("AddEllipse ", vec.VbScript);
        Assert.Contains("AddLine ", vec.VbScript);
    }

    [Fact]
    public void CitectNativeVectorExporter_TracesSolidOuterBodySilhouette_AcrossTJunctionWireframes()
    {
        // Build an L-shaped machine housing made exclusively of open LINE segments with internal T-junctions
        // (cannot be closed by simple degree-2 endpoint chaining, just like real factory CAD drawings!)
        var doc = new CadDocument(ACadVersion.AC1027);
        var layer = new Layer("MACHINE") { Color = Color.Green };
        doc.Layers.Add(layer);

        // Outer L-shape boundary made of separate open lines + interior T-junction divider walls
        doc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(200, 0, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(200, 0, 0), new XYZ(200, 80, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(200, 80, 0), new XYZ(120, 80, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(120, 80, 0), new XYZ(120, 160, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(120, 160, 0), new XYZ(0, 160, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(0, 160, 0), new XYZ(0, 0, 0)) { Layer = layer });
        // Internal T-junction divider beams breaking degree-2 chaining
        doc.Entities.Add(new Line(new XYZ(0, 80, 0), new XYZ(120, 80, 0)) { Layer = layer });
        doc.Entities.Add(new Line(new XYZ(60, 0, 0), new XYZ(60, 160, 0)) { Layer = layer });

        CadImportResult cad = CadImporter.Import(CadImporter.FromDocument(doc), new CadImportOptions { MergePathsByStyle = false });
        CitectNativeVectorResult vec = CitectNativeVectorExporter.Export(cad.SvgXml, "t_junction_machine", new CitectNativeVectorOptions
        {
            TargetSizePx = 240,
            GenerateSolidBodySilhouette = true,
            GroupShapes = true
        });

        // Must trace a solid filled ClosedPolygon covering the full L-shaped machine silhouette!
        CitectVectorShape? silhouette = vec.Shapes.FirstOrDefault(s => s.Kind == CitectVectorShapeKind.ClosedPolygon && s.IsFilled);
        Assert.NotNull(silhouette);
        Assert.True(silhouette!.AreaPx > 10000, $"Expected large solid L-body silhouette area > 10000 px^2, got {silhouette.AreaPx}");
        Assert.InRange(silhouette.Points.Count, 5, 24);
        Assert.Contains("AddPoly Array(", vec.VbScript);
    }

    [Fact]
    public void ExportServiceAndCli_CitectTarget_ProducesNativeVectorScriptsAndValidImportHelper()
    {
        // 1. ExportService CitectClassic pack includes CitectNativeVectors/*.vbs & *.cmd + valid ctdraw32.tlb import helper
        string vaultDir = Path.Combine(_tempRoot, "vault");
        SymbolVault vault = SymbolVaultService.InitializeVault(vaultDir, "Citect Test Vault", seedBuiltinCatalog: true);
        string outDir = Path.Combine(_tempRoot, "citect_out");

        var pack = new ProjectExportPack
        {
            PackId = "citect-test",
            Name = "Citect Test",
            Target = ScadaTarget.CitectClassic,
            ThemeId = "classic-wincc",
            SymbolIds = ["silo-conical"],
            States = [EquipmentState.Stopped, EquipmentState.Running],
            Rotations = [0],
            RasterSize = 128
        };

        ScadaExportReport report = ScadaExportService.ExportPack(vault, pack, outDir, new SkiaSvgRenderer());
        Assert.Contains(report.FilesWritten, f => f.EndsWith("silo-conical_draw_citect.vbs", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.FilesWritten, f => f.EndsWith("silo-conical_draw_citect.cmd", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.FilesWritten, f => f.Equals("import-citect.vbs", StringComparison.OrdinalIgnoreCase));

        string importHelper = File.ReadAllText(Path.Combine(outDir, "import-citect.vbs"));
        Assert.Contains("gb.PageNewEx 2", importHelper);
        Assert.Contains("gb.PageImport ", importHelper);
        Assert.Contains("gb.PageSaveAsEx ", importHelper);
        Assert.DoesNotContain("gb.SymbolNew", importHelper);

        // 2. CLI generate --format citect-vbs + cad-import --out *.vbs
        string genVbs = Path.Combine(_tempRoot, "pump.vbs");
        using var swOut = new StringWriter();
        using var swErr = new StringWriter();
        int rcGen = CliApplication.Run(["generate", "centrifugal-pump", "--format", "citect-vbs", "--out", genVbs], swOut, swErr);
        Assert.Equal(0, rcGen);
        Assert.True(File.Exists(genVbs));
        Assert.True(File.Exists(Path.ChangeExtension(genVbs, ".cmd")));
        Assert.Contains("DrawPolygonEnd", File.ReadAllText(genVbs));

        string dxfPath = Path.Combine(_tempRoot, "equip.dxf");
        DxfWriter.Write(dxfPath, CadImporterAndOptimizerTests.CreateIndustrialTestCadDocument(), binary: false);
        string cadVbs = Path.Combine(_tempRoot, "equip_citect.vbs");
        int rcCad = CliApplication.Run(["cad-import", dxfPath, "--out", cadVbs], swOut, swErr);
        Assert.Equal(0, rcCad);
        Assert.True(File.Exists(cadVbs));
        Assert.Contains("gb.PageGroupSelectedObjects", File.ReadAllText(cadVbs));
    }
}

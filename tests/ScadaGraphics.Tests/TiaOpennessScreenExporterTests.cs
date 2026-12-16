using System.Xml.Linq;
using ScadaGraphics.Cli;
using ScadaGraphics.Core.Catalog;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Export.TiaPortal;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class TiaOpennessScreenExporterTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ScadaOpennessTests_{Guid.NewGuid():N}");

    public TiaOpennessScreenExporterTests()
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
    public void Export_CadSilhouetteSvg_EmitsAnimatedBodyPolygonWithBitmaskFlashingRanges_AndTransparentDetailShapes()
    {
        const string cadSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 200" width="256" height="200">
              <g id="layer-body-silhouette">
                <path id="cad-body-silhouette" d="M20 60 L90 60 L105 15 L150 15 L165 60 L236 60 L236 185 L20 185 Z" fill="#C0C0C0" stroke="none" />
              </g>
              <g id="layer-detail">
                <line x1="20" y1="120" x2="236" y2="120" stroke="#1C242E" stroke-width="2" />
                <circle cx="60" cy="150" r="14" fill="none" stroke="#1C242E" stroke-width="2" />
                <rect x="170" y="75" width="44" height="26" fill="none" stroke="#1C242E" stroke-width="2" />
              </g>
            </svg>
            """;

        TiaOpennessScreenResult res = TiaOpennessScreenExporter.Export(
            cadSvg,
            "RollerMill_01",
            new TiaOpennessScreenOptions
            {
                ScreenName = "RollerMill_01",
                StateMap = StateColorMapRegistry.PlcBitmaskStatusWord,
                AppearanceTagName = "Motor_Status",
                AttachAppearanceAnimation = true,
                GroupShapes = false
            });

        Assert.Equal("RollerMill_01", res.ScreenName);
        Assert.Equal(1, res.AnimatedBodyShapeCount);
        Assert.True(res.DetailShapeCount >= 3);
        Assert.Contains("ScadaGraphics_Staging_HMI", res.ImportScriptPs1, StringComparison.Ordinal);

        XDocument doc = XDocument.Parse(res.ScreenXml);
        Assert.Equal("V20", doc.Root!.Element("Engineering")?.Attribute("version")?.Value);

        // Exactly 1 RangeAppearanceAnimation attached to the solid body Polygon (NOT to transparent detail shapes)
        List<XElement> anims = doc.Descendants("Hmi.Dynamic.RangeAppearanceAnimation").ToList();
        Assert.Single(anims);

        XElement anim = anims[0];
        Assert.Equal("Motor_Status", anim.Descendants("Tag").First().Element("Name")?.Value);

        List<XElement> ranges = anim.Descendants("Hmi.Dynamic.Range").ToList();
        Assert.Equal(8, ranges.Count);
        Assert.All(ranges, r => Assert.Equal("RangeValues", r.Attribute("CompositionName")?.Value));

        // Verify state 0 (solid silver), state 4 (flashing red <-> silver), state 20 (flashing red <-> blue), state 21 (flashing dark green <-> red)
        XElement r0 = ranges.Single(r => r.Element("AttributeList")?.Element("LowerLimit")?.Value == "0");
        Assert.Equal("192, 192, 192", r0.Element("AttributeList")!.Element("BackColor")!.Value);
        Assert.Equal("No", r0.Element("AttributeList")!.Element("FlashingType")!.Value);

        XElement r4 = ranges.Single(r => r.Element("AttributeList")?.Element("LowerLimit")?.Value == "4");
        Assert.Equal("255, 0, 0", r4.Element("AttributeList")!.Element("BackColor")!.Value);
        Assert.Equal("192, 192, 192", r4.Element("AttributeList")!.Element("ForeColor")!.Value);
        Assert.Equal("Medium", r4.Element("AttributeList")!.Element("FlashingType")!.Value);

        XElement r20 = ranges.Single(r => r.Element("AttributeList")?.Element("LowerLimit")?.Value == "20");
        Assert.Equal("255, 0, 0", r20.Element("AttributeList")!.Element("BackColor")!.Value);
        Assert.Equal("51, 102, 255", r20.Element("AttributeList")!.Element("ForeColor")!.Value);
        Assert.Equal("Medium", r20.Element("AttributeList")!.Element("FlashingType")!.Value);

        XElement r21 = ranges.Single(r => r.Element("AttributeList")?.Element("LowerLimit")?.Value == "21");
        Assert.Equal("0, 128, 0", r21.Element("AttributeList")!.Element("BackColor")!.Value);
        Assert.Equal("255, 0, 0", r21.Element("AttributeList")!.Element("ForeColor")!.Value);
        Assert.Equal("Medium", r21.Element("AttributeList")!.Element("FlashingType")!.Value);

        // Verify horizontal line polyline emits exact Height=0 matching Portal V20 Points_EOM validation
        XElement horizLine = doc.Descendants("Hmi.Screen.Polyline").First();
        Assert.Equal("0", horizLine.Element("AttributeList")!.Element("Height")!.Value);

        // Verify Polygon <Points> uses exact Siemens <Item>x, y</Item> syntax
        XElement bodyPoly = doc.Descendants("Hmi.Screen.Polygon").First();
        string pts = bodyPoly.Element("AttributeList")!.Element("Points")!.Value;
        Assert.Contains("<Item>", pts, StringComparison.Ordinal);
        Assert.Contains("</Item>", pts, StringComparison.Ordinal);

        // Verify transparent detail circle & rect have BackFillStyle = Transparent and 0 animations
        XElement detailCircle = doc.Descendants("Hmi.Screen.Circle").First();
        Assert.Equal("Transparent", detailCircle.Element("AttributeList")!.Element("BackFillStyle")!.Value);
        Assert.Empty(detailCircle.Descendants("Hmi.Dynamic.RangeAppearanceAnimation"));
    }

    [Fact]
    public void Export_CatalogSymbolWithGroupOption_EmitsHmiScreenGroupAndStripsIsaBadges()
    {
        string pumpWidget = SvgHmiCompiler.CompileWidget(
            SymbolCatalog.Generate("centrifugal-pump", ScadaThemeRegistry.Isa101));

        TiaOpennessScreenResult res = TiaOpennessScreenExporter.Export(
            pumpWidget,
            "Pump_101",
            new TiaOpennessScreenOptions
            {
                ScreenName = "Pump_101",
                StateMap = StateColorMapRegistry.PlcBitmaskStatusWord,
                GroupShapes = true
            });

        Assert.True(res.TotalShapeCount >= 2);
        Assert.True(res.AnimatedBodyShapeCount >= 1);

        XDocument doc = XDocument.Parse(res.ScreenXml);
        XElement grp = Assert.Single(doc.Descendants("Hmi.Screen.Group"));
        Assert.Equal("Pump_101_Group", grp.Element("AttributeList")!.Element("ObjectName")!.Value);
        Assert.True(grp.Element("ObjectList")!.Elements().Count() >= 2);
    }

    [Fact]
    public void ExportService_AndCli_ProduceTiaOpennessVectorScreensAndImportHelpers()
    {
        string vaultDir = Path.Combine(_tempRoot, "vault");
        string packOutDir = Path.Combine(_tempRoot, "pack_out");
        SymbolVault vault = SymbolVaultService.InitializeVault(vaultDir, "Openness Vault", seedBuiltinCatalog: false);
        SymbolVaultService.ImportXmlContent(
            vault,
            SvgHmiCompiler.CompileWidget(SymbolCatalog.Generate("centrifugal-pump", ScadaThemeRegistry.Isa101)),
            "Centrifugal Pump",
            customId: "pump-vec",
            category: "Pumps",
            autoSanitize: false,
            wrapAsWidget: false);

        var pack = new ProjectExportPack
        {
            PackId = "rtprof-openness",
            Name = "RT Prof Openness Pack",
            Target = ScadaTarget.WinCcRtProfV20,
            CustomStateMap = StateColorMapRegistry.PlcBitmaskStatusWord,
            RasterSize = 64,
            RasterScale = 1,
            Rotations = [0],
            SymbolIds = ["pump-vec"]
        };

        ScadaExportService.ExportPack(vault, pack, packOutDir, new SkiaSvgRenderer());

        string xmlPath = Path.Combine(packOutDir, "OpennessVectors", "Pumps", "pump_vec_screen.xml");
        string ps1Path = Path.Combine(packOutDir, "OpennessVectors", "Pumps", "pump_vec_import_tia.ps1");
        string cmdPath = Path.Combine(packOutDir, "OpennessVectors", "Pumps", "pump_vec_import_tia.cmd");
        Assert.True(File.Exists(xmlPath));
        Assert.True(File.Exists(ps1Path));
        Assert.True(File.Exists(cmdPath));
        Assert.Contains("Hmi.Dynamic.RangeAppearanceAnimation", File.ReadAllText(xmlPath), StringComparison.Ordinal);

        // CLI generate --format tia-openness
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        string cliXml = Path.Combine(_tempRoot, "cli_pump_screen.xml");
        int exit = CliApplication.Run(
            ["generate", "centrifugal-pump", "--format", "tia-openness", "--state-map", "bitmask", "--tag", "PumpStatus", "--out", cliXml],
            stdout,
            stderr);
        Assert.Equal(0, exit);
        Assert.True(File.Exists(cliXml));
        string cliContent = File.ReadAllText(cliXml);
        Assert.Contains("<Name>PumpStatus</Name>", cliContent, StringComparison.Ordinal);
        Assert.Contains("<FlashingType>Medium</FlashingType>", cliContent, StringComparison.Ordinal);
    }
}

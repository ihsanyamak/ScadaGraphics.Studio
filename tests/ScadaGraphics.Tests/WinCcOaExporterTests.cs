using System.Xml.Linq;
using ACadSharp.IO;
using ScadaGraphics.Cad;
using ScadaGraphics.Cli;
using ScadaGraphics.Core.Catalog;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Export.WinCcOa;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class WinCcOaExporterTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ScadaWinCcOaTests_{Guid.NewGuid():N}");

    public WinCcOaExporterTests()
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
            // Ignore cleanup races
        }
    }

    [Fact]
    public void WinCcOaPanelExporter_EmitsAll5NativeEditableShapes_NoRasterImages_AndValidCtrlScripts()
    {
        const string richSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 160" width="200" height="160">
              <g id="layer-housing">
                <rect id="main-box" x="10" y="10" width="80" height="60" rx="4" fill="#98A2AD" stroke="#2B323A" stroke-width="2" />
                <circle id="rotor" cx="145" cy="40" r="25" fill="#F1F4F8" stroke="#2B323A" stroke-width="2" />
              </g>
              <g id="layer-piping">
                <line id="inlet" x1="10" y1="110" x2="90" y2="110" stroke="#2B323A" stroke-width="3" />
                <polygon id="hopper" points="110,90 180,90 160,145 130,145" fill="#526B82" stroke="#2B323A" stroke-width="2" />
                <path id="curve" d="M 10 135 Q 50 115 90 135" fill="none" stroke="#D92B2B" stroke-width="2" />
              </g>
              <text id="tag-lbl" x="100" y="152" font-family="Arial" font-size="12" font-weight="bold" text-anchor="middle" fill="#1D242B">P-101</text>
            </svg>
            """;

        WinCcOaPanelExportResult oa = WinCcOaPanelExporter.ExportPanel(richSvg, "PumpPanel", ScadaThemeRegistry.Isa101);

        Assert.Equal(200, oa.Width);
        Assert.Equal(160, oa.Height);
        Assert.True(oa.Shapes.Count >= 6);

        XDocument xdoc = XDocument.Parse(oa.PanelXml);
        XElement panel = xdoc.Root!;
        Assert.Equal("panel", panel.Name.LocalName);

        var shapes = panel.Element("shapes")!.Elements("shape").ToList();
        var shapeTypes = shapes.Select(s => s.Attribute("shapeType")?.Value).ToHashSet();

        // Must emit genuine native editable WinCC OA shapes, NOT raster images!
        Assert.Contains("RECTANGLE", shapeTypes);
        Assert.Contains("ELLIPSE", shapeTypes);
        Assert.Contains("POLYGON", shapeTypes);
        Assert.Contains("LINE", shapeTypes);
        Assert.Contains("PRIMITIVE_TEXT", shapeTypes);
        Assert.DoesNotContain("IMAGE", shapeTypes);
        Assert.DoesNotContain("<image", oa.PanelXml, StringComparison.OrdinalIgnoreCase);

        // Every shape must expose ForeColor, BackColor, FillType, LineType, serialId
        foreach (XElement shape in shapes)
        {
            var propNames = shape.Element("properties")!.Elements("prop").Select(p => p.Attribute("name")?.Value).ToHashSet();
            Assert.Contains("serialId", propNames);
            Assert.Contains("ForeColor", propNames);
            Assert.Contains("BackColor", propNames);
            Assert.Contains("FillType", propNames);
            Assert.Contains("LineType", propNames);
        }

        // CAD/SVG layers mapped to WinCC OA <layers>
        var layerNames = panel.Element("layers")!.Elements("layer")
            .Select(l => l.Elements("prop").First(p => p.Attribute("name")?.Value == "Name").Value)
            .ToList();
        Assert.Contains("housing", layerNames);
        Assert.Contains("piping", layerNames);

        // Panel Initialize event & standalone .ctl script must use dpConnect + setValue + backCol/foreCol on actual shapes
        Assert.Contains("dpConnect", oa.PanelXml);
        Assert.Contains("backCol", oa.PanelXml);
        Assert.Contains("foreCol", oa.PanelXml);
        Assert.Contains("main_box", oa.PanelXml);

        Assert.Contains("dpConnect", oa.CtrlScript);
        Assert.Contains("setValue", oa.CtrlScript);
        Assert.Contains("\"backCol\"", oa.CtrlScript);
        Assert.Contains("\"foreCol\"", oa.CtrlScript);
        Assert.Contains("main_box", oa.CtrlScript);
        Assert.Contains("rotor", oa.CtrlScript);
    }

    [Fact]
    public void WinCcOaExportPack_GeneratesPanelsCtrlScriptsSemanticSvgAndGuide()
    {
        string vaultDir = Path.Combine(_tempRoot, "oa_vault");
        SymbolVault vault = SymbolVaultService.InitializeVault(vaultDir, "WinCC OA Vault", seedBuiltinCatalog: true);

        var pack = new ProjectExportPack
        {
            PackId = "oa-pack",
            Name = "WinCC OA Plant Pack",
            Target = ScadaTarget.WinCcOa,
            ThemeId = "classic-wincc",
            SymbolIds = ["silo-conical", "centrifugal-pump", "electric-motor"]
        };

        string outDir = Path.Combine(_tempRoot, "oa_out");
        ScadaExportReport report = ScadaExportService.ExportPack(vault, pack, outDir, new SkiaSvgRenderer());

        Assert.Equal(ScadaTarget.WinCcOa, report.Target);
        Assert.Equal(3, report.SymbolCount);
        Assert.Empty(report.Warnings);

        string pumpXmlPath = Path.Combine(outDir, "panels", "objects", "FluidMechanical", "centrifugal-pump.xml");
        string pumpCtlPath = Path.Combine(outDir, "scripts", "libs", "FluidMechanical", "centrifugal-pump_dpConnect.ctl");
        string pumpSvgPath = Path.Combine(outDir, "pictures", "svg", "FluidMechanical", "centrifugal-pump.svg");
        string readmePath = Path.Combine(outDir, "README-wincc-oa.md");

        Assert.True(File.Exists(pumpXmlPath));
        Assert.True(File.Exists(pumpCtlPath));
        Assert.True(File.Exists(pumpSvgPath));
        Assert.True(File.Exists(readmePath));

        string pumpXml = File.ReadAllText(pumpXmlPath);
        XDocument xdoc = XDocument.Parse(pumpXml);
        Assert.True(xdoc.Root!.Element("shapes")!.Elements("shape").Count() >= 4);
        Assert.Contains("backCol", File.ReadAllText(pumpCtlPath));
        Assert.Contains("dpConnect", File.ReadAllText(pumpCtlPath));
    }

    [Fact]
    public void WinCcOaExporter_ConvertsImportedAutoCadDwg_IntoEditableMultiLayerPanel()
    {
        string dwgPath = Path.Combine(_tempRoot, "cad_for_oa.dwg");
        DwgWriter.Write(dwgPath, CadImporterAndOptimizerTests.CreateIndustrialTestCadDocument());

        CadImportResult cad = CadImporter.Import(dwgPath);
        WinCcOaPanelExportResult oa = WinCcOaPanelExporter.ExportPanel(cad.SvgXml, "CadPumpOA", ScadaThemeRegistry.Isa101);

        Assert.True(oa.Shapes.Count >= 5);
        XDocument xdoc = XDocument.Parse(oa.PanelXml);
        var layerNames = xdoc.Root!.Element("layers")!.Elements("layer")
            .Select(l => l.Elements("prop").First(p => p.Attribute("name")?.Value == "Name").Value)
            .ToList();
        Assert.Contains("equip_body", layerNames);
        Assert.Contains("piping", layerNames);
    }

    [Fact]
    public void CliApplication_EndToEnd_V11_CadImport_Bind_GenerateWinCcOa_AndBuildWinCcOa()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        // Create temporary DWG & DXF fixtures programmatically
        string dwgPath = Path.Combine(_tempRoot, "cli_pump.dwg");
        string dxfPath = Path.Combine(_tempRoot, "cli_pump.dxf");
        var cadDoc = CadImporterAndOptimizerTests.CreateIndustrialTestCadDocument();
        DwgWriter.Write(dwgPath, cadDoc);
        DxfWriter.Write(dxfPath, cadDoc, binary: false);

        // 1. cad-import --inspect
        Assert.Equal(0, CliApplication.Run(["cad-import", dwgPath, "--inspect"], stdout, stderr));
        Assert.Contains("EQUIP_BODY", stdout.ToString());
        Assert.Contains("VALVE_BLOCK", stdout.ToString());

        // 2. cad-import .dwg -> optimized + bound .svghmi widget
        string cadWidgetOut = Path.Combine(_tempRoot, "cad_pump.svghmi");
        Assert.Equal(0, CliApplication.Run(
            ["cad-import", dwgPath, "--tolerance", "0.6", "--bind", "body-color", "--out", cadWidgetOut],
            stdout, stderr));
        Assert.True(File.Exists(cadWidgetOut));
        LintReport cadLint = SvgHmiLinter.Lint(File.ReadAllText(cadWidgetOut), requireWidgetHeader: true);
        Assert.True(cadLint.IsValid, string.Join("; ", cadLint.Diagnostics.Select(d => d.Message)));
        Assert.Contains("BodyColor", File.ReadAllText(cadWidgetOut));

        // 3. cad-import .dxf -> direct WinCC OA native .xml panel + .ctl
        string cadOaOut = Path.Combine(_tempRoot, "cad_panel.xml");
        Assert.Equal(0, CliApplication.Run(["cad-import", dxfPath, "--out", cadOaOut], stdout, stderr));
        Assert.True(File.Exists(cadOaOut));
        Assert.True(File.Exists(Path.Combine(_tempRoot, "cad_panel_dpConnect.ctl")));
        Assert.Contains("shapeType=", File.ReadAllText(cadOaOut));

        // 4. bind standalone SVG -> State 0..5 + ISA badges
        string plainSvg = Path.Combine(_tempRoot, "plain.svg");
        string boundSvgHmi = Path.Combine(_tempRoot, "bound_state.svghmi");
        File.WriteAllText(plainSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 100\"><g id=\"layer-body\"><rect x=\"10\" y=\"10\" width=\"80\" height=\"80\" fill=\"#446688\"/></g></svg>");
        Assert.Equal(0, CliApplication.Run(["bind", plainSvg, "--inspect"], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["bind", plainSvg, "--mode", "state-fill", "--target", "layer:layer-body", "--badges", "--out", boundSvgHmi], stdout, stderr));
        Assert.True(SvgHmiLinter.Lint(File.ReadAllText(boundSvgHmi), requireWidgetHeader: true).IsValid);
        Assert.Contains("isa-status-badges", File.ReadAllText(boundSvgHmi));

        // 5. generate --format wincc-oa
        string genOaOut = Path.Combine(_tempRoot, "silo_panel.xml");
        Assert.Equal(0, CliApplication.Run(["generate", "silo-conical", "--format", "wincc-oa", "--out", genOaOut], stdout, stderr));
        Assert.True(File.Exists(genOaOut));
        Assert.True(File.Exists(Path.Combine(_tempRoot, "silo_panel_dpConnect.ctl")));

        // 6. vault init + vault import .dxf + build --target wincc-oa
        string vDir = Path.Combine(_tempRoot, "cli_oa_vault");
        string bOut = Path.Combine(_tempRoot, "cli_oa_dist");
        Assert.Equal(0, CliApplication.Run(["vault", "init", "--no-seed", vDir], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["vault", "import", vDir, dxfPath, "--id", "cad-valve"], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["build", vDir, "--target", "wincc-oa", "--out", bOut], stdout, stderr));
        Assert.True(File.Exists(Path.Combine(bOut, "panels", "objects", "CAD", "cad-valve.xml")));
        Assert.True(File.Exists(Path.Combine(bOut, "scripts", "libs", "CAD", "cad-valve_dpConnect.ctl")));
        Assert.True(File.Exists(Path.Combine(bOut, "README-wincc-oa.md")));
    }

    [Fact]
    public void WinCcOaExporter_HandlesEmptySvgAndCdataSpecialCharsSafely()
    {
        WinCcOaPanelExportResult oa = WinCcOaPanelExporter.ExportPanel(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\" />",
            "Bad]]>Panel\nName");

        Assert.Empty(oa.Shapes);
        XDocument parsed = XDocument.Parse(oa.PanelXml);
        Assert.Equal("panel", parsed.Root!.Name.LocalName);
    }

    [Fact]
    public void WinCcOaPanelExporter_InlinesCssStyles_UsesSafeScopeLibAndGetDollarValue_AndPassesShapePrefixInCtrl()
    {
        const string cssSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
              <style>.st0 { fill: #22C55E; stroke: #112233; stroke-width: 2; stroke-linecap: square; }</style>
              <rect id="box" class="st0" x="10" y="10" width="80" height="80" />
            </svg>
            """;

        WinCcOaPanelExportResult oa = WinCcOaPanelExporter.ExportPanel(cssSvg, "CssPanel", ScadaThemeRegistry.Isa101);
        Assert.Single(oa.Shapes);
        Assert.Equal("{34,197,94}", oa.Shapes[0].InitialBackColor);
        Assert.Equal("{17,34,51}", oa.Shapes[0].InitialForeColor);

        XDocument xdoc = XDocument.Parse(oa.PanelXml);
        var scripts = xdoc.Root!.Element("events")!.Elements("script").ToList();
        XElement scopeLib = Assert.Single(scripts, s => s.Attribute("name")?.Value == "ScopeLib");
        XElement initScript = Assert.Single(scripts, s => s.Attribute("name")?.Value == "Initialize");

        // Initialize MUST use getDollarValue("$...") instead of raw macro-substituted $backCol != ""
        Assert.Contains("isDollarDefined(\"$backCol\")", initScript.Value);
        Assert.Contains("getDollarValue(\"$backCol\")", initScript.Value);
        Assert.Contains("getDollarValue(\"$dpState\")", initScript.Value);
        Assert.DoesNotContain("&& $backCol", initScript.Value);
        Assert.DoesNotContain("&& $dpState", initScript.Value);

        // ScopeLib defines reusable callbacks & CapProjecting is used for SVG square linecap
        Assert.Contains("void applyBackColor", scopeLib.Value);
        Assert.Contains("void cb_updateState", scopeLib.Value);
        Assert.Contains("CapProjecting", oa.PanelXml);
        Assert.DoesNotContain("CapSquare", oa.PanelXml);

        // Standalone .ctl passes shapePrefix through dpConnectUserData
        Assert.Contains("dpConnectUserData", oa.CtrlScript);
        Assert.Contains("anytype shapePrefix", oa.CtrlScript);
        Assert.Contains("(string)shapePrefix", oa.CtrlScript);

        // CLI: bind directly on .dwg + cad-import --param/--color + generate --format wincc-oa to stdout
        string dwgPath = Path.Combine(_tempRoot, "direct_bind.dwg");
        DwgWriter.Write(dwgPath, CadImporterAndOptimizerTests.CreateIndustrialTestCadDocument());
        string boundFromDwg = Path.Combine(_tempRoot, "bound_from_dwg.svghmi");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        Assert.Equal(0, CliApplication.Run(
            ["bind", dwgPath, "--mode", "body-color", "--param", "PumpBodyColor", "--color", "#10B981", "--out", boundFromDwg],
            stdout, stderr));
        string boundXml = File.ReadAllText(boundFromDwg);
        Assert.Contains("name=\"PumpBodyColor\"", boundXml);
        Assert.Contains("0xFF10B981", boundXml);
        Assert.Equal(0, SvgHmiLinter.Lint(boundXml, requireWidgetHeader: true).ErrorCount);

        string cadCustomOut = Path.Combine(_tempRoot, "cad_custom_param.svghmi");
        Assert.Equal(0, CliApplication.Run(
            ["cad-import", dwgPath, "--bind", "body-color", "--param", "ShellColor", "--color", "#3B82F6", "--out", cadCustomOut],
            stdout, stderr));
        string cadCustomXml = File.ReadAllText(cadCustomOut);
        Assert.Contains("name=\"ShellColor\"", cadCustomXml);
        Assert.Contains("0xFF3B82F6", cadCustomXml);

        var oaStdout = new StringWriter();
        Assert.Equal(0, CliApplication.Run(["generate", "silo-conical", "--format", "wincc-oa"], oaStdout, stderr));
        Assert.Contains("<panel version=\"14\">", oaStdout.ToString());
    }

    [Fact]
    public void WinCcOaV12_Et200SpCatalogSymbols_InteractiveClickedCtrl_AndCompanionDpl_WorkEndToEnd()
    {
        Assert.True(SymbolCatalog.All.Count >= 46);
        string[] etIds = ["et200sp-di-indicator", "et200sp-dq-command", "et200sp-ai-trend-box", "et200sp-rio-module"];

        foreach (string id in etIds)
        {
            var doc = SymbolCatalog.Generate(id, ScadaThemeRegistry.Isa101, "RIO-01");
            string svghmi = SvgHmiCompiler.CompileWidget(doc);
            Assert.True(SvgHmiLinter.Lint(svghmi, requireWidgetHeader: true).IsValid, $"{id} failed svghmi lint");

            var oa = WinCcOaPanelExporter.ExportPanel(svghmi, doc.DisplayName, ScadaThemeRegistry.Isa101);
            Assert.NotEmpty(oa.Shapes);
            Assert.DoesNotContain(oa.Shapes, s => s.Name.StartsWith("HIT_AREA", StringComparison.OrdinalIgnoreCase));

            var panelDoc = XDocument.Parse(oa.PanelXml);
            var hitShape = panelDoc.Root!.Element("shapes")!.Elements("shape")
                .FirstOrDefault(s => s.Attribute("Name")?.Value == "HIT_AREA");
            Assert.NotNull(hitShape);
            Assert.Equal("RECTANGLE", hitShape!.Attribute("shapeType")?.Value);
            Assert.NotNull(hitShape.Element("events")?.Elements("script").FirstOrDefault(sc => sc.Attribute("name")?.Value == "Clicked"));

            Assert.Contains("name=\"Clicked\"", oa.PanelXml);
            Assert.Contains("ChildPanelOnCentral", oa.PanelXml);
            Assert.Contains("dpElementType(cmdDpe) != DPEL_BOOL", oa.PanelXml);
            Assert.Contains("dpSet(cmdDpe, !cur);", oa.PanelXml);
            Assert.Contains("getDollarValue(\"$dpCmd\")", oa.PanelXml);
            Assert.Contains("getDollarValue(\"$faceplate\")", oa.PanelXml);
            Assert.Contains("$trendPanel", oa.PanelXml);
            Assert.Contains("V 4", oa.CompanionDpl);
            Assert.Contains("\tState\t21#2", oa.CompanionDpl);
            Assert.Contains("\tCmd\t23#3", oa.CompanionDpl);
        }
    }
}

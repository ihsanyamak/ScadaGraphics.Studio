using ScadaGraphics.Cli;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class StateColorMapTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ScadaStateMapTests_{Guid.NewGuid():N}");

    public StateColorMapTests()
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
    public void PlcBitmaskStatusWord_Defines8States_5DistinctColors_AndExactWinCcColorRefBgr()
    {
        StateColorMap map = StateColorMapRegistry.PlcBitmaskStatusWord;

        Assert.False(map.IsStandardSequential);
        Assert.Equal("Status", map.ParameterName);
        Assert.Equal(8, map.Rules.Count);
        Assert.Equal([0, 1, 4, 5, 16, 17, 20, 21], map.Rules.Select(r => r.Value).ToArray());

        var groups = map.GetDistinctColorGroups();
        Assert.Equal(5, groups.Count);
        Assert.Equal(
            ["#C0C0C0", "#00FF00", "#FF0000", "#3366FF", "#008000"],
            groups.Select(g => g.ColorHex).ToArray());

        Assert.Equal(12632256, map.FindRule(0)!.WinCcColorRefBgr);
        Assert.Equal(65280, map.FindRule(1)!.WinCcColorRefBgr);
        Assert.Equal(255, map.FindRule(4)!.WinCcColorRefBgr);
        Assert.True(map.FindRule(4)!.Flashes);
        Assert.Equal(12632256, map.FindRule(4)!.WinCcFlashAltColorRefBgr);
        Assert.Equal(16737843, map.FindRule(16)!.WinCcColorRefBgr);
        Assert.Equal(32768, map.FindRule(17)!.WinCcColorRefBgr);
        Assert.True(map.FindRule(21)!.Flashes);
        Assert.Equal(255, map.FindRule(21)!.WinCcFlashAltColorRefBgr);
    }

    [Fact]
    public void StateColorMap_JsonRoundTrip_PreservesRulesAndFlashMetadata()
    {
        string path = Path.Combine(_tempRoot, "custom-state-map.json");
        StateColorMapRegistry.PlcBitmaskStatusWord.SaveToFile(path);

        StateColorMap reloaded = StateColorMap.LoadFromFile(path);
        Assert.Equal(StateColorMapRegistry.BitmaskStatusId, reloaded.Id);
        Assert.Equal("Status", reloaded.ParameterName);
        Assert.Equal(8, reloaded.Rules.Count);
        Assert.Equal("#3366FF", reloaded.FindRule(16)!.NormalizedFillHex);
        Assert.Equal("#FF0000", reloaded.FindRule(21)!.FlashAltColorHex);

        StateColorMap resolvedFromPath = StateColorMapRegistry.Resolve(path);
        Assert.Equal(8, resolvedFromPath.Rules.Count);
    }

    [Fact]
    public void SvgDynamicBinder_CustomBitmaskStateMap_PassesXsdLint_AndEvaluatesAll8StatusValues()
    {
        const string sampleSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100" width="100" height="100">
              <g id="layer-body-silhouette">
                <rect id="body" x="10" y="10" width="80" height="80" fill="#B8C2CC" stroke="#1E252D" stroke-width="2" />
              </g>
            </svg>
            """;

        DynamicBindResult res = SvgDynamicBinder.ApplyBinding(sampleSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.StateColorFill,
            TargetKind = BindTargetKind.LayerOrGroup,
            TargetSelector = "layer-body-silhouette",
            CustomStateMap = StateColorMapRegistry.PlcBitmaskStatusWord,
            AddIsaStatusBadges = true,
            WidgetName = "BitmaskEquipment"
        });

        Assert.Equal(1, res.BoundElementCount);
        Assert.True(res.LintReport.IsValid, string.Join(" | ", res.LintReport.Diagnostics.Select(d => d.Message)));
        Assert.Contains("Status", res.ParametersAdded);

        foreach (StateColorRule rule in StateColorMapRegistry.PlcBitmaskStatusWord.Rules)
        {
            string evaluated = RtpuSvgSimulator.EvaluateToStandardSvg(
                res.BoundXml,
                new Dictionary<string, RtpuValue> { ["Status"] = RtpuValue.FromNumber(rule.Value) });

            string expectedRgba = HmiColor.Parse(rule.NormalizedFillHex).ToCssRgba();
            Assert.Contains($"fill=\"{expectedRgba}\"", evaluated, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ExportService_WinCcRtProfV20_WithBitmaskStateMap_DeduplicatesTo5UniqueGraphicsAnd8MappingRows()
    {
        string vaultDir = Path.Combine(_tempRoot, "vault_bitmask");
        SymbolVault vault = SymbolVaultService.InitializeVault(vaultDir, "Bitmask Test Vault", seedBuiltinCatalog: false);

        // Bind a CAD-like shape with 1-Click BodyColor (no ParamProps.Rotation, no ParamProps.Status)
        const string cadSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 80" width="120" height="80">
              <g id="layer-body-silhouette">
                <rect x="8" y="8" width="104" height="64" fill="#9AA5B1" stroke="#111827" stroke-width="2" />
              </g>
            </svg>
            """;

        DynamicBindResult bodyBound = SvgDynamicBinder.ApplyBinding(cadSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectBodyColor,
            TargetKind = BindTargetKind.LayerOrGroup,
            TargetSelector = "layer-body-silhouette",
            WidgetName = "RollerMill"
        });

        var (entry, _) = SymbolVaultService.ImportXmlContent(
            vault, bodyBound.BoundXml, "RollerMill", customId: "roller-mill", category: "CAD", autoSanitize: false, wrapAsWidget: true);

        var pack = new ProjectExportPack
        {
            PackId = "bitmask-pack",
            Name = "Bitmask Faceplate Pack",
            Target = ScadaTarget.WinCcRtProfV20,
            ThemeId = "isa101",
            Rotations = [0, 90, 180, 270],
            RasterSize = 64,
            CustomStateMap = StateColorMapRegistry.PlcBitmaskStatusWord,
            SymbolIds = [entry.Id]
        };

        string outDir = Path.Combine(_tempRoot, "out_bitmask");
        ScadaExportReport report = ScadaExportService.ExportPack(vault, pack, outDir, new SkiaSvgRenderer());

        // Dynamic widget + state-map.json + graphic-lists.{csv,json,md}
        Assert.True(File.Exists(Path.Combine(outDir, "DynamicWidgets", "CAD", "roller-mill.svghmi")));
        Assert.True(File.Exists(Path.Combine(outDir, "state-map.json")));

        string fpDir = Path.Combine(outDir, "FaceplateGraphics", "CAD", "roller-mill");
        string[] svgs = Directory.GetFiles(fpDir, "*.svg");
        string[] emfs = Directory.GetFiles(fpDir, "*.emf");
        string[] pngs = Directory.GetFiles(fpDir, "*.png");

        // Exactly 5 unique color assets (NOT 8 duplicate colors, NOT 32 redundant rotations!)
        Assert.Equal(5, svgs.Length);
        Assert.Equal(5, emfs.Length);
        Assert.Equal(5, pngs.Length);

        // Verify all 5 distinct fill colors are actually present in the emitted SVGs
        string allSvgContent = string.Join("\n", svgs.Select(File.ReadAllText));
        Assert.Contains("rgba(192,192,192,1)", allSvgContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rgba(0,255,0,1)", allSvgContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rgba(255,0,0,1)", allSvgContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rgba(51,102,255,1)", allSvgContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rgba(0,128,0,1)", allSvgContent, StringComparison.OrdinalIgnoreCase);

        // Verify graphic-lists.csv has header + all 8 bitmask status values with WinCC BGR integers
        string[] csvLines = File.ReadAllLines(Path.Combine(outDir, "graphic-lists.csv"));
        Assert.Equal(9, csvLines.Length);
        string csvText = string.Join("\n", csvLines);
        Assert.Contains(",16,Manual Stopped,0,#3366FF,16737843,", csvText);
        Assert.Contains(",21,Manual Run + Fault,0,#008000,32768,#FF0000,", csvText);
    }

    [Fact]
    public void CliApplication_BindAndBuild_SupportsStateMapBitmaskFlag()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        string srcSvg = Path.Combine(_tempRoot, "equip.svg");
        string boundWidget = Path.Combine(_tempRoot, "equip.svghmi");
        File.WriteAllText(srcSvg, """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
              <rect x="8" y="8" width="48" height="48" fill="#B8C2CC" stroke="#1E252D" stroke-width="2" />
            </svg>
            """);

        int bindExit = CliApplication.Run(["bind", srcSvg, "--state-map", "bitmask", "--out", boundWidget], stdout, stderr);
        Assert.Equal(0, bindExit);
        Assert.True(File.Exists(boundWidget));
        string xml = File.ReadAllText(boundWidget);
        Assert.Contains("name=\"Status\"", xml);
        Assert.Contains("eq(ParamProps.Status, 16)", xml);

        string vDir = Path.Combine(_tempRoot, "cli_vault_bm");
        string outDir = Path.Combine(_tempRoot, "cli_out_bm");
        Assert.Equal(0, CliApplication.Run(["vault", "init", vDir, "--no-seed"], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["vault", "import", vDir, boundWidget, "--id", "equip-bm", "--no-sanitize"], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["build", vDir, "--target", "wincc-rtprof", "--state-map", "bitmask", "--out", outDir], stdout, stderr));

        Assert.True(File.Exists(Path.Combine(outDir, "state-map.json")));
        string[] csvLines = File.ReadAllLines(Path.Combine(outDir, "graphic-lists.csv"));
        Assert.Equal(9, csvLines.Length);
    }
}

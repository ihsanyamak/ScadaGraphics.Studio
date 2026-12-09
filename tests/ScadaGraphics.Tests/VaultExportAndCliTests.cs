using ScadaGraphics.Cli;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class VaultExportAndCliTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ScadaGraphicsTests_{Guid.NewGuid():N}");

    public VaultExportAndCliTests()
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
    public void Vault_InitializeReloadSearchCloneImportAndDelete_RoundTripsCleanly()
    {
        string vaultDir = Path.Combine(_tempRoot, "vault");
        SymbolVault created = SymbolVaultService.InitializeVault(vaultDir, "Test Plant Vault", seedBuiltinCatalog: true);

        Assert.True(File.Exists(Path.Combine(vaultDir, "vault.json")));
        Assert.True(created.Symbols.Count >= 40);
        Assert.Single(created.Packs);

        // Reload from disk
        SymbolVault reopened = SymbolVaultService.OpenVault(vaultDir);
        Assert.Equal(created.Symbols.Count, reopened.Symbols.Count);
        Assert.Equal("Test Plant Vault", reopened.Index.Name);

        // Search by category & full-text query
        var bulk = SymbolVaultService.Search(reopened, query: "silo", category: "BulkProcess");
        Assert.True(bulk.Count >= 2);
        Assert.All(bulk, s => Assert.Equal("BulkProcess", s.Category));

        // Clone variant with parameter override
        VaultSymbolEntry variant = SymbolVaultService.CloneVariant(
            reopened, "silo-conical", "silo-cement-01", "Cement Silo 01",
            new Dictionary<string, string> { ["Label"] = "S-01" }, ["cement"]);
        Assert.Equal("silo-conical", variant.VariantOf);
        Assert.Contains("cement", variant.Tags);

        // Import messy external SVG and confirm auto-sanitizer cleans it
        string extSvgPath = Path.Combine(_tempRoot, "external_valve.svg");
        File.WriteAllText(extSvgPath, """
            <svg xmlns="http://www.w3.org/2000/svg" width="64" height="64">
              <style>.v { fill: #3377AA; }</style>
              <script>bad()</script>
              <rect class="v" x="8" y="8" width="48" height="48" />
            </svg>
            """);

        var (imported, sanitizeRes) = SymbolVaultService.ImportExternalFile(reopened, extSvgPath, category: "Imported", autoSanitize: true, wrapAsWidget: true);
        Assert.NotNull(sanitizeRes);
        Assert.True(sanitizeRes!.RemainingDiagnostics.IsValid);
        Assert.Equal(VaultSymbolSourceKind.ImportedSvgHmi, imported.SourceKind);

        // Delete variant and verify disk cleanup
        Assert.True(SymbolVaultService.DeleteSymbol(reopened, "silo-cement-01"));
        Assert.False(Directory.Exists(Path.Combine(vaultDir, "symbols", "silo-cement-01")));
    }

    [Theory]
    [InlineData(ScadaTarget.WinCcUnified)]
    [InlineData(ScadaTarget.WinCcRtProfV20)]
    [InlineData(ScadaTarget.WinCcRtProfLegacy)]
    [InlineData(ScadaTarget.WinCcClassic)]
    [InlineData(ScadaTarget.CitectClassic)]
    [InlineData(ScadaTarget.IgnitionWeb)]
    public void ExportService_ProducesValidTargetArtifacts_ForAll6ScadaTargets(ScadaTarget target)
    {
        string vaultDir = Path.Combine(_tempRoot, $"vault_{target}");
        SymbolVault vault = SymbolVaultService.InitializeVault(vaultDir, "Export Test", seedBuiltinCatalog: true);

        var pack = new ProjectExportPack
        {
            PackId = $"pack-{target}",
            Name = $"Test {target}",
            Target = target,
            ThemeId = "isa101",
            States = [EquipmentState.Stopped, EquipmentState.Running, EquipmentState.Fault],
            Rotations = [0, 90],
            RasterSize = 64,
            RasterScale = 1,
            CitectBmpMode = CitectBmpMode.ChromaKeyNonAa,
            SymbolIds = ["silo-conical", "centrifugal-pump"]
        };

        string outDir = Path.Combine(_tempRoot, $"out_{target}");
        var renderer = new SkiaSvgRenderer();
        ScadaExportReport report = ScadaExportService.ExportPack(vault, pack, outDir, renderer);

        Assert.Equal(2, report.SymbolCount);
        Assert.True(report.FilesWritten.Count > 0);
        Assert.True(File.Exists(Path.Combine(outDir, "manifest.json")));

        switch (target)
        {
            case ScadaTarget.WinCcUnified:
                Assert.True(File.Exists(Path.Combine(outDir, "UserFiles", "SvgControls", "BulkProcess", "silo-conical.svghmi")));
                Assert.True(File.Exists(Path.Combine(outDir, "Previews", "BulkProcess", "silo-conical.png")));
                break;

            case ScadaTarget.WinCcRtProfV20:
                Assert.True(File.Exists(Path.Combine(outDir, "DynamicWidgets", "BulkProcess", "silo-conical.svghmi")));
                Assert.True(File.Exists(Path.Combine(outDir, "graphic-lists.csv")));
                Assert.True(File.Exists(Path.Combine(outDir, "graphic-lists.json")));
                Assert.True(File.Exists(Path.Combine(outDir, "graphic-lists.md")));
                break;

            case ScadaTarget.WinCcRtProfLegacy:
                Assert.True(File.Exists(Path.Combine(outDir, "graphic-lists.csv")));
                Assert.Contains(report.FilesWritten, f => f.EndsWith(".emf"));
                Assert.Contains(report.FilesWritten, f => f.EndsWith(".png"));
                break;

            case ScadaTarget.WinCcClassic:
                Assert.True(File.Exists(Path.Combine(outDir, "GraCS", "SVGLibrary", "BulkProcess", "silo-conical.svghmi")));
                Assert.Contains(report.FilesWritten, f => f.StartsWith("GraCS/Symbols/") && f.EndsWith(".emf"));
                break;

            case ScadaTarget.CitectClassic:
                Assert.True(File.Exists(Path.Combine(outDir, "import-citect.vbs")));
                Assert.Contains(report.FilesWritten, f => f.EndsWith(".bmp"));
                string firstEmf = report.FilesWritten.First(f => f.EndsWith(".emf"));
                Assert.True(EmfValidator.Validate(File.ReadAllBytes(Path.Combine(outDir, firstEmf))).IsValid);
                break;

            case ScadaTarget.IgnitionWeb:
                Assert.True(File.Exists(Path.Combine(outDir, "svg", "BulkProcess", "silo-conical.svg")));
                break;
        }
    }

    [Fact]
    public void CliApplication_EndToEnd_ListGenerateLintFixVaultAndBuild()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        // 1. list
        Assert.Equal(0, CliApplication.Run(["list"], stdout, stderr));
        Assert.Contains("silo-conical", stdout.ToString());

        // 2. generate .svghmi, .emf, .png, .bmp
        string genWidget = Path.Combine(_tempRoot, "pump.svghmi");
        string genEmf = Path.Combine(_tempRoot, "pump.emf");
        string genBmp = Path.Combine(_tempRoot, "pump.bmp");
        Assert.Equal(0, CliApplication.Run(["generate", "centrifugal-pump", "--theme", "classic-wincc", "--out", genWidget], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["generate", "centrifugal-pump", "--state", "1", "--rotation", "90", "--out", genEmf], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["generate", "centrifugal-pump", "--state", "2", "--format", "bmp-chroma", "--size", "64", "--out", genBmp], stdout, stderr));
        Assert.True(File.Exists(genWidget));
        Assert.True(EmfValidator.Validate(File.ReadAllBytes(genEmf)).IsValid);
        Assert.True(File.Exists(genBmp));

        // 3. lint clean widget -> exit 0
        Assert.Equal(0, CliApplication.Run(["lint", genWidget], stdout, stderr));

        // 4. lint broken svg -> exit 1, then lint --fix -> exit 0
        string badSvg = Path.Combine(_tempRoot, "bad.svg");
        string fixedWidget = Path.Combine(_tempRoot, "fixed.svghmi");
        File.WriteAllText(badSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\"><style>.a{fill:red}</style><rect class=\"a\" width=\"50\" height=\"50\"/></svg>");
        Assert.Equal(1, CliApplication.Run(["lint", badSvg], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["lint", badSvg, "--widget", "--fix", "--out", fixedWidget], stdout, stderr));
        Assert.True(SvgHmiLinter.Lint(File.ReadAllText(fixedWidget), requireWidgetHeader: true).IsValid);

        // 5. vault init + import + build
        string vDir = Path.Combine(_tempRoot, "cli_vault");
        string bOut = Path.Combine(_tempRoot, "cli_out");
        Assert.Equal(0, CliApplication.Run(["vault", "init", vDir, "--name", "CLI Vault"], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["vault", "import", vDir, badSvg, "--id", "custom-rect", "--widget"], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["build", vDir, "--pack", "plant-standard", "--target", "wincc-unified", "--out", bOut], stdout, stderr));
        Assert.True(File.Exists(Path.Combine(bOut, "manifest.json")));
    }

    [Fact]
    public void Vault_CloneVariant_WorksForImportedSymbols_WithoutFileNotFound()
    {
        string vaultDir = Path.Combine(_tempRoot, "vault_clone_imp");
        SymbolVault vault = SymbolVaultService.InitializeVault(vaultDir, "Clone Imported Test", seedBuiltinCatalog: false);

        string extPath = Path.Combine(_tempRoot, "custom_pump.svg");
        File.WriteAllText(extPath, """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
              <circle cx="32" cy="32" r="24" fill="#336699" stroke="#111" stroke-width="2" />
            </svg>
            """);

        var (imported, _) = SymbolVaultService.ImportExternalFile(vault, extPath, customId: "custom-pump", wrapAsWidget: true);
        VaultSymbolEntry variant = SymbolVaultService.CloneVariant(
            vault, imported.Id, "custom-pump-v2", "Custom Pump Variant",
            new Dictionary<string, string> { ["Rotation"] = "90" }, ["variant"]);

        Assert.Equal("custom-pump-v2", variant.Id);
        Assert.Equal(imported.Id, variant.VariantOf);
        string clonedPath = SymbolVaultService.GetSymbolSourcePath(vault, variant);
        Assert.True(File.Exists(clonedPath));
        string clonedXml = File.ReadAllText(clonedPath);
        Assert.Contains("displayName=\"Custom Pump Variant\"", clonedXml);
        Assert.Contains("default=\"90\"", clonedXml);
    }

    [Fact]
    public void CliApplication_BooleanFlagsBeforePositionalArgs_WorkInAnyOrder()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        string badSvg = Path.Combine(_tempRoot, "flag_order.svg");
        string fixedOut = Path.Combine(_tempRoot, "flag_order_fixed.svghmi");
        File.WriteAllText(badSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 64 64\"><style>.x{fill:#225588}</style><rect class=\"x\" width=\"64\" height=\"64\"/></svg>");

        // Boolean flags placed BEFORE positional file path must NOT swallow the positional argument
        Assert.Equal(0, CliApplication.Run(["lint", "--widget", "--fix", badSvg, "--out", fixedOut], stdout, stderr));
        Assert.True(File.Exists(fixedOut));
        Assert.Equal(0, CliApplication.Run(["lint", "--widget", fixedOut], stdout, stderr));

        string emptyVaultDir = Path.Combine(_tempRoot, "no_seed_vault");
        Assert.Equal(0, CliApplication.Run(["vault", "init", "--no-seed", emptyVaultDir], stdout, stderr));
        Assert.Equal(0, CliApplication.Run(["vault", "import", "--widget", emptyVaultDir, badSvg], stdout, stderr));
        SymbolVault reopened = SymbolVaultService.OpenVault(emptyVaultDir);
        Assert.Single(reopened.Symbols);
    }
}

using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Export.TiaPortal;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Core.Vault;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class TiaPortalDeployPlannerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ScadaGraphicsTiaTests_{Guid.NewGuid():N}");

    public TiaPortalDeployPlannerTests()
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
            // Ignore temp cleanup races
        }
    }

    [Fact]
    public void ExtractProjectDirectoryFromWindowTitle_ParsesTiaPortalTitleWithSpacesAndTrailingProjectName()
    {
        const string expectedProjectDir = @"C:\Projects\Steam Boiler And Dryer Line\Plant_HMI_02\Plant_HMI_03";
        const string title = @"Siemens  -  C:\Projects\Steam Boiler And Dryer Line\Plant_HMI_02\Plant_HMI_03\Plant_HMI_03";

        string? resolved = TiaPortalDeployPlanner.ExtractProjectDirectoryFromWindowTitle(
            title,
            dir => string.Equals(dir, expectedProjectDir, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(expectedProjectDir, resolved);
    }

    [Fact]
    public void ExtractProjectDirectoryFromWindowTitle_StripsEditorBracketsAndDirtyStar()
    {
        const string expectedDir = @"C:\Projects\Mill_01";
        string? resolved = TiaPortalDeployPlanner.ExtractProjectDirectoryFromWindowTitle(
            @"Siemens - C:\Projects\Mill_01\Mill_01 * - [Screen_Main]",
            dir => string.Equals(dir, expectedDir, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(expectedDir, resolved);
    }

    [Fact]
    public void ExtractPortalInstallRootFromExecutable_ParsesPortalVersionAndRoot()
    {
        var (root, major) = TiaPortalDeployPlanner.ExtractPortalInstallRootFromExecutable(
            @"C:\Program Files\Siemens\Automation\Portal V20\Bin\Siemens.Automation.Portal.exe");

        Assert.Equal(@"C:\Program Files\Siemens\Automation\Portal V20", root);
        Assert.Equal(20, major);
    }

    [Fact]
    public void PlanDeploy_WinCcRtProfV20_TargetsIndustryGraphicLibraryCustomWithElevation()
    {
        var running = new RunningTiaPortalInfo(
            ProcessId: 20536,
            WindowTitle: @"Siemens  -  C:\Projects\Plant\Plant",
            ExecutablePath: @"C:\Program Files\Siemens\Automation\Portal V20\Bin\Siemens.Automation.Portal.exe",
            PortalInstallRoot: @"C:\Program Files\Siemens\Automation\Portal V20",
            MajorVersion: 20,
            OpenProjectDirectory: @"C:\Projects\Plant");

        var installed = new List<TiaPortalInstallationInfo>
        {
            new(20, @"C:\Program Files\Siemens\Automation\Portal V20",
                @"C:\Program Files\Siemens\Automation\Portal V20\Data\Hmi\RTProfSvgHmiControls\IndustryGraphicLibrary")
        };

        TiaPortalDeployPlan? plan = TiaPortalDeployPlanner.PlanDeploy(
            ScadaTarget.WinCcRtProfV20,
            symbolId: "vals",
            category: "CAD",
            runningTia: running,
            installedPortals: installed,
            out string? err);

        Assert.Null(err);
        Assert.NotNull(plan);
        Assert.Equal(ScadaTarget.WinCcRtProfV20, plan!.EffectiveTarget);
        Assert.Equal("vals.svghmi", plan.SymbolFileName);
        Assert.Equal(
            @"C:\Program Files\Siemens\Automation\Portal V20\Data\Hmi\RTProfSvgHmiControls\IndustryGraphicLibrary\Custom\vals.svghmi",
            plan.TargetFilePath);
        Assert.True(plan.RequiresElevation);
        Assert.Contains("IndustryGraphicLibrary -> Custom -> vals", plan.ToolboxDisplayPath, StringComparison.Ordinal);
    }

    [Fact]
    public void PlanDeploy_WinCcUnified_TargetsOpenProjectUserFilesSvgControlsWithoutElevation()
    {
        var running = new RunningTiaPortalInfo(
            ProcessId: 1234,
            WindowTitle: @"Siemens - C:\Projects\UnifiedPlant\UnifiedPlant",
            ExecutablePath: @"C:\Program Files\Siemens\Automation\Portal V20\Bin\Siemens.Automation.Portal.exe",
            PortalInstallRoot: @"C:\Program Files\Siemens\Automation\Portal V20",
            MajorVersion: 20,
            OpenProjectDirectory: @"C:\Projects\UnifiedPlant");

        TiaPortalDeployPlan? plan = TiaPortalDeployPlanner.PlanDeploy(
            ScadaTarget.WinCcUnified,
            symbolId: "vals",
            category: "CAD",
            runningTia: running,
            installedPortals: [],
            out string? err);

        Assert.Null(err);
        Assert.NotNull(plan);
        Assert.Equal(ScadaTarget.WinCcUnified, plan!.EffectiveTarget);
        Assert.Equal(@"C:\Projects\UnifiedPlant\UserFiles\SvgControls\CAD\vals.svghmi", plan.TargetFilePath);
        Assert.False(plan.RequiresElevation);
    }

    [Fact]
    public void PlanDeploy_NonTiaSelectedTarget_FallsBackToRtProfV20WhenAvailable()
    {
        var installed = new List<TiaPortalInstallationInfo>
        {
            new(20, @"C:\Program Files\Siemens\Automation\Portal V20",
                @"C:\Program Files\Siemens\Automation\Portal V20\Data\Hmi\RTProfSvgHmiControls\IndustryGraphicLibrary")
        };

        TiaPortalDeployPlan? plan = TiaPortalDeployPlanner.PlanDeploy(
            ScadaTarget.CitectClassic,
            symbolId: "Öğütücü Vals #01",
            category: "CAD",
            runningTia: null,
            installedPortals: installed,
            out string? err);

        Assert.Null(err);
        Assert.NotNull(plan);
        Assert.Equal(ScadaTarget.WinCcRtProfV20, plan!.EffectiveTarget);
        Assert.Equal("Ogutucu_Vals_01.svghmi", plan.SymbolFileName);
    }

    [Fact]
    public void PrepareSvgHmiForTiaPortal_AutoSanitizesRawSvgIntoValidWidget()
    {
        const string rawSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="120" height="80" viewBox="0 0 120 80">
              <style>.body { fill: #8899AA; }</style>
              <rect class="body" x="10" y="10" width="100" height="60" />
            </svg>
            """;

        var (readyXml, lint, wasSanitized) = TiaPortalDeployPlanner.PrepareSvgHmiForTiaPortal(rawSvg, "vals");

        Assert.True(wasSanitized);
        Assert.True(lint.IsValid);
        Assert.Contains("type=\"widget\"", readyXml, StringComparison.Ordinal);
        Assert.Contains("displayName=\"vals\"", readyXml, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildElevatedCopyScript_UsesUtf8CodepageAndEscapesPercent()
    {
        string cmd = TiaPortalDeployPlanner.BuildElevatedCopyScript(
            @"C:\Users\Mühendis Demo\AppData\Local\Temp\100%test\vals.svghmi",
            @"C:\Program Files\Siemens\Automation\Portal V20\Data\Hmi\RTProfSvgHmiControls\IndustryGraphicLibrary\Custom\vals.svghmi",
            @"C:\Users\Mühendis Demo\AppData\Local\Temp\log.txt");

        Assert.Contains("chcp 65001", cmd, StringComparison.Ordinal);
        Assert.Contains("100%%test", cmd, StringComparison.Ordinal);
        Assert.Contains("copy /y", cmd, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportService_WinCcRtProfV20_EmitsOneClickInstallerAndGuide()
    {
        string vaultDir = Path.Combine(_tempRoot, "vault");
        string outDir = Path.Combine(_tempRoot, "out_rtprof");
        SymbolVault vault = SymbolVaultService.InitializeVault(vaultDir, "RTProf Test", seedBuiltinCatalog: true);

        var pack = new ProjectExportPack
        {
            PackId = "rtprof-test",
            Name = "RTProf V20 Pack",
            Target = ScadaTarget.WinCcRtProfV20,
            ThemeId = "isa101",
            States = [EquipmentState.Stopped, EquipmentState.Running],
            Rotations = [0],
            RasterSize = 64,
            SymbolIds = ["centrifugal-pump"]
        };

        ScadaExportReport report = ScadaExportService.ExportPack(vault, pack, outDir, new SkiaSvgRenderer());

        Assert.True(File.Exists(Path.Combine(outDir, "DynamicWidgets", "FluidMechanical", "centrifugal-pump.svghmi")));
        Assert.True(File.Exists(Path.Combine(outDir, "install-to-tia-v20-rtprof.cmd")));
        Assert.True(File.Exists(Path.Combine(outDir, "README-wincc-rtprof-v20.md")));
        string script = File.ReadAllText(Path.Combine(outDir, "install-to-tia-v20-rtprof.cmd"));
        Assert.Contains(@"RTProfSvgHmiControls\IndustryGraphicLibrary", script, StringComparison.Ordinal);
        Assert.Contains("install-to-tia-v20-rtprof.cmd", report.FilesWritten);
    }
}

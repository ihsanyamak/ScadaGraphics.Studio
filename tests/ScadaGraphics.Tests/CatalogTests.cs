using ScadaGraphics.Core.Catalog;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class CatalogTests
{
    [Fact]
    public void Catalog_ContainsAtLeast40DistinctIndustrialGenerators()
    {
        Assert.True(SymbolCatalog.All.Count >= 40, $"Expected >= 40 symbols, found {SymbolCatalog.All.Count}.");
        Assert.Equal(SymbolCatalog.All.Count, SymbolCatalog.All.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(SymbolCatalog.All, s => s.Category == SymbolCategory.BulkProcess);
        Assert.Contains(SymbolCatalog.All, s => s.Category == SymbolCategory.FluidMechanical);
        Assert.Contains(SymbolCatalog.All, s => s.Category == SymbolCategory.ThermalProcess);
        Assert.Contains(SymbolCatalog.All, s => s.Category == SymbolCategory.ElectricalPiping);
    }

    [Fact]
    public void EveryCatalogSymbol_PassesPortalV20XsdLinter_WithZeroErrors_AcrossAllBuiltInThemes()
    {
        foreach (ScadaTheme theme in ScadaThemeRegistry.BuiltInThemes)
        {
            foreach (SymbolDescriptor desc in SymbolCatalog.All)
            {
                ScadaSymbolDocument doc = SymbolCatalog.Generate(desc.Id, theme, "EQ-01");
                string svghmi = SvgHmiCompiler.CompileWidget(doc, SvgHmiDtdVersion.Svg14);
                LintReport report = SvgHmiLinter.Lint(svghmi, requireWidgetHeader: true);

                Assert.True(report.IsValid,
                    $"Symbol '{desc.Id}' (theme '{theme.Id}') failed XSD lint: " +
                    string.Join(" | ", report.Diagnostics.Where(d => d.Severity == LintSeverity.Error).Select(d => $"{d.RuleId}: {d.Message}")));
                Assert.Equal(0, report.WarningCount);
            }
        }
    }

    [Fact]
    public void EveryCatalogSymbol_EvaluatesCleanlyAcrossAllStatesAndRotations_AndProducesValidEmf()
    {
        ScadaTheme theme = ScadaThemeRegistry.ClassicWinCc;

        foreach (SymbolDescriptor desc in SymbolCatalog.All)
        {
            ScadaSymbolDocument doc = SymbolCatalog.Generate(desc.Id, theme, "M-101");
            string svghmi = SvgHmiCompiler.CompileWidget(doc);

            foreach (EquipmentState st in EquipmentStateInfo.AllStates)
            {
                int rot = ((int)st % 4) * 90;
                string svg = RtpuSvgSimulator.EvaluateToStandardSvg(svghmi, new Dictionary<string, RtpuValue>
                {
                    ["State"] = RtpuValue.FromNumber((int)st),
                    ["Rotation"] = RtpuValue.FromNumber(rot),
                    ["FillLevel"] = RtpuValue.FromNumber(75),
                    ["Position"] = RtpuValue.FromNumber(40),
                    ["ActivePath"] = RtpuValue.FromNumber((int)st % 3)
                });

                Assert.DoesNotContain("hmi-bind", svg);
                Assert.DoesNotContain("hmi:self", svg);

                byte[] emf = SvgToEmfConverter.Convert(svg);
                EmfValidationReport emfReport = EmfValidator.Validate(emf);
                Assert.True(emfReport.IsValid, $"Symbol '{desc.Id}' state={st} produced invalid EMF: {string.Join("; ", emfReport.Errors)}");
            }
        }
    }

    [Fact]
    public void ThemeJsonRoundTrip_PreservesAllFields()
    {
        string json = ScadaThemeRegistry.DarkControlRoom.ToJson();
        ScadaTheme parsed = ScadaTheme.FromJson(json);

        Assert.Equal(ScadaThemeRegistry.DarkControlRoom.Id, parsed.Id);
        Assert.Equal(ScadaThemeRegistry.DarkControlRoom.RunningFill, parsed.RunningFill);
        Assert.Equal(ScadaThemeRegistry.DarkControlRoom.UseMetallicGradient, parsed.UseMetallicGradient);
        Assert.Equal(ScadaThemeRegistry.DarkControlRoom.ShowIsaShapeBadges, parsed.ShowIsaShapeBadges);
    }
}

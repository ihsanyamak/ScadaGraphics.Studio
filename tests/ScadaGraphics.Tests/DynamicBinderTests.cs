using System.Globalization;
using System.Xml.Linq;
using ACadSharp.IO;
using ScadaGraphics.Cad;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class DynamicBinderTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"ScadaBindTests_{Guid.NewGuid():N}");

    public DynamicBinderTests()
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
            // Ignore cleanup race
        }
    }

    [Fact]
    public void DirectBodyColor_StripsInlineStyleFill_PassesPortalV20Xsd_AndRecolorsLiveInRtpuAndSkia()
    {
        // Messy Inkscape-like SVG with <style> CSS class AND inline style="fill:..."
        const string rawSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="128" height="128" viewBox="0 0 128 128">
              <style>.vessel { fill: #336699; stroke: #222222; stroke-width: 2; }</style>
              <g id="layer-body">
                <rect id="tank-shell" class="vessel" x="20" y="20" width="88" height="88" style="fill:#336699;stroke-width:3" />
              </g>
              <g id="layer-detail">
                <line x1="20" y1="64" x2="108" y2="64" stroke="#111111" stroke-width="2" />
              </g>
            </svg>
            """;

        // Inspect targets first
        IReadOnlyList<BindableTargetInfo> targets = SvgDynamicBinder.InspectTargets(rawSvg);
        Assert.Contains(targets, t => t.Kind == BindTargetKind.AllShapes);
        Assert.Contains(targets, t => t.Kind == BindTargetKind.LayerOrGroup && t.Selector == "layer-body");
        Assert.Contains(targets, t => t.Kind == BindTargetKind.FillColor && t.Selector == "#336699");

        // 1-Click DirectBodyColor binding on layer-body
        DynamicBindResult res = SvgDynamicBinder.ApplyBinding(rawSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectBodyColor,
            TargetKind = BindTargetKind.LayerOrGroup,
            TargetSelector = "layer-body",
            WidgetName = "DynamicTank"
        });

        Assert.Equal(1, res.BoundElementCount);
        Assert.Contains("BodyColor", res.ParametersAdded);
        Assert.DoesNotContain("name=\"BasicColor\"", res.BoundXml);
        Assert.True(res.LintReport.IsValid,
            string.Join("; ", res.LintReport.Diagnostics.Select(d => $"{d.RuleId}: {d.Message}")));
        Assert.Equal(0, res.LintReport.ErrorCount);
        Assert.Equal(0, res.LintReport.WarningCount);

        // Inline style must NOT retain fill:#336699 (otherwise CSS style overrides hmi-bind:fill!)
        XDocument boundDoc = RtpuSvgSimulator.ParseXmlSafely(res.BoundXml);
        XElement rect = boundDoc.Descendants().First(e => e.Attribute("id")?.Value == "tank-shell");
        string? remainingStyle = rect.Attribute("style")?.Value;
        Assert.DoesNotContain("fill:", remainingStyle ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("{{ Converter.RGBA(ParamProps.BodyColor) }}", rect.Attribute(SvgHmiNamespaces.HmiBind + "fill")?.Value);

        // Evaluate live in RTPU with Green vs Red BodyColor (like WinCC Square BackColor!)
        string greenSvg = RtpuSvgSimulator.EvaluateToStandardSvg(res.BoundXml,
            new Dictionary<string, RtpuValue> { ["BodyColor"] = RtpuValue.ParseTyped("#22C55E", "HmiColor") });
        string redSvg = RtpuSvgSimulator.EvaluateToStandardSvg(res.BoundXml,
            new Dictionary<string, RtpuValue> { ["BodyColor"] = RtpuValue.ParseTyped("#EF4444", "HmiColor") });

        Assert.Contains("fill=\"rgba(34,197,94,1)\"", greenSvg);
        Assert.Contains("fill=\"rgba(239,68,68,1)\"", redSvg);

        // Verify visually distinct rendered pixels via SkiaSharp
        var renderer = new SkiaSvgRenderer();
        byte[] greenPng = renderer.RenderPng(greenSvg, 64, 64);
        byte[] redPng = renderer.RenderPng(redSvg, 64, 64);
        Assert.NotEqual(greenPng, redPng);
    }

    [Fact]
    public void StateColorFill_WithIsaStatusBadges_AnimatesAll6States_AndIsIdempotent()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 160" width="256" height="160">
              <g id="layer-motor">
                <circle id="stator" cx="128" cy="80" r="55" fill="#778899" stroke="#222222" stroke-width="2" />
              </g>
            </svg>
            """;

        var opts = new DynamicBindOptions
        {
            Mode = DynamicBindMode.StateColorFill,
            TargetKind = BindTargetKind.FillColor,
            TargetSelector = "#778899",
            Theme = ScadaThemeRegistry.ClassicWinCc,
            AddIsaStatusBadges = true,
            WidgetName = "MotorWidget"
        };

        // Apply twice to verify idempotency (no duplicate params, locals, or badge groups)
        DynamicBindResult first = SvgDynamicBinder.ApplyBinding(svg, opts);
        DynamicBindResult second = SvgDynamicBinder.ApplyBinding(first.BoundXml, opts);

        Assert.True(second.LintReport.IsValid,
            string.Join("; ", second.LintReport.Diagnostics.Select(d => $"{d.RuleId}: {d.Message}")));
        Assert.Equal(0, second.LintReport.ErrorCount);
        Assert.Equal(0, second.LintReport.WarningCount);

        XDocument boundDoc = RtpuSvgSimulator.ParseXmlSafely(second.BoundXml);
        Assert.Single(boundDoc.Descendants(SvgHmiNamespaces.Hmi + "paramDef"), p => p.Attribute("name")?.Value == "State");
        Assert.Single(boundDoc.Descendants(SvgHmiNamespaces.Hmi + "localDef"), l => l.Attribute("name")?.Value == "StateColor");
        Assert.Single(boundDoc.Descendants(), e => e.Attribute("id")?.Value == "isa-status-badges");

        // Verify all 6 states evaluate to exact ClassicWinCc theme colors & correct badge visibility
        foreach (EquipmentState st in EquipmentStateInfo.AllStates)
        {
            string evalSvg = RtpuSvgSimulator.EvaluateToStandardSvg(second.BoundXml,
                new Dictionary<string, RtpuValue> { ["State"] = RtpuValue.FromNumber((int)st) });
            XDocument evalDoc = RtpuSvgSimulator.ParseXmlSafely(evalSvg);

            string expectedFill = ScadaThemeRegistry.ClassicWinCc.GetStateColor(st).ToCssRgba();
            string actualFill = evalDoc.Descendants().First(e => e.Attribute("id")?.Value == "stator").Attribute("fill")!.Value;
            Assert.Equal(expectedFill, actualFill);

            string faultDisp = evalDoc.Descendants().First(e => e.Attribute("id")?.Value == "badge-fault").Attribute("display")!.Value;
            string warnDisp = evalDoc.Descendants().First(e => e.Attribute("id")?.Value == "badge-warning").Attribute("display")!.Value;
            string manDisp = evalDoc.Descendants().First(e => e.Attribute("id")?.Value == "badge-manual").Attribute("display")!.Value;
            string bypDisp = evalDoc.Descendants().First(e => e.Attribute("id")?.Value == "badge-bypass").Attribute("display")!.Value;

            Assert.Equal(st == EquipmentState.Fault ? "inline" : "none", faultDisp);
            Assert.Equal(st == EquipmentState.Warning ? "inline" : "none", warnDisp);
            Assert.Equal(st == EquipmentState.Manual ? "inline" : "none", manDisp);
            Assert.Equal(st == EquipmentState.Bypass ? "inline" : "none", bypDisp);
        }
    }

    [Fact]
    public void DirectStrokeColor_And_StateColorStroke_WorkOnWireframeDrawings_WithZeroXsdErrors()
    {
        const string wireframeSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 120">
              <g id="layer-piping">
                <path id="pipe-run" d="M10 60 L60 60 L60 20 L110 20" fill="none" stroke="#2B323A" stroke-width="2" />
              </g>
            </svg>
            """;

        DynamicBindResult directStroke = SvgDynamicBinder.ApplyBinding(wireframeSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectStrokeColor,
            TargetKind = BindTargetKind.StrokeColor,
            TargetSelector = "#2B323A"
        });
        Assert.Equal(1, directStroke.BoundElementCount);
        Assert.Equal(0, directStroke.LintReport.ErrorCount);
        Assert.Equal(0, directStroke.LintReport.WarningCount);

        string cyanEval = RtpuSvgSimulator.EvaluateToStandardSvg(directStroke.BoundXml,
            new Dictionary<string, RtpuValue> { ["StrokeColor"] = RtpuValue.ParseTyped("#06B6D4", "HmiColor") });
        Assert.Contains("stroke=\"rgba(6,182,212,1)\"", cyanEval);

        DynamicBindResult stateStroke = SvgDynamicBinder.ApplyBinding(wireframeSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.StateColorStroke,
            TargetKind = BindTargetKind.LayerOrGroup,
            TargetSelector = "layer-piping",
            Theme = ScadaThemeRegistry.Isa101
        });
        Assert.Equal(1, stateStroke.BoundElementCount);
        Assert.Equal(0, stateStroke.LintReport.ErrorCount);
        string faultEval = RtpuSvgSimulator.EvaluateToStandardSvg(stateStroke.BoundXml,
            new Dictionary<string, RtpuValue> { ["State"] = RtpuValue.FromNumber((int)EquipmentState.Fault) });
        Assert.Contains($"stroke=\"{ScadaThemeRegistry.Isa101.GetStateColor(EquipmentState.Fault).ToCssRgba()}\"", faultEval);
    }

    [Fact]
    public void FillLevelClip_GeneratesValidClipPath_AndScalesFillHeightFrom0To100Percent()
    {
        const string tankSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128">
              <polygon id="silo-cavity" points="24,16 104,16 104,80 64,116 24,80" fill="#98A2AD" stroke="#2B323A" stroke-width="2" />
            </svg>
            """;

        DynamicBindResult res = SvgDynamicBinder.ApplyBinding(tankSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.FillLevelClip,
            TargetKind = BindTargetKind.ElementId,
            TargetSelector = "silo-cavity"
        });

        Assert.Equal(1, res.BoundElementCount);
        Assert.Contains("FillLevel", res.ParametersAdded);
        Assert.Equal(0, res.LintReport.ErrorCount);
        Assert.Equal(0, res.LintReport.WarningCount);
        Assert.Contains("<clipPath id=\"clip-fill-silo-cavity\"", res.BoundXml);

        // Cavity spans y=16..116 (height=100)
        string eval0 = RtpuSvgSimulator.EvaluateToStandardSvg(res.BoundXml, new Dictionary<string, RtpuValue> { ["FillLevel"] = RtpuValue.FromNumber(0) });
        string eval50 = RtpuSvgSimulator.EvaluateToStandardSvg(res.BoundXml, new Dictionary<string, RtpuValue> { ["FillLevel"] = RtpuValue.FromNumber(50) });
        string eval100 = RtpuSvgSimulator.EvaluateToStandardSvg(res.BoundXml, new Dictionary<string, RtpuValue> { ["FillLevel"] = RtpuValue.FromNumber(100) });

        double ReadFillHeight(string svg)
        {
            XDocument d = RtpuSvgSimulator.ParseXmlSafely(svg);
            XElement r = d.Descendants().First(e => e.Attribute("id")?.Value == "fill-level-silo-cavity");
            return double.Parse(r.Attribute("height")!.Value, CultureInfo.InvariantCulture);
        }

        Assert.Equal(0.0, ReadFillHeight(eval0), precision: 3);
        Assert.Equal(50.0, ReadFillHeight(eval50), precision: 3);
        Assert.Equal(100.0, ReadFillHeight(eval100), precision: 3);
    }

    [Fact]
    public void EndToEnd_AutoCadDwg_ToDynamicBodyColorAndStateWidget_PassesPortalV20XsdAndAnimates()
    {
        string dwgPath = Path.Combine(_tempRoot, "cad_pump.dwg");
        DwgWriter.Write(dwgPath, CadImporterAndOptimizerTests.CreateIndustrialTestCadDocument());

        CadLoadedDocument loaded = CadImporter.Load(dwgPath);
        var (cadRes, bindRes, boundXml) = CadImporter.ImportAndBind(
            loaded,
            new CadImportOptions { FilterNoisyLayers = true, SimplifyTolerance = 0.5 },
            new DynamicBindOptions
            {
                Mode = DynamicBindMode.DirectBodyColor,
                TargetKind = BindTargetKind.LayerOrGroup,
                TargetSelector = "layer-equip_body",
                WidgetName = "CadPumpDynamic"
            });

        Assert.NotNull(bindRes);
        Assert.True(bindRes!.BoundElementCount >= 4, "Closed housing, circle, ellipse, solid, and hatch on layer-equip_body should be bound.");
        Assert.True(bindRes.LintReport.IsValid,
            string.Join("; ", bindRes.LintReport.Diagnostics.Select(d => $"{d.RuleId}: {d.Message}")));
        Assert.Equal(0, bindRes.LintReport.ErrorCount);
        Assert.Equal(0, bindRes.LintReport.WarningCount);

        // Changing BodyColor recolors the imported DWG equipment layer cleanly in RTPU
        string evalSvg = RtpuSvgSimulator.EvaluateToStandardSvg(boundXml,
            new Dictionary<string, RtpuValue> { ["BodyColor"] = RtpuValue.ParseTyped("#10B981", "HmiColor") });
        Assert.Contains("fill=\"rgba(16,185,129,1)\"", evalSvg);

        var renderer = new SkiaSvgRenderer();
        Assert.True(renderer.RenderPng(evalSvg, 128, 128).Length > 200);
    }

    [Fact]
    public void SequentialLayerBinding_PreservesBothBodyColorAndStrokeColorAcrossSeparateLayers()
    {
        const string twoLayerSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 120">
              <g id="layer-body"><rect id="r1" x="20" y="20" width="80" height="80" fill="none" stroke="#222" stroke-width="2" /></g>
              <g id="layer-piping"><path id="p1" d="M0 60 L20 60 M100 60 L120 60" fill="none" stroke="#333" stroke-width="2" /></g>
            </svg>
            """;

        DynamicBindResult step1 = SvgDynamicBinder.ApplyBinding(twoLayerSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectBodyColor,
            TargetKind = BindTargetKind.LayerOrGroup,
            TargetSelector = "layer-body"
        });
        DynamicBindResult step2 = SvgDynamicBinder.ApplyBinding(step1.BoundXml, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectStrokeColor,
            TargetKind = BindTargetKind.LayerOrGroup,
            TargetSelector = "layer-piping"
        });

        Assert.Equal(0, step2.LintReport.ErrorCount);
        Assert.Equal(0, step2.LintReport.WarningCount);

        string evalSvg = RtpuSvgSimulator.EvaluateToStandardSvg(step2.BoundXml, new Dictionary<string, RtpuValue>
        {
            ["BodyColor"] = RtpuValue.ParseTyped("#22C55E", "HmiColor"),
            ["StrokeColor"] = RtpuValue.ParseTyped("#F59E0B", "HmiColor")
        });

        XDocument evalDoc = RtpuSvgSimulator.ParseXmlSafely(evalSvg);
        Assert.Equal("rgba(34,197,94,1)", evalDoc.Descendants().First(e => e.Attribute("id")?.Value == "r1").Attribute("fill")?.Value);
        Assert.Equal("rgba(245,158,11,1)", evalDoc.Descendants().First(e => e.Attribute("id")?.Value == "p1").Attribute("stroke")?.Value);
    }

    [Fact]
    public void InspectTargets_ResolvesCssStyleClasses_AndRootSvgPaint_AndZeroBoundLeavesNoUnusedParams()
    {
        // 1. CSS-only SVG (no inline style, typical Adobe Illustrator export)
        const string cssOnlySvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
              <style>.st0 { fill: #22C55E; stroke: #112233; stroke-width: 2; }</style>
              <rect id="box" class="st0" x="10" y="10" width="80" height="80" />
            </svg>
            """;

        IReadOnlyList<BindableTargetInfo> cssTargets = SvgDynamicBinder.InspectTargets(cssOnlySvg);
        Assert.Contains(cssTargets, t => t.Kind == BindTargetKind.FillColor && t.Selector == "#22C55E");
        Assert.Contains(cssTargets, t => t.Kind == BindTargetKind.StrokeColor && t.Selector == "#112233");

        // 2. Root <svg fill="..." stroke="..."> inheritance (common in icon libraries)
        const string rootPaintedSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100" fill="#336699" stroke="#112233">
              <rect id="r" x="10" y="10" width="80" height="80" />
            </svg>
            """;
        IReadOnlyList<BindableTargetInfo> rootTargets = SvgDynamicBinder.InspectTargets(rootPaintedSvg);
        Assert.Contains(rootTargets, t => t.Kind == BindTargetKind.FillColor && t.Selector == "#336699");
        Assert.Contains(rootTargets, t => t.Kind == BindTargetKind.StrokeColor && t.Selector == "#112233");

        // 3. DirectBodyColor on pure open wireframe (<line> / open <path>) binds 0 shapes and does NOT add unused BodyColor param
        const string openWireframeSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
              <line x1="10" y1="10" x2="90" y2="90" stroke="#222" stroke-width="2" />
              <path d="M10 90 L50 50 L90 90" fill="none" stroke="#222" stroke-width="2" />
            </svg>
            """;
        DynamicBindResult wireRes = SvgDynamicBinder.ApplyBinding(openWireframeSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectBodyColor
        });
        Assert.Equal(0, wireRes.BoundElementCount);
        Assert.Empty(wireRes.ParametersAdded);
        Assert.DoesNotContain("name=\"BodyColor\"", wireRes.BoundXml);

        // 4. FillLevelClip cleans up unused auto-added BasicColor parameter
        DynamicBindResult fillRes = SvgDynamicBinder.ApplyBinding(cssOnlySvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.FillLevelClip,
            TargetKind = BindTargetKind.ElementId,
            TargetSelector = "box"
        });
        Assert.Equal(1, fillRes.BoundElementCount);
        Assert.Equal(0, fillRes.LintReport.ErrorCount);
        Assert.DoesNotContain("name=\"BasicColor\"", fillRes.BoundXml);

        // 5. SanitizeFirst=false still normalizes invalid 2-token preserveAspectRatio for Portal V20 XSD compliance
        const string twoTokenParSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100" preserveAspectRatio="xMidYMid meet">
              <rect x="10" y="10" width="80" height="80" fill="#446688" />
            </svg>
            """;
        DynamicBindResult parRes = SvgDynamicBinder.ApplyBinding(twoTokenParSvg, new DynamicBindOptions
        {
            Mode = DynamicBindMode.DirectBodyColor,
            SanitizeFirst = false
        });
        Assert.Equal(0, parRes.LintReport.ErrorCount);
        Assert.Contains("preserveAspectRatio=\"xMidYMid\"", parRes.BoundXml);
    }
}

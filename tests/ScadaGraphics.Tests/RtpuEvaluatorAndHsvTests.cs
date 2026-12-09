using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.Themes;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class RtpuEvaluatorAndHsvTests
{
    [Fact]
    public void HsvColorMath_MatchesPortalV20_DarkerLighterIlluminate()
    {
        // Pure reference color: 0xFF336699 (R=51, G=102, B=153, A=255)
        // Expected HSV per Portal V20 canvas/converters.js:
        // r=0.2, g=0.4, b=0.6 -> min=0.2, max=0.6, delta=0.4
        // h = (4 + (0.2 - 0.4)/0.4) * 60 = 210 deg -> floor(210/360*255) = 148
        // s = 0.4 / 0.6 = 0.66666 -> floor(s*255) = 170
        // v = 0.6 -> floor(0.6*255) = 153
        var (h, s, v) = HmiColorMath.RgbToHsv(51, 102, 153);
        Assert.Equal(148, h);
        Assert.Equal(170, s);
        Assert.Equal(153, v);

        // Darker(0xFF336699, 0.25): newV = 153 + (-0.25 * 153) = 114.75 -> darker blue, alpha preserved 0xFF
        uint darker = HmiColorMath.Darker(0xFF336699u, 0.25);
        Assert.Equal(0xFFu, (darker >> 24) & 0xFFu);
        var darkColor = new HmiColor(darker);
        Assert.True(darkColor.B < 153 && darkColor.R < 51 && darkColor.G < 102);

        // Lighter(0xFF336699, 0.25): newV = 153 + (0.25 * 153) = 191.25 -> lighter blue, alpha preserved 0xFF
        uint lighter = HmiColorMath.Lighter(0xFF336699u, 0.25);
        Assert.Equal(0xFFu, (lighter >> 24) & 0xFFu);
        var lightColor = new HmiColor(lighter);
        Assert.True(lightColor.B > 153 && lightColor.G > 102);

        // Alpha preservation with semi-transparent HmiColor 0x80336699
        uint darkerSemi = HmiColorMath.Darker(0x80336699u, 0.2);
        Assert.Equal(0x80u, (darkerSemi >> 24) & 0xFFu);

        // Illuminate when lowColor and highColor have equal V returns unchanged color
        uint unchanged = HmiColorMath.Illuminate(0xFF336699u, 0.4, 0xFF808080u, 0xFF808080u);
        Assert.Equal(0xFF336699u, unchanged);

        // Illuminate toward lighter highColor (highV > lowV) brightens when deviation > 0
        uint towardWhite = HmiColorMath.Illuminate(0xFF336699u, 0.3, 0xFF000000u, 0xFFFFFFFFu);
        Assert.True(new HmiColor(towardWhite).B > 153);

        // Extreme clamping bounds [-1.0, 1.0]
        uint blackOut = HmiColorMath.Darker(0xFF336699u, 5.0);
        Assert.Equal(0xFF000000u, blackOut);
    }

    [Fact]
    public void ConverterFunctions_RgbRgbaAlphaBoundsMinMax_MatchRtpu()
    {
        var scope = new RtpuScope();
        scope.ParamProps["Color"] = RtpuValue.FromUInt(0x80336699u);
        scope.ParamProps["Val"] = RtpuValue.FromNumber(145);

        Assert.Equal("rgb(51,102,153)", RtpuExpressionEngine.Evaluate("{{ Converter.RGB(ParamProps.Color) }}", scope).AsString());
        Assert.StartsWith("rgba(51,102,153,0.50196", RtpuExpressionEngine.Evaluate("{{ Converter.RGBA(ParamProps.Color) }}", scope).AsString());
        Assert.Equal(128.0 / 255.0, RtpuExpressionEngine.Evaluate("{{ Converter.Alpha(ParamProps.Color) }}", scope).AsNumber(), 6);
        Assert.Equal(100.0, RtpuExpressionEngine.Evaluate("{{ Converter.Bounds(ParamProps.Val, 0, 100) }}", scope).AsNumber());
        Assert.Equal(12.0, RtpuExpressionEngine.Evaluate("{{ Converter.Min(12, 42) }}", scope).AsNumber());
        Assert.Equal(42.0, RtpuExpressionEngine.Evaluate("{{ Converter.Max(12, 42) }}", scope).AsNumber());
        Assert.Equal(255.0, RtpuExpressionEngine.Evaluate("{{ Converter.Hex2Dec('0xFF') }}", scope).AsNumber());
        Assert.Equal(10.0, RtpuExpressionEngine.Evaluate("{{ Converter.Bin2Dec('1010') }}", scope).AsNumber());
    }

    [Fact]
    public void XmlSafeOperators_Scopes_Math_AndBitflags_EvaluateCorrectly()
    {
        var scope = new RtpuScope();
        scope.HmiProps["StatusBits"] = RtpuValue.FromNumber(0b1010);
        scope.ParamProps["State"] = RtpuValue.FromNumber(2);
        scope.LocalProps["Threshold"] = RtpuValue.FromNumber(50);
        scope.SysProps["HasFocus"] = RtpuValue.FromBool(true);

        Assert.True(RtpuExpressionEngine.Evaluate("{{ gt(LocalProps.Threshold, 49) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ ge(LocalProps.Threshold, 50) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ lt(ParamProps.State, 3) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ le(ParamProps.State, 2) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ eq(ParamProps.State, 2) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ ne(ParamProps.State, 1) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ and(SysProps.HasFocus, eq(ParamProps.State, 2)) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ or(eq(ParamProps.State, 9), has(HmiProps.StatusBits, 2)) }}", scope).AsBoolean());
        Assert.False(RtpuExpressionEngine.Evaluate("{{ has(HmiProps.StatusBits, 4) }}", scope).AsBoolean());
        Assert.False(RtpuExpressionEngine.Evaluate("{{ not(SysProps.HasFocus) }}", scope).AsBoolean());

        // Math: log is base-10, ln is natural log per Portal V20 Parser.unaryOps
        Assert.Equal(2.0, RtpuExpressionEngine.Evaluate("{{ log(100) }}", scope).AsNumber(), 6);
        Assert.Equal(1.0, RtpuExpressionEngine.Evaluate("{{ ln(E) }}", scope).AsNumber(), 6);
        Assert.Equal(180.0, RtpuExpressionEngine.Evaluate("{{ rad2deg(PI) }}", scope).AsNumber(), 6);
        Assert.Equal(Math.PI, RtpuExpressionEngine.Evaluate("{{ deg2rad(180) }}", scope).AsNumber(), 6);
        Assert.Equal(8.0, RtpuExpressionEngine.Evaluate("{{ 2 ^ 3 }}", scope).AsNumber(), 6);

        // Ternary & string concat
        Assert.Equal("rotate(90 64 64)", RtpuExpressionEngine.Evaluate("{{ 'rotate(' + 90 + ' 64 64)' }}", scope).AsString());
        Assert.Equal("ALARM", RtpuExpressionEngine.Evaluate("{{ eq(ParamProps.State, 2) ? 'ALARM' : 'OK' }}", scope).AsString());
    }

    [Fact]
    public void ForbiddenScope_ThrowsRtpuExpressionException()
    {
        var scope = new RtpuScope();
        Assert.Throws<RtpuExpressionException>(() =>
            RtpuExpressionEngine.Evaluate("{{ Window.alert('x') }}", scope));
        Assert.Throws<RtpuExpressionException>(() =>
            RtpuExpressionEngine.ValidateSyntax("{{ GlobalObj.Secret }}"));
    }

    [Fact]
    public void DomSimulator_EvaluatesHmiIf_LocalDef_Bindings_AndHmiText()
    {
        const string widget = """
            <svg xmlns="http://www.w3.org/2000/svg"
                 xmlns:hmi="http://svg.siemens.com/hmi/"
                 xmlns:hmi-bind="http://svg.siemens.com/hmi/bind/"
                 viewBox="0 0 100 100">
              <hmi:self type="widget" name="TestWidget" version="1.0.0">
                <hmi:paramDef name="Active" type="boolean" default="false" />
                <hmi:paramDef name="BaseColor" type="HmiColor" default="0xFF336699" />
                <hmi:paramDef name="Tag" type="string" default="P-01" />
              </hmi:self>
              <defs>
                <hmi:localDef name="DarkCss" type="string" hmi-bind:value="{{ Converter.RGB(Converter.Darker(ParamProps.BaseColor, 0.2)) }}" />
              </defs>
              <rect id="box" x="10" y="10" width="80" height="80" fill="#000" hmi-bind:fill="{{ LocalProps.DarkCss }}" />
              <circle id="active-led" cx="50" cy="50" r="10" fill="#0F0" hmi:if="{{ ParamProps.Active }}" />
              <text id="lbl" x="50" y="95"><hmi:text hmi-bind:value="{{ ParamProps.Tag }}" /></text>
            </svg>
            """;

        string offSvg = RtpuSvgSimulator.EvaluateToStandardSvg(widget);
        Assert.DoesNotContain("active-led", offSvg);
        Assert.DoesNotContain("hmi:self", offSvg);
        Assert.DoesNotContain("hmi-bind", offSvg);
        Assert.Contains("P-01", offSvg);
        Assert.Contains("rgb(", offSvg);

        string onSvg = RtpuSvgSimulator.EvaluateToStandardSvg(widget, new Dictionary<string, RtpuValue>
        {
            ["Active"] = RtpuValue.FromBool(true),
            ["Tag"] = RtpuValue.FromString("P-99")
        });
        Assert.Contains("active-led", onSvg);
        Assert.Contains("P-99", onSvg);
    }

    [Fact]
    public void ExpressionEdgeCases_UnaryNegation_ChainedTernary_MultiArgAndOr_BlackWhiteHsv()
    {
        var scope = new RtpuScope();
        Assert.Equal(5.0, RtpuExpressionEngine.Evaluate("{{ -5 + 10 }}", scope).AsNumber(), 6);
        Assert.Equal(-6.0, RtpuExpressionEngine.Evaluate("{{ 2 * -3 }}", scope).AsNumber(), 6);
        Assert.True(RtpuExpressionEngine.Evaluate("{{ and(true, 1, 'ok') }}", scope).AsBoolean());
        Assert.False(RtpuExpressionEngine.Evaluate("{{ and(true, 1, false) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ or(false, 0, true) }}", scope).AsBoolean());
        Assert.Equal("B", RtpuExpressionEngine.Evaluate("{{ false ? 'A' : true ? 'B' : 'C' }}", scope).AsString());
        Assert.Equal(string.Empty, RtpuExpressionEngine.Evaluate("", scope).AsString());

        // Black stays black when darkened/lightened (V=0 -> 0 * (1 +- dev) == 0); white stays clamped at 255 when lightened
        Assert.Equal(0xFF000000u, HmiColorMath.Darker(0xFF000000u, 0.5));
        Assert.Equal(0xFF000000u, HmiColorMath.Lighter(0xFF000000u, 0.5));
        Assert.Equal(0xFFFFFFFFu, HmiColorMath.Lighter(0xFFFFFFFFu, 0.5));
    }

    [Fact]
    public void InfixAndOrOperators_WithPrecedenceAndShortCircuit_MatchPortalV20Tee()
    {
        var scope = new RtpuScope();
        scope.ParamProps["State"] = RtpuValue.FromNumber(1);
        scope.ParamProps["FillLevel"] = RtpuValue.FromNumber(75);
        scope.HmiProps["Enabled"] = RtpuValue.FromBool(false);

        RtpuExpressionEngine.ValidateSyntax("{{ ParamProps.State == 1 and ParamProps.FillLevel > 50 }}");
        RtpuExpressionEngine.ValidateSyntax("{{ HmiProps.Enabled or (ParamProps.State == 1 and ParamProps.FillLevel >= 75) }}");

        Assert.True(RtpuExpressionEngine.Evaluate("{{ ParamProps.State == 1 and ParamProps.FillLevel > 50 }}", scope).AsBoolean());
        Assert.False(RtpuExpressionEngine.Evaluate("{{ ParamProps.State == 2 and ParamProps.FillLevel > 50 }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ ParamProps.State == 2 or ParamProps.FillLevel > 50 }}", scope).AsBoolean());

        // 'and' binds tighter than 'or': true or (false and false) == true
        Assert.True(RtpuExpressionEngine.Evaluate("{{ true or false and false }}", scope).AsBoolean());
        Assert.Equal("RUN_HIGH", RtpuExpressionEngine.Evaluate(
            "{{ (ParamProps.State == 1 and ParamProps.FillLevel >= 75) ? 'RUN_HIGH' : 'OTHER' }}", scope).AsString());

        // Short-circuit: false and <invalid scope> must not throw
        Assert.False(RtpuExpressionEngine.Evaluate("{{ false and Forbidden.Scope }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ true or Forbidden.Scope }}", scope).AsBoolean());
        Assert.False(RtpuExpressionEngine.Evaluate("{{ and(false, Forbidden.Scope) }}", scope).AsBoolean());
        Assert.True(RtpuExpressionEngine.Evaluate("{{ or(true, Forbidden.Scope) }}", scope).AsBoolean());
    }

    [Fact]
    public void GradientStops_UseCss2RgbAndStopOpacity_PerPortalV20()
    {
        var doc = Core.Catalog.SymbolCatalog.Generate("silo-conical", ScadaThemeRegistry.ClassicWinCc);
        string svghmi = Core.SvgHmi.SvgHmiCompiler.CompileWidget(doc);
        string evalSvg = RtpuSvgSimulator.EvaluateToStandardSvg(svghmi);

        Assert.Contains("hmi-bind:stop-color=\"{{ Converter.RGB(", svghmi);
        Assert.Contains("hmi-bind:stop-opacity=\"{{ Converter.Alpha(", svghmi);
        Assert.Contains("stop-color=\"rgb(", evalSvg);
        Assert.DoesNotContain("stop-color=\"rgba(", evalSvg);
    }
}

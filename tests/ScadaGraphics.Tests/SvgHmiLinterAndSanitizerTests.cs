using ScadaGraphics.Core.SvgHmi;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class SvgHmiLinterAndSanitizerTests
{
    [Fact]
    public void Linter_CatchesAllForbiddenElementsAndAttributes_PerPortalV20Xsd()
    {
        const string badSvg = """
            <svg xmlns="http://www.w3.org/2000/svg"
                 xmlns:inkscape="http://www.inkscape.org/namespaces/inkscape"
                 xmlns:sodipodi="http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd"
                 xmlns:hmi="http://svg.siemens.com/hmi/"
                 xmlns:hmi-bind="http://svg.siemens.com/hmi/bind/">
              <hmi:self type="widget" name="BadWidget">
                <hmi:paramDef name="Mode" type="Enum" default="Auto" />
              </hmi:self>
              <metadata>editor info</metadata>
              <sodipodi:namedview />
              <style>.pipe { fill: #336699; stroke: #111; }</style>
              <script>alert(1)</script>
              <defs>
                <filter id="badFilter">
                  <feDropShadow dx="2" dy="2" stdDeviation="3" />
                </filter>
              </defs>
              <rect class="pipe" x="10" y="10" width="50" height="50" onclick="hack()" inkscape:label="box"
                    hmi-bind:fill="{{ BadScope.Prop }}" />
              <foreignObject x="0" y="0" width="20" height="20" />
              <animate attributeName="opacity" from="0" to="1" dur="1s" />
              <text x="20" y="20"><tspan dx="4" dy="2">Pump</tspan></text>
            </svg>
            """;

        LintReport report = SvgHmiLinter.Lint(badSvg, requireWidgetHeader: true);

        Assert.False(report.IsValid);
        var ids = report.Diagnostics.Select(d => d.RuleId).ToHashSet();
        Assert.Contains("SVGHMI-001", ids); // <style>
        Assert.Contains("SVGHMI-002", ids); // <script>
        Assert.Contains("SVGHMI-003", ids); // <foreignObject>
        Assert.Contains("SVGHMI-004", ids); // <animate>
        Assert.Contains("SVGHMI-005", ids); // <feDropShadow>, <metadata>
        Assert.Contains("SVGHMI-006", ids); // class attr
        Assert.Contains("SVGHMI-007", ids); // tspan/@dx, @dy
        Assert.Contains("SVGHMI-008", ids); // onclick
        Assert.Contains("SVGHMI-009", ids); // inkscape/sodipodi
        Assert.Contains("SVGHMI-011", ids); // BadScope.Prop
        Assert.Contains("SVGHMI-013", ids); // missing viewBox warning
        Assert.Contains("SVGHMI-RTPROF-001", ids); // Enum warning for RT Prof V20
        Assert.All(report.Diagnostics, d => Assert.True(d.Line >= 1));
    }

    [Fact]
    public void Linter_AllowsInlineStyle_AndExact4PermittedFilterPrimitives()
    {
        const string goodSvg = """
            <svg xmlns="http://www.w3.org/2000/svg"
                 xmlns:hmi="http://svg.siemens.com/hmi/"
                 viewBox="0 0 128 128">
              <hmi:self type="widget" name="FilterTest" version="1.0.0" />
              <defs>
                <filter id="allowedFilter">
                  <feGaussianBlur in="SourceAlpha" stdDeviation="2" result="blur" />
                  <feOffset in="blur" dx="1" dy="1" result="off" />
                  <feColorMatrix in="off" type="matrix" values="1 0 0 0 0  0 1 0 0 0  0 0 1 0 0  0 0 0 0.4 0" result="col" />
                  <feComposite in="SourceGraphic" in2="col" operator="over" />
                </filter>
              </defs>
              <rect x="16" y="16" width="96" height="96" style="fill:#98A2AD;stroke:#2B323A;stroke-width:2" filter="url(#allowedFilter)" />
            </svg>
            """;

        LintReport report = SvgHmiLinter.Lint(goodSvg, requireWidgetHeader: true);
        Assert.True(report.IsValid);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(0, report.WarningCount);
    }

    [Fact]
    public void Sanitizer_InlinesCss_StripsForbiddenConstructs_PreservesAllowedFilters_AndPassesLint()
    {
        const string messyInkscapeSvg = """
            <svg xmlns="http://www.w3.org/2000/svg"
                 xmlns:inkscape="http://www.inkscape.org/namespaces/inkscape"
                 xmlns:sodipodi="http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd"
                 width="100px" height="80px">
              <metadata>Inkscape metadata</metadata>
              <sodipodi:namedview inkscape:zoom="2" />
              <style>
                .tank { fill: #4477AA; stroke: #222222; }
                #hero { stroke-width: 3; }
              </style>
              <defs>
                <filter id="mixedFilter">
                  <feGaussianBlur stdDeviation="2" />
                  <feDropShadow dx="1" dy="1" stdDeviation="2" />
                </filter>
                <filter id="onlyBadFilter">
                  <feDropShadow dx="2" dy="2" stdDeviation="4" />
                </filter>
              </defs>
              <script>console.log('bad')</script>
              <foreignObject width="10" height="10" />
              <rect id="hero" class="tank" x="10" y="10" width="80" height="60" style="fill:#112233" onclick="run()" filter="url(#onlyBadFilter)" />
              <circle class="tank" cx="50" cy="40" r="15" filter="url(#mixedFilter)" inkscape:label="hub">
                <animate attributeName="r" from="10" to="20" dur="2s" />
              </circle>
              <text x="50" y="75"><tspan dx="5" dy="-2">TK-01</tspan></text>
            </svg>
            """;

        SanitizeResult result = SvgHmiSanitizer.Sanitize(messyInkscapeSvg, wrapAsWidget: true, widgetName: "TankImport");

        Assert.True(result.RemainingDiagnostics.IsValid,
            string.Join("; ", result.RemainingDiagnostics.Diagnostics.Select(d => $"{d.RuleId}: {d.Message}")));
        Assert.Equal(0, result.RemainingDiagnostics.ErrorCount);

        // Existing inline style (#112233) must win over CSS rule (#4477AA), while CSS stroke:#222222 and stroke-width:3 are merged
        Assert.Contains("fill:#112233", result.SanitizedXml);
        Assert.Contains("stroke:#222222", result.SanitizedXml);
        Assert.Contains("stroke-width:3", result.SanitizedXml);
        // Circle inherits .tank fill:#4477AA
        Assert.Contains("fill:#4477AA", result.SanitizedXml);
        // Allowed feGaussianBlur preserved; disallowed feDropShadow & empty filter stripped
        Assert.Contains("feGaussianBlur", result.SanitizedXml);
        Assert.DoesNotContain("feDropShadow", result.SanitizedXml);
        Assert.DoesNotContain("onlyBadFilter", result.SanitizedXml);
        // ViewBox synthesized & widget header added
        Assert.Contains("viewBox=\"0 0 100 80\"", result.SanitizedXml);
        Assert.Contains("type=\"widget\"", result.SanitizedXml);
        Assert.DoesNotContain("inkscape", result.SanitizedXml);
        Assert.DoesNotContain("onclick", result.SanitizedXml);
        Assert.DoesNotContain("dx=", result.SanitizedXml);
    }

    [Fact]
    public void Linter_HandlesEmptyAndMalformedXmlGracefully()
    {
        Assert.False(SvgHmiLinter.Lint("").IsValid);
        Assert.False(SvgHmiLinter.Lint("<svg><unclosed>").IsValid);
        Assert.False(SvgHmiLinter.Lint("<html/>").IsValid);
    }

    [Fact]
    public void LinterAndSanitizer_CatchAndFix_UnknownNamespaces_PreserveAspectRatio_PerformanceClass_AndMissingHmiValue()
    {
        const string trickySvg = """
            <svg xmlns="http://www.w3.org/2000/svg"
                 xmlns:xhtml="http://www.w3.org/1999/xhtml"
                 xmlns:hmi="http://svg.siemens.com/hmi/"
                 xmlns:hmi-bind="http://svg.siemens.com/hmi/bind/"
                 viewBox="0 0 64 64"
                 preserveAspectRatio="xMidYMid meet">
              <hmi:self type="widget" name="Tricky" performanceClass="ultra" />
              <defs>
                <hmi:localDef name="Tag" type="string" hmi-bind:value="{{ 'P-01' }}" />
              </defs>
              <xhtml:div>disallowed foreign namespace</xhtml:div>
              <rect x="4" y="4" width="56" height="56" fill="#336699" />
              <text x="32" y="32"><hmi:text hmi-bind:value="{{ LocalProps.Tag }}" /></text>
            </svg>
            """;

        LintReport before = SvgHmiLinter.Lint(trickySvg, requireWidgetHeader: true);
        var beforeIds = before.Diagnostics.Select(d => d.RuleId).ToHashSet();
        Assert.Contains("SVGHMI-009", beforeIds); // xhtml namespace & element
        Assert.Contains("SVGHMI-014", beforeIds); // preserveAspectRatio="xMidYMid meet"
        Assert.Contains("SVGHMI-010", beforeIds); // performanceClass="ultra"
        Assert.Contains("SVGHMI-015", beforeIds); // missing value="" on localDef & hmi:text

        SanitizeResult sanitized = SvgHmiSanitizer.Sanitize(trickySvg, wrapAsWidget: true, widgetName: "Tricky");
        Assert.True(sanitized.RemainingDiagnostics.IsValid,
            string.Join("; ", sanitized.RemainingDiagnostics.Diagnostics.Select(d => $"{d.RuleId}: {d.Message}")));
        Assert.Equal(0, sanitized.RemainingDiagnostics.WarningCount);
        Assert.DoesNotContain("xhtml", sanitized.SanitizedXml);
        Assert.Contains("preserveAspectRatio=\"xMidYMid\"", sanitized.SanitizedXml);
        Assert.Contains("performanceClass=\"l\"", sanitized.SanitizedXml);
        Assert.Contains("value=\"\"", sanitized.SanitizedXml);
    }

    [Fact]
    public void Sanitizer_CssInliner_RespectsSpecificity_CompoundClasses_Combinators_AndSkipsAtRules()
    {
        const string cssStressSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
              <style>
                @media screen { rect { fill: #999999; } }
                @font-face { font-family: 'Custom'; }
                .tank { fill: #00FF00; }
                rect { fill: #FF0000; }
                .a.b { stroke: #0000FF; }
                g.body > path { stroke-width: 4; }
                g.body path { fill: #123456; }
                rect:hover { fill: #ABCDEF; }
              </style>
              <rect id="r1" class="tank a b" x="5" y="5" width="40" height="40" />
              <g class="body">
                <path id="p1" d="M 10 10 L 50 50" />
                <g><path id="p2" d="M 20 20 L 60 60" /></g>
              </g>
            </svg>
            """;

        SanitizeResult res = SvgHmiSanitizer.Sanitize(cssStressSvg, wrapAsWidget: true, widgetName: "CssStress");
        Assert.True(res.RemainingDiagnostics.IsValid);

        // Parse sanitized DOM to assert exact per-element resolved styles
        var doc = Core.Rtpu.RtpuSvgSimulator.ParseXmlSafely(res.SanitizedXml);
        string r1Style = doc.Descendants().First(e => e.Attribute("id")?.Value == "r1").Attribute("style")?.Value ?? "";
        string p1Style = doc.Descendants().First(e => e.Attribute("id")?.Value == "p1").Attribute("style")?.Value ?? "";
        string p2Style = doc.Descendants().First(e => e.Attribute("id")?.Value == "p2").Attribute("style")?.Value ?? "";

        // .tank (0,1,0) must beat rect (0,0,1) even though rect appeared later; :hover must not apply; .a.b applies stroke
        Assert.Contains("fill:#00FF00", r1Style);
        Assert.Contains("stroke:#0000FF", r1Style);
        Assert.DoesNotContain("#ABCDEF", r1Style);
        // p1 is direct child of g.body -> gets both g.body > path (stroke-width:4) and g.body path (fill:#123456)
        Assert.Contains("fill:#123456", p1Style);
        Assert.Contains("stroke-width:4", p1Style);
        // p2 is nested grandchild of g.body -> gets descendant fill:#123456, NOT direct-child stroke-width:4
        Assert.Contains("fill:#123456", p2Style);
        Assert.DoesNotContain("stroke-width:4", p2Style);
    }
}

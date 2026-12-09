using System.Xml;
using System.Xml.Linq;
using ScadaGraphics.Core.Rtpu;

namespace ScadaGraphics.Core.SvgHmi;

public enum LintSeverity
{
    Info,
    Warning,
    Error
}

public sealed record LintDiagnostic(
    string RuleId,
    LintSeverity Severity,
    int Line,
    int Column,
    string Message,
    string? ElementName = null,
    string? AttributeName = null,
    bool AutoFixable = false);

public sealed record LintReport(IReadOnlyList<LintDiagnostic> Diagnostics)
{
    public int ErrorCount => Diagnostics.Count(d => d.Severity == LintSeverity.Error);
    public int WarningCount => Diagnostics.Count(d => d.Severity == LintSeverity.Warning);
    public int InfoCount => Diagnostics.Count(d => d.Severity == LintSeverity.Info);
    public bool IsValid => ErrorCount == 0;
}

/// <summary>
/// Validates <c>.svg</c> and <c>.svghmi</c> documents against the exact schema rules of
/// Siemens TIA Portal V20 <c>svghmi.xsd</c>, <c>hmi.xsd</c>, and WinCC Unified / RT Prof V20 runtime limits.
/// </summary>
public static class SvgHmiLinter
{
    public static LintReport Lint(string xml, bool requireWidgetHeader = false)
    {
        var diagnostics = new List<LintDiagnostic>();

        if (string.IsNullOrWhiteSpace(xml))
        {
            diagnostics.Add(new LintDiagnostic("SVGHMI-000", LintSeverity.Error, 1, 1, "Input SVG/SVGHMI XML is empty."));
            return new LintReport(diagnostics);
        }

        XDocument doc;
        try
        {
            doc = RtpuSvgSimulator.ParseXmlSafely(xml);
        }
        catch (XmlException ex)
        {
            diagnostics.Add(new LintDiagnostic("SVGHMI-000", LintSeverity.Error, ex.LineNumber, ex.LinePosition, $"Malformed XML: {ex.Message}"));
            return new LintReport(diagnostics);
        }

        XElement? root = doc.Root;
        if (root is null || root.Name.LocalName != "svg")
        {
            diagnostics.Add(new LintDiagnostic("SVGHMI-000", LintSeverity.Error, 1, 1, "Root element must be <svg>."));
            return new LintReport(diagnostics);
        }

        var (rootLine, rootCol) = GetLineInfo(root);

        if (root.Attribute("viewBox") is null)
        {
            diagnostics.Add(new LintDiagnostic(
                "SVGHMI-013", LintSeverity.Warning, rootLine, rootCol,
                "Root <svg> is missing a viewBox attribute; scaling on WinCC/Ignition screens may distort.",
                "svg", "viewBox", AutoFixable: true));
        }

        XElement? hmiSelf = root.Element(SvgHmiNamespaces.Hmi + "self");
        if (requireWidgetHeader)
        {
            if (hmiSelf is null)
            {
                diagnostics.Add(new LintDiagnostic(
                    "SVGHMI-010", LintSeverity.Error, rootLine, rootCol,
                    "Widget .svghmi is missing required <hmi:self type=\"widget\" ...> element.",
                    "svg", AutoFixable: true));
            }
            else
            {
                string? selfType = hmiSelf.Attribute("type")?.Value;
                if (string.IsNullOrWhiteSpace(selfType))
                {
                    var (sl, sc) = GetLineInfo(hmiSelf);
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-010", LintSeverity.Error, sl, sc,
                        "<hmi:self> is missing the 'type' attribute (expected 'widget' for Dynamic Widgets).",
                        "hmi:self", "type", AutoFixable: true));
                }
            }
        }

        bool hasParamDefs = false;

        foreach (XElement el in root.DescendantsAndSelf())
        {
            var (line, col) = GetLineInfo(el);
            string local = el.Name.LocalName;
            XNamespace ns = el.Name.Namespace;

            // Check element allowlist
            if (!SvgHmiNamespaces.IsAllowedNamespace(ns))
            {
                string label = SvgHmiNamespaces.IsEditorProprietaryNamespace(ns)
                    ? "Editor-proprietary"
                    : "Non-SVG/non-HMI";
                diagnostics.Add(new LintDiagnostic(
                    "SVGHMI-009", LintSeverity.Error, line, col,
                    $"{label} element <{el.Name.LocalName}> from namespace '{ns.NamespaceName}' is rejected by WinCC svghmi.xsd.",
                    local, AutoFixable: true));
            }
            else if (SvgHmiNamespaces.IsHmiNamespace(ns))
            {
                if (ns == SvgHmiNamespaces.Hmi && !SvgHmiNamespaces.AllowedHmiElements.Contains(local))
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-005", LintSeverity.Error, line, col,
                        $"Unknown <hmi:{local}> element is not defined in Siemens hmi.xsd.",
                        $"hmi:{local}"));
                }

                if (ns == SvgHmiNamespaces.Hmi && local == "self")
                {
                    string? perf = el.Attribute("performanceClass")?.Value;
                    if (!string.IsNullOrWhiteSpace(perf) &&
                        !perf.Equals("s", StringComparison.OrdinalIgnoreCase) &&
                        !perf.Equals("m", StringComparison.OrdinalIgnoreCase) &&
                        !perf.Equals("l", StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(new LintDiagnostic(
                            "SVGHMI-010", LintSeverity.Error, line, col,
                            $"Invalid <hmi:self performanceClass=\"{perf}\">. Siemens hmi.xsd allows only 's', 'm', or 'l'.",
                            "hmi:self", "performanceClass", AutoFixable: true));
                    }
                }

                if (ns == SvgHmiNamespaces.Hmi && (local == "localDef" || local == "text"))
                {
                    if (el.Attribute("value") is null)
                    {
                        diagnostics.Add(new LintDiagnostic(
                            "SVGHMI-015", LintSeverity.Warning, line, col,
                            $"<hmi:{local}> is missing fallback attribute 'value' (required by Siemens Portal V20 hmi.xsd even when hmi-bind:value is set).",
                            $"hmi:{local}", "value", AutoFixable: true));
                    }
                }

                if (ns == SvgHmiNamespaces.Hmi && local == "paramDef")
                {
                    hasParamDefs = true;
                    string? pType = el.Attribute("type")?.Value;
                    string? pName = el.Attribute("name")?.Value;
                    if (string.Equals(pType, "Enum", StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(new LintDiagnostic(
                            "SVGHMI-RTPROF-001", LintSeverity.Warning, line, col,
                            $"<hmi:paramDef name=\"{pName}\" type=\"Enum\">: WinCC RT Professional V20 treats Enum parameter types as plain string. Prefer 'number' or 'string' for cross-target compatibility.",
                            "hmi:paramDef", "type"));
                    }
                }
            }
            else if (ns == SvgHmiNamespaces.Svg || ns == XNamespace.None)
            {
                if (local == "style")
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-001", LintSeverity.Error, line, col,
                        "Disallowed <style> element. Siemens svghmi.xsd forbids <style> blocks (use inline style=\"...\" or presentation attributes).",
                        "style", AutoFixable: true));
                }
                else if (local == "script")
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-002", LintSeverity.Error, line, col,
                        "Disallowed <script> element. JavaScript execution inside .svghmi is forbidden.",
                        "script", AutoFixable: true));
                }
                else if (local == "foreignObject")
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-003", LintSeverity.Error, line, col,
                        "Disallowed <foreignObject> element is rejected by Siemens svghmi.xsd.",
                        "foreignObject", AutoFixable: true));
                }
                else if (SvgHmiNamespaces.SmilAnimationElements.Contains(local))
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-004", LintSeverity.Error, line, col,
                        $"Disallowed SMIL animation element <{local}>. Use hmi-bind:* expressions instead.",
                        local, AutoFixable: true));
                }
                else if (!SvgHmiNamespaces.AllowedSvgElements.Contains(local))
                {
                    string extra = local.StartsWith("fe", StringComparison.Ordinal)
                        ? " Siemens svghmi.xsd allows only 4 filter primitives: feColorMatrix, feComposite, feGaussianBlur, feOffset."
                        : string.Empty;
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-005", LintSeverity.Error, line, col,
                        $"Disallowed SVG element <{local}> not present in Siemens Portal V20 svghmi.xsd.{extra}",
                        local, AutoFixable: true));
                }
            }

            // Check attributes
            foreach (XAttribute attr in el.Attributes())
            {
                if (attr.IsNamespaceDeclaration)
                {
                    XNamespace declaredNs = XNamespace.Get(attr.Value);
                    if (!SvgHmiNamespaces.IsAllowedNamespace(declaredNs))
                    {
                        diagnostics.Add(new LintDiagnostic(
                            "SVGHMI-009", LintSeverity.Error, line, col,
                            $"Non-SVG/non-HMI XML namespace declaration '{attr.Name.LocalName}=\"{attr.Value}\"' is rejected by WinCC svghmi.xsd.",
                            local, attr.Name.LocalName, AutoFixable: true));
                    }
                    continue;
                }

                string aName = attr.Name.LocalName;
                XNamespace aNs = attr.Name.Namespace;

                if (!SvgHmiNamespaces.IsAllowedNamespace(aNs))
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-009", LintSeverity.Error, line, col,
                        $"Disallowed attribute '{aName}' from namespace '{aNs.NamespaceName}' is rejected by WinCC svghmi.xsd.",
                        local, aName, AutoFixable: true));
                    continue;
                }

                if (aNs == XNamespace.None && aName == "preserveAspectRatio")
                {
                    string par = attr.Value.Trim();
                    if (!SvgHmiNamespaces.AllowedPreserveAspectRatioValues.Contains(par))
                    {
                        diagnostics.Add(new LintDiagnostic(
                            "SVGHMI-014", LintSeverity.Error, line, col,
                            $"Invalid preserveAspectRatio=\"{attr.Value}\" on <{local}>. Siemens Portal V20 svghmi.xsd requires a single token (e.g. 'xMidYMid' or 'none', not 'xMidYMid meet').",
                            local, "preserveAspectRatio", AutoFixable: true));
                    }
                }
                else if (aNs == XNamespace.None && aName == "class")
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-006", LintSeverity.Error, line, col,
                        $"Disallowed 'class' attribute on <{local}>. Siemens svghmi.xsd prohibits CSS classes; inline styling into 'style' or presentation attributes.",
                        local, "class", AutoFixable: true));
                }
                else if (local == "tspan" && aNs == XNamespace.None && (aName == "dx" || aName == "dy"))
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-007", LintSeverity.Error, line, col,
                        $"Disallowed attribute '{aName}' on <tspan>. Siemens svghmi.xsd explicitly disables tspan/@dx and tspan/@dy (HMIDISABLED).",
                        "tspan", aName, AutoFixable: true));
                }
                else if (aNs == XNamespace.None && aName.StartsWith("on", StringComparison.OrdinalIgnoreCase) && aName.Length > 2)
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-008", LintSeverity.Error, line, col,
                        $"Disallowed DOM event handler attribute '{aName}' on <{local}>. Use hmi-event:* instead.",
                        local, aName, AutoFixable: true));
                }
                else if ((aName == "href" && (aNs == XNamespace.None || aNs == SvgHmiNamespaces.Xlink)) &&
                         (attr.Value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          attr.Value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    diagnostics.Add(new LintDiagnostic(
                        "SVGHMI-012", LintSeverity.Warning, line, col,
                        $"External URL reference '{attr.Value}' will fail in offline SCADA/HMI runtimes.",
                        local, aName));
                }
                else if (aNs == SvgHmiNamespaces.HmiBind || aNs == SvgHmiNamespaces.HmiBindXlink ||
                         (aNs == SvgHmiNamespaces.Hmi && aName == "if"))
                {
                    ValidateBindingExpression(attr.Value, line, col, local, aName, diagnostics);
                }
            }
        }

        if (hmiSelf is not null && hasParamDefs)
        {
            var (sl, sc) = GetLineInfo(hmiSelf);
            diagnostics.Add(new LintDiagnostic(
                "SVGHMI-RTPROF-002", LintSeverity.Info, sl, sc,
                "RT Prof V20 Note: Dynamic SVG widget properties work on screens (Tools -> Dynamic widgets) but cannot be directly interfaced on RT Professional Faceplates; export a multi-state Graphic List pack when targeting Faceplates.",
                "hmi:self"));
        }

        return new LintReport(diagnostics);
    }

    private static void ValidateBindingExpression(
        string value, int line, int col, string elName, string attrName, List<LintDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            diagnostics.Add(new LintDiagnostic(
                "SVGHMI-011", LintSeverity.Error, line, col,
                $"Empty RTPU binding expression on <{elName} {attrName}>.",
                elName, attrName));
            return;
        }

        try
        {
            string trimmed = value.Trim();
            if (trimmed.Contains("{{", StringComparison.Ordinal) &&
                !(trimmed.StartsWith("{{", StringComparison.Ordinal) && trimmed.EndsWith("}}", StringComparison.Ordinal) &&
                  trimmed.IndexOf("}}", 2, StringComparison.Ordinal) == trimmed.Length - 2))
            {
                // Mixed template with multiple {{ ... }} blocks
                int i = 0;
                while (i < trimmed.Length)
                {
                    int start = trimmed.IndexOf("{{", i, StringComparison.Ordinal);
                    if (start < 0) break;
                    int end = trimmed.IndexOf("}}", start + 2, StringComparison.Ordinal);
                    if (end < 0)
                        throw new RtpuExpressionException("Unclosed '{{' expression block.", start);
                    string inner = trimmed.Substring(start + 2, end - (start + 2));
                    RtpuExpressionEngine.ValidateSyntax(inner);
                    i = end + 2;
                }
            }
            else
            {
                RtpuExpressionEngine.ValidateSyntax(trimmed);
            }
        }
        catch (RtpuExpressionException ex)
        {
            diagnostics.Add(new LintDiagnostic(
                "SVGHMI-011", LintSeverity.Error, line, col,
                $"Invalid RTPU binding on <{elName} {attrName}>: {ex.Message}",
                elName, attrName));
        }
    }

    private static (int Line, int Col) GetLineInfo(XObject obj)
    {
        if (obj is IXmlLineInfo info && info.HasLineInfo())
            return (info.LineNumber, info.LinePosition);
        return (1, 1);
    }
}

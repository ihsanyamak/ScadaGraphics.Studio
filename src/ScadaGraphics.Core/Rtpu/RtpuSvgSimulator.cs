using System.Xml;
using System.Xml.Linq;
using ScadaGraphics.Core.SvgHmi;

namespace ScadaGraphics.Core.Rtpu;

/// <summary>
/// Offline Siemens WebRTPU DOM evaluator. Evaluates <c>&lt;hmi:paramDef&gt;</c>,
/// <c>&lt;hmi:localDef&gt;</c>, <c>hmi:if</c>, <c>hmi-bind:*</c>, and <c>&lt;hmi:text&gt;</c>
/// against caller-supplied simulation values and emits a clean, standard SVG 1.1 document
/// suitable for SkiaSharp rasterization, MS-EMF export, or Ignition/Web display.
/// </summary>
public static class RtpuSvgSimulator
{
    public static string EvaluateToStandardSvg(
        string svgHmiXml,
        IReadOnlyDictionary<string, RtpuValue>? paramOverrides = null,
        IReadOnlyDictionary<string, RtpuValue>? hmiProps = null,
        RtpuScope? outScope = null)
    {
        XDocument doc = ParseXmlSafely(svgHmiXml);
        XElement root = doc.Root ?? throw new InvalidDataException("SVG/SVGHMI document has no root element.");

        RtpuScope scope = outScope ?? new RtpuScope();

        if (hmiProps is not null)
        {
            foreach (var kv in hmiProps)
                scope.HmiProps[kv.Key] = kv.Value;
        }

        // Extract viewBox dimensions into Layout scope
        var vb = root.Attribute("viewBox")?.Value;
        if (!string.IsNullOrWhiteSpace(vb))
        {
            string[] parts = vb.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 &&
                double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double w) &&
                double.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double h))
            {
                scope.Layout["ActualWidth"] = RtpuValue.FromNumber(w);
                scope.Layout["ActualHeight"] = RtpuValue.FromNumber(h);
            }
        }

        // 1. Load <hmi:paramDef> defaults
        var paramTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement paramDef in root.Descendants(SvgHmiNamespaces.Hmi + "paramDef"))
        {
            string? name = paramDef.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                continue;
            string type = paramDef.Attribute("type")?.Value ?? "string";
            string defVal = paramDef.Attribute("default")?.Value ?? string.Empty;
            paramTypes[name] = type;
            scope.ParamProps[name] = RtpuValue.ParseTyped(defVal, type);
        }

        // Apply caller overrides
        if (paramOverrides is not null)
        {
            foreach (var kv in paramOverrides)
                scope.ParamProps[kv.Key] = kv.Value;
        }

        // 2. Evaluate <hmi:localDef> in document order
        foreach (XElement localDef in root.Descendants(SvgHmiNamespaces.Hmi + "localDef"))
        {
            string? name = localDef.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            string type = localDef.Attribute("type")?.Value ?? "string";
            string? bindVal = localDef.Attribute(SvgHmiNamespaces.HmiBind + "value")?.Value;
            string? staticVal = localDef.Attribute("value")?.Value;

            if (!string.IsNullOrWhiteSpace(bindVal))
            {
                scope.LocalProps[name] = RtpuExpressionEngine.Evaluate(bindVal, scope);
            }
            else if (staticVal is not null)
            {
                scope.LocalProps[name] = RtpuValue.ParseTyped(staticVal, type);
            }
        }

        // 3. Evaluate DOM recursively
        EvaluateElementTree(root, scope);

        // 4. Strip HMI-only elements, HMI namespace declarations, and DOCTYPE
        StripHmiArtifacts(doc, root);

        return doc.ToString(SaveOptions.None);
    }

    public static XDocument ParseXmlSafely(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            IgnoreWhitespace = false
        };
        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, settings);
        return XDocument.Load(reader, LoadOptions.SetLineInfo);
    }

    private static void EvaluateElementTree(XElement element, RtpuScope scope)
    {
        // Evaluate hmi:if on children before descending so false subtrees are dropped cleanly
        var children = element.Elements().ToList();
        foreach (XElement child in children)
        {
            XAttribute? hmiIfAttr = child.Attribute(SvgHmiNamespaces.Hmi + "if");
            if (hmiIfAttr is not null)
            {
                RtpuValue cond = RtpuExpressionEngine.Evaluate(hmiIfAttr.Value, scope);
                hmiIfAttr.Remove();
                if (!cond.AsBoolean())
                {
                    child.Remove();
                    continue;
                }
            }

            // Evaluate <hmi:text> inside <text>
            if (child.Name == SvgHmiNamespaces.Hmi + "text")
            {
                string? bindVal = child.Attribute(SvgHmiNamespaces.HmiBind + "value")?.Value;
                string? staticVal = child.Attribute("value")?.Value;
                string resolved = !string.IsNullOrWhiteSpace(bindVal)
                    ? RtpuExpressionEngine.Evaluate(bindVal, scope).AsString()
                    : (staticVal ?? string.Empty);

                child.ReplaceWith(new XText(resolved));
                continue;
            }

            EvaluateBindingsOnElement(child, scope);
            EvaluateElementTree(child, scope);
        }

        EvaluateBindingsOnElement(element, scope);
    }

    private static void EvaluateBindingsOnElement(XElement element, RtpuScope scope)
    {
        var bindAttrs = element.Attributes()
            .Where(a => a.Name.Namespace == SvgHmiNamespaces.HmiBind ||
                        a.Name.Namespace == SvgHmiNamespaces.HmiBindXlink)
            .ToList();

        foreach (XAttribute attr in bindAttrs)
        {
            RtpuValue evaluated = RtpuExpressionEngine.Evaluate(attr.Value, scope);
            string resolved = evaluated.AsString();

            XName targetName = attr.Name.Namespace == SvgHmiNamespaces.HmiBindXlink
                ? SvgHmiNamespaces.Xlink + attr.Name.LocalName
                : XName.Get(attr.Name.LocalName);

            element.SetAttributeValue(targetName, resolved);
            attr.Remove();
        }
    }

    private static void StripHmiArtifacts(XDocument doc, XElement root)
    {
        doc.DocumentType?.Remove();

        var hmiElements = root.Descendants()
            .Where(e => IsHmiNamespace(e.Name.Namespace))
            .ToList();
        foreach (XElement el in hmiElements)
            el.Remove();

        foreach (XElement el in root.DescendantsAndSelf())
        {
            var hmiAttrs = el.Attributes()
                .Where(a => IsHmiNamespace(a.Name.Namespace) ||
                            (a.IsNamespaceDeclaration && IsHmiNamespace(XNamespace.Get(a.Value))))
                .ToList();
            foreach (XAttribute a in hmiAttrs)
                a.Remove();
        }
    }

    private static bool IsHmiNamespace(XNamespace ns)
    {
        string uri = ns.NamespaceName;
        return uri.StartsWith("http://svg.siemens.com/hmi", StringComparison.OrdinalIgnoreCase);
    }
}

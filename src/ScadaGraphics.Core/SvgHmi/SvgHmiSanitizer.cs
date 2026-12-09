using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ScadaGraphics.Core.Rtpu;

namespace ScadaGraphics.Core.SvgHmi;

public sealed record SanitizeResult(
    string SanitizedXml,
    IReadOnlyList<string> ChangesApplied,
    LintReport RemainingDiagnostics);

/// <summary>
/// Imports and automatically sanitizes external Inkscape, Adobe Illustrator, or legacy SVG/SVGHMI files
/// so they pass Siemens TIA Portal V20 <c>svghmi.xsd</c> validation cleanly:
/// <list type="bullet">
///   <item>Inlines CSS rules from <c>&lt;style&gt;</c> (with full CSS specificity, compound classes, child/descendant combinators) into inline <c>style="..."</c> and strips <c>class</c>.</item>
///   <item>Strips <c>&lt;script&gt;</c>, <c>&lt;foreignObject&gt;</c>, SMIL animations, <c>&lt;metadata&gt;</c>, DOM <c>on*</c> handlers, and non-SVG/non-HMI namespaces (Inkscape, Sodipodi, Adobe, XHTML, RDF, etc.).</item>
///   <item>Removes forbidden filter primitives (e.g. <c>feDropShadow</c>) while preserving the 4 Siemens-allowed primitives (<c>feColorMatrix</c>, <c>feComposite</c>, <c>feGaussianBlur</c>, <c>feOffset</c>).</item>
///   <item>Normalizes <c>preserveAspectRatio</c> to Portal V20 single-token syntax, repairs missing <c>value=""</c> on <c>&lt;hmi:localDef&gt;</c>/<c>&lt;hmi:text&gt;</c>, and converts/strips forbidden <c>tspan/@dx</c> &amp; <c>tspan/@dy</c>.</item>
///   <item>Optionally upgrades plain <c>.svg</c> into a Siemens <c>type="widget"</c> <c>.svghmi</c>.</item>
/// </list>
/// </summary>
public static partial class SvgHmiSanitizer
{
    public static SanitizeResult Sanitize(
        string xml,
        bool wrapAsWidget = false,
        string? widgetName = null,
        SvgHmiDtdVersion dtdVersion = SvgHmiDtdVersion.Svg14)
    {
        var changes = new List<string>();
        XDocument doc = RtpuSvgSimulator.ParseXmlSafely(xml);
        XElement root = doc.Root ?? throw new InvalidDataException("SVG document has no root element.");

        // 1. Collect CSS rules from <style> elements and inline them using CSS specificity
        var cssRules = new List<CssRule>();
        var styleElements = root.Descendants()
            .Where(e => e.Name.LocalName == "style" && (e.Name.Namespace == SvgHmiNamespaces.Svg || e.Name.Namespace == XNamespace.None))
            .ToList();

        foreach (XElement styleEl in styleElements)
        {
            ParseCssBlock(styleEl.Value, cssRules);
            styleEl.Remove();
            changes.Add("Removed <style> block and parsed CSS rules for inlining.");
        }

        if (cssRules.Count > 0)
        {
            int inlinedCount = InlineCssRules(root, cssRules);
            if (inlinedCount > 0)
                changes.Add($"Inlined CSS declarations onto {inlinedCount} SVG element(s).");
        }

        // 2. Remove forbidden elements (preserving 4 allowed filter primitives and allowed HMI elements)
        var toRemove = new List<XElement>();
        foreach (XElement el in root.Descendants())
        {
            string local = el.Name.LocalName;
            XNamespace ns = el.Name.Namespace;

            if (!SvgHmiNamespaces.IsAllowedNamespace(ns))
            {
                toRemove.Add(el);
                continue;
            }

            if (SvgHmiNamespaces.IsHmiNamespace(ns))
                continue;

            if (ns == SvgHmiNamespaces.Svg || ns == XNamespace.None)
            {
                if (local == "script" || local == "foreignObject" ||
                    SvgHmiNamespaces.SmilAnimationElements.Contains(local) ||
                    !SvgHmiNamespaces.AllowedSvgElements.Contains(local))
                {
                    toRemove.Add(el);
                }
            }
        }

        foreach (XElement el in toRemove)
        {
            if (el.Parent is not null)
            {
                changes.Add($"Removed disallowed element <{el.Name.LocalName}>.");
                el.Remove();
            }
        }

        // Prune empty <filter> elements left behind after stripping disallowed fe* primitives
        var emptyFilters = root.Descendants()
            .Where(e => e.Name.LocalName == "filter" && !e.HasElements)
            .ToList();
        foreach (XElement ef in emptyFilters)
        {
            string? fid = ef.Attribute("id")?.Value;
            ef.Remove();
            changes.Add($"Removed empty <filter id=\"{fid}\"> after pruning disallowed primitives.");
            if (!string.IsNullOrWhiteSpace(fid))
            {
                string filterRef = $"url(#{fid})";
                foreach (XElement referencing in root.DescendantsAndSelf())
                {
                    XAttribute? fa = referencing.Attribute("filter");
                    if (fa is not null && fa.Value.Contains(filterRef, StringComparison.Ordinal))
                        fa.Remove();
                }
            }
        }

        // 3. Clean disallowed attributes & repair Portal V20 XSD attribute constraints
        int strippedClass = 0, strippedForeignAttr = 0, strippedOnAttr = 0, fixedTspan = 0, fixedPar = 0, fixedHmiAttr = 0;

        foreach (XElement el in root.DescendantsAndSelf())
        {
            var attrs = el.Attributes().ToList();
            foreach (XAttribute attr in attrs)
            {
                if (attr.IsNamespaceDeclaration)
                {
                    if (!SvgHmiNamespaces.IsAllowedNamespace(XNamespace.Get(attr.Value)))
                    {
                        attr.Remove();
                        strippedForeignAttr++;
                    }
                    continue;
                }

                string aName = attr.Name.LocalName;
                XNamespace aNs = attr.Name.Namespace;

                if (!SvgHmiNamespaces.IsAllowedNamespace(aNs))
                {
                    attr.Remove();
                    strippedForeignAttr++;
                }
                else if (aNs == XNamespace.None && aName == "class")
                {
                    attr.Remove();
                    strippedClass++;
                }
                else if (aNs == XNamespace.None && aName == "preserveAspectRatio")
                {
                    string par = attr.Value.Trim();
                    if (!SvgHmiNamespaces.AllowedPreserveAspectRatioValues.Contains(par))
                    {
                        string firstToken = par.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "xMidYMid";
                        string normalized = SvgHmiNamespaces.AllowedPreserveAspectRatioValues.Contains(firstToken) ? firstToken : "xMidYMid";
                        attr.Value = normalized;
                        fixedPar++;
                    }
                }
                else if (aNs == XNamespace.None && aName.StartsWith("on", StringComparison.OrdinalIgnoreCase) && aName.Length > 2)
                {
                    attr.Remove();
                    strippedOnAttr++;
                }
                else if (el.Name.LocalName == "tspan" && aNs == XNamespace.None && (aName == "dx" || aName == "dy"))
                {
                    FoldOrStripTspanOffset(el, attr);
                    fixedTspan++;
                }
            }

            if (el.Name == SvgHmiNamespaces.Hmi + "self")
            {
                XAttribute? perf = el.Attribute("performanceClass");
                if (perf is not null &&
                    !perf.Value.Equals("s", StringComparison.OrdinalIgnoreCase) &&
                    !perf.Value.Equals("m", StringComparison.OrdinalIgnoreCase) &&
                    !perf.Value.Equals("l", StringComparison.OrdinalIgnoreCase))
                {
                    perf.Value = "l";
                    fixedHmiAttr++;
                }
            }
            else if (el.Name == SvgHmiNamespaces.Hmi + "localDef" || el.Name == SvgHmiNamespaces.Hmi + "text")
            {
                if (el.Attribute("value") is null)
                {
                    el.SetAttributeValue("value", string.Empty);
                    fixedHmiAttr++;
                }
            }
        }

        if (strippedClass > 0) changes.Add($"Stripped {strippedClass} 'class' attribute(s).");
        if (strippedForeignAttr > 0) changes.Add($"Stripped {strippedForeignAttr} non-SVG/editor attribute(s)/namespace(s).");
        if (strippedOnAttr > 0) changes.Add($"Stripped {strippedOnAttr} DOM event handler attribute(s).");
        if (fixedTspan > 0) changes.Add($"Removed/folded {fixedTspan} disallowed <tspan> dx/dy attribute(s).");
        if (fixedPar > 0) changes.Add($"Normalized {fixedPar} preserveAspectRatio attribute(s) to Portal V20 single-token syntax.");
        if (fixedHmiAttr > 0) changes.Add($"Repaired {fixedHmiAttr} required <hmi:*> attribute(s).");

        // 4. Ensure viewBox exists
        if (root.Attribute("viewBox") is null)
        {
            double w = ParseLength(root.Attribute("width")?.Value, 128);
            double h = ParseLength(root.Attribute("height")?.Value, 128);
            root.SetAttributeValue("viewBox", $"0 0 {w.ToString("0.###", CultureInfo.InvariantCulture)} {h.ToString("0.###", CultureInfo.InvariantCulture)}");
            changes.Add($"Synthesized missing viewBox=\"0 0 {w} {h}\".");
        }

        // 5. Optional upgrade to Siemens type="widget" .svghmi
        if (wrapAsWidget)
        {
            EnsureWidgetHeader(doc, root, widgetName ?? "ImportedWidget", dtdVersion, changes);
        }

        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.Append(doc.ToString(SaveOptions.None));
        string resultXml = sb.ToString();

        LintReport report = SvgHmiLinter.Lint(resultXml, requireWidgetHeader: wrapAsWidget);
        return new SanitizeResult(resultXml, changes, report);
    }

    private static void EnsureWidgetHeader(
        XDocument doc, XElement root, string widgetName, SvgHmiDtdVersion dtdVersion, List<string> changes)
    {
        if (doc.DocumentType is null)
        {
            doc.AddFirst(new XDocumentType("svg", SvgHmiNamespaces.PublicId, SvgHmiNamespaces.GetSystemDtdUrl(dtdVersion), null));
            changes.Add($"Added Siemens {dtdVersion} DOCTYPE header.");
        }

        EnsureXmlns(root, "xlink", SvgHmiNamespaces.Xlink.NamespaceName);
        EnsureXmlns(root, "hmi", SvgHmiNamespaces.Hmi.NamespaceName);
        EnsureXmlns(root, "hmi-bind", SvgHmiNamespaces.HmiBind.NamespaceName);
        EnsureXmlns(root, "hmi-event", SvgHmiNamespaces.HmiEvent.NamespaceName);
        EnsureXmlns(root, "hmi-element", SvgHmiNamespaces.HmiElement.NamespaceName);
        EnsureXmlns(root, "hmi-feature", SvgHmiNamespaces.HmiFeature.NamespaceName);
        EnsureXmlns(root, "hmi-flex", SvgHmiNamespaces.HmiFlex.NamespaceName);

        if (root.Element(SvgHmiNamespaces.Hmi + "self") is null)
        {
            string safeName = Regex.Replace(widgetName, @"[^A-Za-z0-9_\.\-]", "_");
            XElement selfEl = new(SvgHmiNamespaces.Hmi + "self",
                new XAttribute("type", "widget"),
                new XAttribute("displayName", widgetName),
                new XAttribute("name", safeName),
                new XAttribute("version", "1.0.0"),
                new XAttribute("performanceClass", "l"),
                new XElement(SvgHmiNamespaces.Hmi + "paramDef",
                    new XAttribute("name", "BasicColor"),
                    new XAttribute("type", "HmiColor"),
                    new XAttribute("default", "0xFF98A2AD")),
                new XElement(SvgHmiNamespaces.Hmi + "paramDef",
                    new XAttribute("name", "Rotation"),
                    new XAttribute("type", "number"),
                    new XAttribute("default", "0")));
            root.AddFirst(selfEl);
            changes.Add("Injected <hmi:self type=\"widget\"> header with default BasicColor/Rotation parameters.");
        }
    }

    private static void EnsureXmlns(XElement root, string prefix, string uri)
    {
        XName name = XNamespace.Xmlns + prefix;
        if (root.Attribute(name) is null)
            root.SetAttributeValue(name, uri);
    }

    private static void FoldOrStripTspanOffset(XElement tspan, XAttribute offsetAttr)
    {
        string targetCoord = offsetAttr.Name.LocalName == "dx" ? "x" : "y";
        if (double.TryParse(offsetAttr.Value.Replace("px", "", StringComparison.OrdinalIgnoreCase).Trim(),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double delta) &&
            tspan.Attribute(targetCoord) is null)
        {
            string? parentVal = tspan.Parent?.Attribute(targetCoord)?.Value;
            if (double.TryParse(parentVal?.Replace("px", "", StringComparison.OrdinalIgnoreCase).Trim(),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out double baseVal))
            {
                tspan.SetAttributeValue(targetCoord, (baseVal + delta).ToString("0.###", CultureInfo.InvariantCulture));
            }
        }
        offsetAttr.Remove();
    }

    // --- CSS Parser & Specificity-Ordered Selector Matcher ---

    private enum CssCombinator { None, Descendant, Child }

    private sealed record SimpleSelector(string? Tag, string? Id, List<string> Classes, bool Unsupported);

    private sealed record SelectorSegment(SimpleSelector Simple, CssCombinator CombinatorToNext);

    private sealed record CssRule(
        List<SelectorSegment> Chain,
        Dictionary<string, string> Declarations,
        int IdSpec,
        int ClassSpec,
        int TagSpec,
        int SourceOrder);

    private static void ParseCssBlock(string css, List<CssRule> rules)
    {
        string s = CssCommentRegex().Replace(css, string.Empty);
        int i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i >= s.Length) break;

            // Skip @-rules (@media, @keyframes, @font-face, @import, @charset) safely with balanced braces
            if (s[i] == '@')
            {
                while (i < s.Length && s[i] != ';' && s[i] != '{') i++;
                if (i < s.Length && s[i] == ';')
                {
                    i++;
                }
                else if (i < s.Length && s[i] == '{')
                {
                    int depth = 1;
                    i++;
                    while (i < s.Length && depth > 0)
                    {
                        if (s[i] == '{') depth++;
                        else if (s[i] == '}') depth--;
                        i++;
                    }
                }
                continue;
            }

            int selStart = i;
            while (i < s.Length && s[i] != '{' && s[i] != '}') i++;
            if (i >= s.Length || s[i] != '{')
            {
                i++;
                continue;
            }

            string selectorGroup = s[selStart..i].Trim();
            i++; // consume '{'
            int bodyStart = i;
            int bodyDepth = 1;
            while (i < s.Length && bodyDepth > 0)
            {
                if (s[i] == '{') bodyDepth++;
                else if (s[i] == '}') bodyDepth--;
                if (bodyDepth > 0) i++;
            }
            string body = s[bodyStart..i].Trim();
            if (i < s.Length && s[i] == '}') i++;

            var decls = ParseStyleDeclarations(body);
            if (decls.Count == 0) continue;

            foreach (string rawSel in selectorGroup.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                List<SelectorSegment>? chain = ParseSelectorChain(rawSel.Trim());
                if (chain is null || chain.Count == 0) continue;

                int idSpec = 0, clsSpec = 0, tagSpec = 0;
                foreach (SelectorSegment seg in chain)
                {
                    if (seg.Simple.Id is not null) idSpec++;
                    clsSpec += seg.Simple.Classes.Count;
                    if (seg.Simple.Tag is not null) tagSpec++;
                }

                rules.Add(new CssRule(chain, decls, idSpec, clsSpec, tagSpec, rules.Count));
            }
        }
    }

    private static List<SelectorSegment>? ParseSelectorChain(string selector)
    {
        if (string.IsNullOrWhiteSpace(selector))
            return null;

        // Tokenize around '>' and whitespace combinators
        var parts = new List<(string Token, CssCombinator Comb)>();
        int i = 0;
        while (i < selector.Length)
        {
            while (i < selector.Length && char.IsWhiteSpace(selector[i])) i++;
            if (i >= selector.Length) break;

            int start = i;
            while (i < selector.Length && !char.IsWhiteSpace(selector[i]) && selector[i] != '>')
                i++;

            string tok = selector[start..i];
            if (string.IsNullOrEmpty(tok))
                return null;

            while (i < selector.Length && char.IsWhiteSpace(selector[i])) i++;

            CssCombinator comb = CssCombinator.None;
            if (i < selector.Length)
            {
                if (selector[i] == '>')
                {
                    comb = CssCombinator.Child;
                    i++;
                }
                else
                {
                    comb = CssCombinator.Descendant;
                }
            }

            parts.Add((tok, comb));
        }

        if (parts.Count == 0)
            return null;

        var chain = new List<SelectorSegment>(parts.Count);
        foreach (var (tok, comb) in parts)
        {
            SimpleSelector simple = ParseSimpleSelector(tok);
            if (simple.Unsupported)
                return null;
            chain.Add(new SelectorSegment(simple, comb));
        }
        return chain;
    }

    private static SimpleSelector ParseSimpleSelector(string token)
    {
        // Reject pseudo-classes (:hover), attribute selectors ([...]), or sibling combinators (+, ~)
        if (token.Contains(':') || token.Contains('[') || token.Contains('+') || token.Contains('~'))
            return new SimpleSelector(null, null, [], Unsupported: true);

        if (token == "*")
            return new SimpleSelector(null, null, [], Unsupported: false);

        string? tag = null;
        string? id = null;
        var classes = new List<string>();

        int i = 0;
        if (i < token.Length && token[i] != '.' && token[i] != '#')
        {
            int start = i;
            while (i < token.Length && token[i] != '.' && token[i] != '#') i++;
            string t = token[start..i];
            if (t != "*")
                tag = t;
        }

        while (i < token.Length)
        {
            char prefix = token[i++];
            int start = i;
            while (i < token.Length && token[i] != '.' && token[i] != '#') i++;
            string ident = token[start..i];
            if (string.IsNullOrEmpty(ident))
                return new SimpleSelector(null, null, [], Unsupported: true);

            if (prefix == '#')
                id = ident;
            else if (prefix == '.')
                classes.Add(ident);
        }

        return new SimpleSelector(tag, id, classes, Unsupported: false);
    }

    private static int InlineCssRules(XElement root, List<CssRule> rules)
    {
        int count = 0;
        foreach (XElement el in root.DescendantsAndSelf())
        {
            var matchingRules = new List<CssRule>();
            foreach (CssRule rule in rules)
            {
                if (MatchesSelectorChain(el, rule.Chain, rule.Chain.Count - 1))
                    matchingRules.Add(rule);
            }

            if (matchingRules.Count == 0)
                continue;

            // Sort ascending by CSS specificity (ID, Class, Tag, SourceOrder) so higher specificity wins
            matchingRules.Sort((a, b) =>
            {
                int cmp = a.IdSpec.CompareTo(b.IdSpec);
                if (cmp != 0) return cmp;
                cmp = a.ClassSpec.CompareTo(b.ClassSpec);
                if (cmp != 0) return cmp;
                cmp = a.TagSpec.CompareTo(b.TagSpec);
                if (cmp != 0) return cmp;
                return a.SourceOrder.CompareTo(b.SourceOrder);
            });

            var matched = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (CssRule rule in matchingRules)
            {
                foreach (var kv in rule.Declarations)
                    matched[kv.Key] = kv.Value;
            }

            // Existing inline style has highest priority over stylesheet rules
            XAttribute? existingStyle = el.Attribute("style");
            if (existingStyle is not null)
            {
                foreach (var kv in ParseStyleDeclarations(existingStyle.Value))
                    matched[kv.Key] = kv.Value;
            }

            string merged = string.Join(";", matched.Select(kv => $"{kv.Key}:{kv.Value}"));
            el.SetAttributeValue("style", merged);
            count++;
        }
        return count;
    }

    private static bool MatchesSelectorChain(XElement el, List<SelectorSegment> chain, int index)
    {
        if (!MatchesSimple(el, chain[index].Simple))
            return false;

        if (index == 0)
            return true;

        CssCombinator comb = chain[index - 1].CombinatorToNext;
        if (comb == CssCombinator.Child)
        {
            return el.Parent is not null && MatchesSelectorChain(el.Parent, chain, index - 1);
        }

        // Descendant combinator
        XElement? ancestor = el.Parent;
        while (ancestor is not null)
        {
            if (MatchesSelectorChain(ancestor, chain, index - 1))
                return true;
            ancestor = ancestor.Parent;
        }
        return false;
    }

    private static bool MatchesSimple(XElement el, SimpleSelector sel)
    {
        if (sel.Tag is not null && !string.Equals(el.Name.LocalName, sel.Tag, StringComparison.Ordinal))
            return false;

        if (sel.Id is not null && !string.Equals(el.Attribute("id")?.Value, sel.Id, StringComparison.Ordinal))
            return false;

        if (sel.Classes.Count > 0)
        {
            string? classAttr = el.Attribute("class")?.Value;
            if (string.IsNullOrWhiteSpace(classAttr))
                return false;
            string[] elClasses = classAttr.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            foreach (string requiredClass in sel.Classes)
            {
                if (!elClasses.Contains(requiredClass, StringComparer.Ordinal))
                    return false;
            }
        }

        return true;
    }

    private static Dictionary<string, string> ParseStyleDeclarations(string body)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in body.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0) continue;
            string prop = part[..colon].Trim();
            string val = part[(colon + 1)..].Trim();
            if (!string.IsNullOrEmpty(prop) && !string.IsNullOrEmpty(val))
                dict[prop] = val;
        }
        return dict;
    }

    private static double ParseLength(string? raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string cleaned = Regex.Replace(raw.Trim(), @"(px|pt|mm|cm|in|em|%)$", "", RegexOptions.IgnoreCase);
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0 ? d : fallback;
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CssCommentRegex();
}

using System.Globalization;
using System.Text;
using System.Xml.Linq;
using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Rtpu;

namespace ScadaGraphics.Core.SvgHmi;

/// <summary>
/// Compiles a <see cref="ScadaSymbolDocument"/> into either a Siemens WinCC Unified / RT Prof V20 / WinCC V8
/// <c>.svghmi</c> dynamic widget or a clean standard SVG 1.1 document evaluated at specific simulation parameters.
/// </summary>
public static class SvgHmiCompiler
{
    public static string CompileWidget(
        ScadaSymbolDocument doc,
        SvgHmiDtdVersion dtdVersion = SvgHmiDtdVersion.Svg14)
    {
        XElement root = new(SvgHmiNamespaces.Svg + "svg",
            new XAttribute(XNamespace.Xmlns + "xlink", SvgHmiNamespaces.Xlink.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "hmi", SvgHmiNamespaces.Hmi.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "hmi-bind", SvgHmiNamespaces.HmiBind.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "hmi-bind--xlink", SvgHmiNamespaces.HmiBindXlink.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "hmi-event", SvgHmiNamespaces.HmiEvent.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "hmi-element", SvgHmiNamespaces.HmiElement.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "hmi-feature", SvgHmiNamespaces.HmiFeature.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "hmi-flex", SvgHmiNamespaces.HmiFlex.NamespaceName),
            new XAttribute("viewBox", $"0 0 {Fmt(doc.ViewBoxWidth)} {Fmt(doc.ViewBoxHeight)}"),
            new XAttribute("width", Fmt(doc.ViewBoxWidth)),
            new XAttribute("height", Fmt(doc.ViewBoxHeight)),
            new XAttribute("preserveAspectRatio", "xMidYMid"));

        // <hmi:self type="widget" ...>
        XElement selfEl = new(SvgHmiNamespaces.Hmi + "self",
            new XAttribute("type", "widget"),
            new XAttribute("displayName", string.IsNullOrWhiteSpace(doc.DisplayName) ? doc.Name : doc.DisplayName),
            new XAttribute("name", string.IsNullOrWhiteSpace(doc.Name) ? doc.Id : doc.Name),
            new XAttribute("version", string.IsNullOrWhiteSpace(doc.Version) ? "1.0.0" : doc.Version),
            new XAttribute("performanceClass", "l"));

        foreach (HmiParamDef p in doc.Parameters)
        {
            XElement pe = new(SvgHmiNamespaces.Hmi + "paramDef",
                new XAttribute("name", p.Name),
                new XAttribute("type", p.Type),
                new XAttribute("default", p.DefaultValue));
            selfEl.Add(pe);
        }
        root.Add(selfEl);

        // <defs>
        if (doc.Locals.Count > 0 || doc.Gradients.Count > 0 || doc.ClipPaths.Count > 0 || doc.Filters.Count > 0)
        {
            XElement defsEl = new(SvgHmiNamespaces.Svg + "defs");

            foreach (HmiLocalDef local in doc.Locals)
            {
                defsEl.Add(new XElement(SvgHmiNamespaces.Hmi + "localDef",
                    new XAttribute("name", local.Name),
                    new XAttribute("type", local.Type),
                    new XAttribute("value", string.Empty),
                    new XAttribute(SvgHmiNamespaces.HmiBind + "value", local.Expression)));
            }

            foreach (VectorGradient grad in doc.Gradients)
            {
                defsEl.Add(BuildGradientElement(grad));
            }

            foreach (VectorClipPath cp in doc.ClipPaths)
            {
                XElement cpEl = new(SvgHmiNamespaces.Svg + "clipPath", new XAttribute("id", cp.Id));
                foreach (VectorNode shape in cp.Shapes)
                    cpEl.Add(BuildNodeElement(shape));
                defsEl.Add(cpEl);
            }

            foreach (VectorFilter filter in doc.Filters)
            {
                XElement fEl = new(SvgHmiNamespaces.Svg + "filter", new XAttribute("id", filter.Id));
                foreach (VectorFilterPrimitive prim in filter.Primitives)
                {
                    if (!SvgHmiNamespaces.AllowedFilterPrimitives.Contains(prim.PrimitiveName))
                        continue;
                    XElement pEl = new(SvgHmiNamespaces.Svg + prim.PrimitiveName);
                    foreach (var kv in prim.Attributes)
                        pEl.SetAttributeValue(kv.Key, kv.Value);
                    fEl.Add(pEl);
                }
                if (fEl.HasElements)
                    defsEl.Add(fEl);
            }

            root.Add(defsEl);
        }

        // Vector nodes
        foreach (VectorNode node in doc.Nodes)
        {
            root.Add(BuildNodeElement(node));
        }

        var xdoc = new XDocument(
            new XDocumentType("svg", SvgHmiNamespaces.PublicId, SvgHmiNamespaces.GetSystemDtdUrl(dtdVersion), null),
            root);

        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.Append(xdoc.ToString(SaveOptions.None));
        return sb.ToString();
    }

    public static string CompileStaticSvg(
        ScadaSymbolDocument doc,
        IReadOnlyDictionary<string, RtpuValue>? paramOverrides = null,
        SvgHmiDtdVersion dtdVersion = SvgHmiDtdVersion.Svg14)
    {
        string svghmi = CompileWidget(doc, dtdVersion);
        return RtpuSvgSimulator.EvaluateToStandardSvg(svghmi, paramOverrides);
    }

    private static XElement BuildGradientElement(VectorGradient grad)
    {
        XElement el = grad.Kind == GradientKind.Linear
            ? new XElement(SvgHmiNamespaces.Svg + "linearGradient",
                new XAttribute("id", grad.Id),
                new XAttribute("x1", grad.X1),
                new XAttribute("y1", grad.Y1),
                new XAttribute("x2", grad.X2),
                new XAttribute("y2", grad.Y2))
            : new XElement(SvgHmiNamespaces.Svg + "radialGradient",
                new XAttribute("id", grad.Id),
                new XAttribute("cx", grad.Cx),
                new XAttribute("cy", grad.Cy),
                new XAttribute("r", grad.R));

        foreach (VectorGradientStop stop in grad.Stops)
        {
            XElement st = new(SvgHmiNamespaces.Svg + "stop",
                new XAttribute("offset", stop.Offset),
                new XAttribute("stop-color", stop.StopColor),
                new XAttribute("stop-opacity", Fmt(stop.StopOpacity)));

            if (!string.IsNullOrWhiteSpace(stop.BindStopColor))
                st.SetAttributeValue(SvgHmiNamespaces.HmiBind + "stop-color", stop.BindStopColor);
            if (!string.IsNullOrWhiteSpace(stop.BindStopOpacity))
                st.SetAttributeValue(SvgHmiNamespaces.HmiBind + "stop-opacity", stop.BindStopOpacity);

            el.Add(st);
        }

        return el;
    }

    private static XElement BuildNodeElement(VectorNode node)
    {
        XElement el = node switch
        {
            VectorGroup g => BuildGroup(g),
            VectorRect r => BuildRect(r),
            VectorCircle c => new XElement(SvgHmiNamespaces.Svg + "circle",
                new XAttribute("cx", Fmt(c.Cx)),
                new XAttribute("cy", Fmt(c.Cy)),
                new XAttribute("r", Fmt(c.R))),
            VectorEllipse e => new XElement(SvgHmiNamespaces.Svg + "ellipse",
                new XAttribute("cx", Fmt(e.Cx)),
                new XAttribute("cy", Fmt(e.Cy)),
                new XAttribute("rx", Fmt(e.Rx)),
                new XAttribute("ry", Fmt(e.Ry))),
            VectorLine l => new XElement(SvgHmiNamespaces.Svg + "line",
                new XAttribute("x1", Fmt(l.X1)),
                new XAttribute("y1", Fmt(l.Y1)),
                new XAttribute("x2", Fmt(l.X2)),
                new XAttribute("y2", Fmt(l.Y2))),
            VectorPolygon pg => new XElement(SvgHmiNamespaces.Svg + "polygon",
                new XAttribute("points", FormatPoints(pg.Points))),
            VectorPolyline pl => new XElement(SvgHmiNamespaces.Svg + "polyline",
                new XAttribute("points", FormatPoints(pl.Points))),
            VectorPath p => new XElement(SvgHmiNamespaces.Svg + "path",
                new XAttribute("d", p.Data)),
            VectorText t => BuildText(t),
            _ => throw new NotSupportedException($"Unsupported vector node type: {node.GetType().Name}")
        };

        ApplyCommonAttributes(el, node);
        return el;
    }

    private static XElement BuildGroup(VectorGroup g)
    {
        XElement el = new(SvgHmiNamespaces.Svg + "g");
        foreach (VectorNode child in g.Children)
            el.Add(BuildNodeElement(child));
        return el;
    }

    private static XElement BuildRect(VectorRect r)
    {
        XElement el = new(SvgHmiNamespaces.Svg + "rect",
            new XAttribute("x", Fmt(r.X)),
            new XAttribute("y", Fmt(r.Y)),
            new XAttribute("width", Fmt(r.Width)),
            new XAttribute("height", Fmt(r.Height)));
        if (r.Rx > 0) el.SetAttributeValue("rx", Fmt(r.Rx));
        if (r.Ry > 0) el.SetAttributeValue("ry", Fmt(r.Ry));
        return el;
    }

    private static XElement BuildText(VectorText t)
    {
        XElement el = new(SvgHmiNamespaces.Svg + "text",
            new XAttribute("x", Fmt(t.X)),
            new XAttribute("y", Fmt(t.Y)),
            new XAttribute("font-family", t.FontFamily),
            new XAttribute("font-size", Fmt(t.FontSize)),
            new XAttribute("font-weight", t.FontWeight),
            new XAttribute("text-anchor", t.TextAnchor),
            new XAttribute("dominant-baseline", t.DominantBaseline));

        if (!string.IsNullOrWhiteSpace(t.HmiTextBinding))
        {
            el.Add(new XElement(SvgHmiNamespaces.Hmi + "text",
                new XAttribute("value", t.Text ?? string.Empty),
                new XAttribute(SvgHmiNamespaces.HmiBind + "value", t.HmiTextBinding)));
        }
        else
        {
            el.Value = t.Text;
        }

        return el;
    }

    private static void ApplyCommonAttributes(XElement el, VectorNode node)
    {
        if (!string.IsNullOrWhiteSpace(node.Id)) el.SetAttributeValue("id", node.Id);
        if (!string.IsNullOrWhiteSpace(node.Fill)) el.SetAttributeValue("fill", node.Fill);
        if (!string.IsNullOrWhiteSpace(node.Stroke)) el.SetAttributeValue("stroke", node.Stroke);
        if (node.StrokeWidth.HasValue) el.SetAttributeValue("stroke-width", Fmt(node.StrokeWidth.Value));
        if (!string.IsNullOrWhiteSpace(node.StrokeLineCap)) el.SetAttributeValue("stroke-linecap", node.StrokeLineCap);
        if (!string.IsNullOrWhiteSpace(node.StrokeLineJoin)) el.SetAttributeValue("stroke-linejoin", node.StrokeLineJoin);
        if (!string.IsNullOrWhiteSpace(node.StrokeDashArray)) el.SetAttributeValue("stroke-dasharray", node.StrokeDashArray);
        if (node.Opacity.HasValue) el.SetAttributeValue("opacity", Fmt(node.Opacity.Value));
        if (node.FillOpacity.HasValue) el.SetAttributeValue("fill-opacity", Fmt(node.FillOpacity.Value));
        if (!string.IsNullOrWhiteSpace(node.Display)) el.SetAttributeValue("display", node.Display);
        if (!string.IsNullOrWhiteSpace(node.Transform)) el.SetAttributeValue("transform", node.Transform);
        if (!string.IsNullOrWhiteSpace(node.ClipPath)) el.SetAttributeValue("clip-path", node.ClipPath);
        if (!string.IsNullOrWhiteSpace(node.Filter)) el.SetAttributeValue("filter", node.Filter);
        if (!string.IsNullOrWhiteSpace(node.HmiIf)) el.SetAttributeValue(SvgHmiNamespaces.Hmi + "if", node.HmiIf);

        foreach (var kv in node.Bindings)
            el.SetAttributeValue(SvgHmiNamespaces.HmiBind + kv.Key, kv.Value);

        foreach (var kv in node.Events)
            el.SetAttributeValue(SvgHmiNamespaces.HmiEvent + kv.Key, kv.Value);
    }

    private static string FormatPoints(List<(double X, double Y)> pts) =>
        string.Join(' ', pts.Select(p => $"{Fmt(p.X)},{Fmt(p.Y)}"));

    private static string Fmt(double v) =>
        Math.Abs(v - Math.Round(v)) < 1e-6
            ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
            : v.ToString("0.###", CultureInfo.InvariantCulture);
}

using System.Xml.Linq;

namespace ScadaGraphics.Core.SvgHmi;

public enum SvgHmiDtdVersion
{
    Svg14,
    Svg18,
    Svg19
}

public static class SvgHmiNamespaces
{
    public static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    public static readonly XNamespace Xlink = "http://www.w3.org/1999/xlink";
    public static readonly XNamespace Hmi = "http://svg.siemens.com/hmi/";
    public static readonly XNamespace HmiBind = "http://svg.siemens.com/hmi/bind/";
    public static readonly XNamespace HmiBindXlink = "http://svg.siemens.com/hmi/bind/xlink/";
    public static readonly XNamespace HmiEvent = "http://svg.siemens.com/hmi/event/";
    public static readonly XNamespace HmiElement = "http://svg.siemens.com/hmi/element/";
    public static readonly XNamespace HmiFeature = "http://svg.siemens.com/hmi/feature/";
    public static readonly XNamespace HmiFlex = "http://svg.siemens.com/hmi/flex/";
    public static readonly XNamespace HmiTypes = "http://svg.siemens.com/hmi/types/";

    public const string PublicId = "-//SIEMENS//DTD SVG 1.0 TIA-HMI//EN";

    public static string GetSystemDtdUrl(SvgHmiDtdVersion version) => version switch
    {
        SvgHmiDtdVersion.Svg14 => "http://tia.siemens.com/graphics/svg/1.4/dtd/svg14-hmi.dtd",
        SvgHmiDtdVersion.Svg18 => "http://tia.siemens.com/graphics/svg/1.8/dtd/svg18-hmi.dtd",
        SvgHmiDtdVersion.Svg19 => "http://tia.siemens.com/graphics/svg/1.9/dtd/svg19-hmi.dtd",
        _ => "http://tia.siemens.com/graphics/svg/1.4/dtd/svg14-hmi.dtd"
    };

    /// <summary>
    /// Exact 30 SVG element local names permitted by Siemens TIA Portal V20 <c>svghmi.xsd</c>.
    /// </summary>
    public static readonly HashSet<string> AllowedSvgElements = new(StringComparer.Ordinal)
    {
        "circle", "clipPath", "defs", "desc", "ellipse",
        "feColorMatrix", "feComposite", "feGaussianBlur", "feOffset",
        "filter", "g", "image", "line", "linearGradient", "marker",
        "mask", "path", "pattern", "polygon", "polyline",
        "radialGradient", "rect", "stop", "svg", "symbol",
        "text", "title", "tref", "tspan", "use"
    };

    /// <summary>
    /// Exact 4 SVG filter primitives permitted by Siemens TIA Portal V20 <c>svghmi.xsd</c>.
    /// </summary>
    public static readonly HashSet<string> AllowedFilterPrimitives = new(StringComparer.Ordinal)
    {
        "feColorMatrix", "feComposite", "feGaussianBlur", "feOffset"
    };

    /// <summary>
    /// Exact <c>hmi:*</c> element names defined in Siemens TIA Portal V20 <c>hmi.xsd</c>.
    /// </summary>
    public static readonly HashSet<string> AllowedHmiElements = new(StringComparer.Ordinal)
    {
        "self", "paramDef", "localDef", "data", "focus",
        "include", "inline", "master-include", "master-inline",
        "param", "template", "text",
        "action", "setProperty", "sendCommand", "setCursor", "event"
    };

    public static readonly HashSet<string> SmilAnimationElements = new(StringComparer.Ordinal)
    {
        "animate", "animateColor", "animateMotion", "animateTransform", "set", "mpath"
    };

    /// <summary>
    /// Exact single-token <c>preserveAspectRatio</c> enumeration permitted by Siemens Portal V20 <c>svghmi.xsd</c>.
    /// Note that standard SVG two-token forms like <c>xMidYMid meet</c> fail <c>svghmi.xsd</c> validation.
    /// </summary>
    public static readonly HashSet<string> AllowedPreserveAspectRatioValues = new(StringComparer.Ordinal)
    {
        "none",
        "xMinYMin", "xMidYMin", "xMaxYMin",
        "xMinYMid", "xMidYMid", "xMaxYMid",
        "xMinYMax", "xMidYMax", "xMaxYMax",
        "meet", "slice"
    };

    public static bool IsHmiNamespace(XNamespace ns) =>
        ns.NamespaceName.StartsWith("http://svg.siemens.com/hmi", StringComparison.OrdinalIgnoreCase);

    public static bool IsAllowedNamespace(XNamespace ns) =>
        ns == XNamespace.None ||
        ns == Svg ||
        ns == Xlink ||
        ns == XNamespace.Xml ||
        IsHmiNamespace(ns);

    public static bool IsEditorProprietaryNamespace(XNamespace ns)
    {
        string u = ns.NamespaceName;
        return u.Contains("inkscape", StringComparison.OrdinalIgnoreCase) ||
               u.Contains("sodipodi", StringComparison.OrdinalIgnoreCase) ||
               u.Contains("adobe.com", StringComparison.OrdinalIgnoreCase) ||
               u.Contains("corel", StringComparison.OrdinalIgnoreCase) ||
               u.Contains("creativecommons", StringComparison.OrdinalIgnoreCase) ||
               u.Contains("purl.org/dc", StringComparison.OrdinalIgnoreCase) ||
               u.Contains("w3.org/1999/02/22-rdf-syntax-ns", StringComparison.OrdinalIgnoreCase);
    }
}

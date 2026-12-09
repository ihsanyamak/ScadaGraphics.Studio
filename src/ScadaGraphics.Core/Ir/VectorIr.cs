namespace ScadaGraphics.Core.Ir;

public sealed class ScadaSymbolDocument
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Category { get; set; } = "General";
    public string Standard { get; set; } = "ISA-101";
    public string Version { get; set; } = "1.0.0";
    public string Description { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];

    public double ViewBoxWidth { get; set; } = 128;
    public double ViewBoxHeight { get; set; } = 128;

    public List<HmiParamDef> Parameters { get; set; } = [];
    public List<HmiLocalDef> Locals { get; set; } = [];
    public List<VectorGradient> Gradients { get; set; } = [];
    public List<VectorClipPath> ClipPaths { get; set; } = [];
    public List<VectorFilter> Filters { get; set; } = [];
    public List<VectorNode> Nodes { get; set; } = [];
}

public sealed class HmiParamDef
{
    public string Name { get; set; } = string.Empty;
    /// <summary>
    /// Siemens HMI parameter type: <c>number</c>, <c>boolean</c>, <c>string</c>, <c>HmiColor</c>, or <c>Enum</c>.
    /// </summary>
    public string Type { get; set; } = "number";
    public string DefaultValue { get; set; } = "0";
    public string Description { get; set; } = string.Empty;
    public double? Min { get; set; }
    public double? Max { get; set; }
    public List<string>? EnumValues { get; set; }
}

public sealed class HmiLocalDef
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "string";
    public string Expression { get; set; } = string.Empty;
}

public enum GradientKind
{
    Linear,
    Radial
}

public sealed class VectorGradient
{
    public string Id { get; set; } = string.Empty;
    public GradientKind Kind { get; set; } = GradientKind.Linear;
    public string X1 { get; set; } = "0%";
    public string Y1 { get; set; } = "0%";
    public string X2 { get; set; } = "100%";
    public string Y2 { get; set; } = "0%";
    public string Cx { get; set; } = "50%";
    public string Cy { get; set; } = "50%";
    public string R { get; set; } = "50%";
    public List<VectorGradientStop> Stops { get; set; } = [];
}

public sealed class VectorGradientStop
{
    public string Offset { get; set; } = "0%";
    public string StopColor { get; set; } = "#808080";
    public double StopOpacity { get; set; } = 1.0;
    public string? BindStopColor { get; set; }
    public string? BindStopOpacity { get; set; }
}

public sealed class VectorClipPath
{
    public string Id { get; set; } = string.Empty;
    public List<VectorNode> Shapes { get; set; } = [];
}

/// <summary>
/// Restricted strictly to the 4 filter primitives allowed by Siemens Portal V20 <c>svghmi.xsd</c>:
/// <c>feColorMatrix</c>, <c>feComposite</c>, <c>feGaussianBlur</c>, <c>feOffset</c>.
/// </summary>
public sealed class VectorFilter
{
    public string Id { get; set; } = string.Empty;
    public List<VectorFilterPrimitive> Primitives { get; set; } = [];
}

public sealed class VectorFilterPrimitive
{
    public string PrimitiveName { get; set; } = "feGaussianBlur";
    public Dictionary<string, string> Attributes { get; set; } = [];
}

public abstract class VectorNode
{
    public string? Id { get; set; }
    public string? Fill { get; set; }
    public string? Stroke { get; set; }
    public double? StrokeWidth { get; set; }
    public string? StrokeLineCap { get; set; }
    public string? StrokeLineJoin { get; set; }
    public string? StrokeDashArray { get; set; }
    public double? Opacity { get; set; }
    public double? FillOpacity { get; set; }
    public string? Display { get; set; }
    public string? Transform { get; set; }
    public string? ClipPath { get; set; }
    public string? Filter { get; set; }
    public string? HmiIf { get; set; }
    public Dictionary<string, string> Bindings { get; set; } = [];
    public Dictionary<string, string> Events { get; set; } = [];
}

public sealed class VectorGroup : VectorNode
{
    public List<VectorNode> Children { get; set; } = [];
}

public sealed class VectorRect : VectorNode
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double Rx { get; set; }
    public double Ry { get; set; }
}

public sealed class VectorCircle : VectorNode
{
    public double Cx { get; set; }
    public double Cy { get; set; }
    public double R { get; set; }
}

public sealed class VectorEllipse : VectorNode
{
    public double Cx { get; set; }
    public double Cy { get; set; }
    public double Rx { get; set; }
    public double Ry { get; set; }
}

public sealed class VectorLine : VectorNode
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
}

public sealed class VectorPolygon : VectorNode
{
    public List<(double X, double Y)> Points { get; set; } = [];
}

public sealed class VectorPolyline : VectorNode
{
    public List<(double X, double Y)> Points { get; set; } = [];
}

public sealed class VectorPath : VectorNode
{
    public string Data { get; set; } = string.Empty;
}

public sealed class VectorText : VectorNode
{
    public double X { get; set; }
    public double Y { get; set; }
    public string Text { get; set; } = string.Empty;
    public string FontFamily { get; set; } = "Arial, Helvetica, sans-serif";
    public double FontSize { get; set; } = 12;
    public string FontWeight { get; set; } = "bold";
    public string TextAnchor { get; set; } = "middle";
    public string DominantBaseline { get; set; } = "central";
    public string? HmiTextBinding { get; set; }
}

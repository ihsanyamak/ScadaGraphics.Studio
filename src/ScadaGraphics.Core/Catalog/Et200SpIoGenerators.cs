using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Catalog;

internal static class Et200SpIoGenerators
{
    public static IEnumerable<ISymbolGenerator> All()
    {
        yield return new DelegateSymbolGenerator(
            new("et200sp-di-indicator", "Et200SpDiIndicator", "ET 200SP Digital Input (DI) Indicator", SymbolCategory.ElectricalPiping, "ISA-101",
                "PROFINET ET 200SP digital input channel status tile with terminal collar, state-colored LED indicator, and upright ISA status badges.",
                ["et200sp", "profinet", "di", "digital-input", "wincc-oa", "rio", "s7-1500"]),
            GenerateDiIndicator);

        yield return new DelegateSymbolGenerator(
            new("et200sp-dq-command", "Et200SpDqCommand", "ET 200SP Digital Output (DQ) Command", SymbolCategory.ElectricalPiping, "ISA-101",
                "PROFINET ET 200SP digital output command tile with actuator bezel, output energized bar, and interactive dpSet/faceplate support.",
                ["et200sp", "profinet", "dq", "digital-output", "command", "wincc-oa", "rio"]),
            GenerateDqCommand);

        yield return new DelegateSymbolGenerator(
            new("et200sp-ai-trend-box", "Et200SpAiTrendBox", "ET 200SP Analog Input (AI) & Trend Tile", SymbolCategory.ElectricalPiping, "ISA-101",
                "Analog measurement faceplate tile with 0-100% live FillLevel bargraph, ProcessValue digital readout, and trend sparkline icon.",
                ["et200sp", "ai", "analog-input", "trend", "bargraph", "wincc-oa", "isa-101"],
                SupportsFillLevel: true, SupportsProcessValue: true),
            GenerateAiTrendBox);

        yield return new DelegateSymbolGenerator(
            new("et200sp-rio-module", "Et200SpRioModule", "ET 200SP PROFINET RIO Module", SymbolCategory.ElectricalPiping, "IEC-60617",
                "SIMATIC ET 200SP remote I/O station module with DIN-rail housing, 8-channel LED strip, PROFINET diag status bar, and fault badge.",
                ["et200sp", "rio", "profinet", "im155", "s7-1500", "wincc-oa", "plc"]),
            GenerateRioModule);
    }

    private static ScadaSymbolDocument GenerateDiIndicator(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        body.Children.Add(new VectorRect
        {
            Id = "di-housing",
            X = 18, Y = 24, Width = 92, Height = 76, Rx = 8,
            Fill = theme.CanvasBackground, Stroke = theme.BodyStroke, StrokeWidth = 2.0
        });

        body.Children.Add(new VectorCircle
        {
            Id = "di-led-bezel",
            Cx = 64, Cy = 58, R = 24,
            Fill = theme.CanvasBackground, Stroke = theme.BodyStroke, StrokeWidth = 2.0
        });

        var ledCore = new VectorCircle
        {
            Id = "di-led-core",
            Cx = 64, Cy = 58, R = 17
        };
        SymbolBuilder.ApplyBodyPaint(ledCore, theme);
        body.Children.Add(ledCore);

        body.Children.Add(new VectorText
        {
            X = 64, Y = 90, Text = "DI", FontSize = 11, FontWeight = "bold",
            Fill = theme.LabelColor
        });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 118);
        return doc;
    }

    private static ScadaSymbolDocument GenerateDqCommand(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        var frame = new VectorRect
        {
            Id = "dq-frame",
            X = 14, Y = 26, Width = 100, Height = 72, Rx = 8
        };
        SymbolBuilder.ApplyBodyPaint(frame, theme);
        body.Children.Add(frame);

        body.Children.Add(new VectorRect
        {
            Id = "dq-inner",
            X = 24, Y = 36, Width = 80, Height = 36, Rx = 5,
            Fill = theme.CanvasBackground, Stroke = theme.BodyStroke, StrokeWidth = 1.6
        });

        body.Children.Add(new VectorText
        {
            X = 64, Y = 54, Text = "DQ CMD", FontSize = 11, FontWeight = "bold",
            Fill = theme.LabelColor
        });

        var statusBar = new VectorRect
        {
            Id = "dq-bar",
            X = 28, Y = 80, Width = 72, Height = 10, Rx = 3
        };
        SymbolBuilder.ApplyDarkShadePaint(statusBar, theme);
        body.Children.Add(statusBar);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 118);
        return doc;
    }

    private static ScadaSymbolDocument GenerateAiTrendBox(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        var card = new VectorRect
        {
            Id = "ai-card",
            X = 12, Y = 18, Width = 104, Height = 86, Rx = 7
        };
        SymbolBuilder.ApplyBodyPaint(card, theme);
        body.Children.Add(card);

        body.Children.Add(new VectorRect
        {
            Id = "ai-lcd",
            X = 20, Y = 26, Width = 66, Height = 26, Rx = 4,
            Fill = "#151C24", Stroke = theme.BodyStroke, StrokeWidth = 1.4
        });

        body.Children.Add(new VectorText
        {
            Id = "ai-value-text",
            X = 53, Y = 40, Text = "42.5", FontSize = 13, FontWeight = "bold",
            Fill = "#34D399", HmiTextBinding = "{{ ParamProps.ProcessValue }}"
        });

        body.Children.Add(new VectorRect
        {
            Id = "ai-trend-box",
            X = 20, Y = 58, Width = 66, Height = 36, Rx = 4,
            Fill = theme.CanvasBackground, Stroke = theme.BodyStroke, StrokeWidth = 1.3
        });

        body.Children.Add(new VectorPolyline
        {
            Id = "ai-sparkline",
            Points = [(25, 84), (36, 76), (48, 80), (60, 68), (72, 71), (81, 63)],
            Fill = "none", Stroke = theme.MaterialFill, StrokeWidth = 2.0
        });

        body.Children.Add(new VectorRect
        {
            Id = "ai-bar-track",
            X = 94, Y = 26, Width = 14, Height = 68, Rx = 3,
            Fill = theme.CanvasBackground, Stroke = theme.BodyStroke, StrokeWidth = 1.3
        });

        var barFill = new VectorRect
        {
            Id = "ai-bar-fill",
            X = 96, Y = 50, Width = 10, Height = 42, Rx = 2,
            Fill = theme.MaterialFill, Stroke = "none"
        };
        barFill.Bindings["fill"] = "{{ LocalProps.MaterialFillCss }}";
        barFill.Bindings["y"] = "{{ 28 + (64 * (1 - Converter.Bounds(ParamProps.FillLevel, 0, 100) / 100)) }}";
        barFill.Bindings["height"] = "{{ 64 * (Converter.Bounds(ParamProps.FillLevel, 0, 100) / 100) }}";
        body.Children.Add(barFill);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateRioModule(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        body.Children.Add(new VectorRect
        {
            X = 8, Y = 54, Width = 112, Height = 16, Rx = 2,
            Fill = "#8C959F", Stroke = theme.BodyStroke, StrokeWidth = 1.4
        });

        var moduleBody = new VectorRect
        {
            Id = "rio-housing",
            X = 24, Y = 14, Width = 80, Height = 96, Rx = 5
        };
        SymbolBuilder.ApplyBodyPaint(moduleBody, theme);
        body.Children.Add(moduleBody);

        var header = new VectorRect
        {
            Id = "rio-pn-header",
            X = 28, Y = 18, Width = 72, Height = 18, Rx = 2
        };
        SymbolBuilder.ApplyDarkShadePaint(header, theme);
        body.Children.Add(header);

        body.Children.Add(new VectorText
        {
            X = 64, Y = 27, Text = "ET 200SP", FontSize = 9.5, FontWeight = "bold",
            Fill = "#FFFFFF"
        });

        for (int row = 0; row < 4; row++)
        {
            double cy = 48 + (row * 13);
            body.Children.Add(new VectorRect
            {
                X = 36, Y = cy, Width = 18, Height = 7, Rx = 1.5,
                Fill = theme.CanvasBackground, Stroke = theme.BodyStroke, StrokeWidth = 1.1
            });
            body.Children.Add(new VectorRect
            {
                X = 74, Y = cy, Width = 18, Height = 7, Rx = 1.5,
                Fill = theme.CanvasBackground, Stroke = theme.BodyStroke, StrokeWidth = 1.1
            });
        }

        body.Children.Add(new VectorRect
        {
            X = 38, Y = 97, Width = 16, Height = 9, Rx = 1,
            Fill = "#151C24", Stroke = theme.BodyStroke, StrokeWidth = 1.1
        });
        body.Children.Add(new VectorRect
        {
            X = 74, Y = 97, Width = 16, Height = 9, Rx = 1,
            Fill = "#151C24", Stroke = theme.BodyStroke, StrokeWidth = 1.1
        });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }
}

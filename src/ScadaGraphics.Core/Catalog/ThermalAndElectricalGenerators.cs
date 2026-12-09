using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Catalog;

internal static class ThermalAndElectricalGenerators
{
    public static IEnumerable<ISymbolGenerator> All()
    {
        // --- Thermal & Process Vessels (4) ---
        yield return new DelegateSymbolGenerator(
            new("heat-exchanger-shell", "HeatExchangerShell", "Shell & Tube Heat Exchanger", SymbolCategory.ThermalProcess, "ISO-10628",
                "Horizontal shell-and-tube heat exchanger with flanged end bonnets, internal baffle plates, and hot/cold shell/tube nozzles.",
                ["heat-exchanger", "shell-and-tube", "thermal", "cooling", "heating"]),
            GenerateShellHeatExchanger);

        yield return new DelegateSymbolGenerator(
            new("heat-exchanger-plate", "HeatExchangerPlate", "Plate Heat Exchanger", SymbolCategory.ThermalProcess, "ISO-10628",
                "Gasketed plate heat exchanger with corrugated chevron thermal plate stack and 4 corner port connections.",
                ["heat-exchanger", "plate", "thermal", "hvac", "process"]),
            GeneratePlateHeatExchanger);

        yield return new DelegateSymbolGenerator(
            new("rotary-airlock", "RotaryAirlock", "Rotary Star-Feeder / Airlock", SymbolCategory.ThermalProcess, "ISO-10628",
                "Rotary airlock / star-feeder valve with top/bottom flanged spouts and 6-vane rotor pocket wheel.",
                ["airlock", "rotary-valve", "star-feeder", "dosing", "bulk"]),
            GenerateRotaryAirlock);

        yield return new DelegateSymbolGenerator(
            new("compressor-screw", "CompressorScrew", "Rotary Screw Air Compressor", SymbolCategory.ThermalProcess, "ISO-10628",
                "ISO-10628 tapered trapezoid rotary compressor with suction/discharge flanged nozzles and helical compression symbol.",
                ["compressor", "air", "pneumatic", "screw", "utility"]),
            GenerateScrewCompressor);

        // --- Electrical, ISA-5.1 Instrumentation & Piping (12) ---
        yield return new DelegateSymbolGenerator(
            new("isa-instrument-pressure", "IsaPressureTransmitter", "ISA-5.1 Pressure Transmitter (PT)", SymbolCategory.ElectricalPiping, "ISA-5.1",
                "ISA-5.1 field-mounted pressure transmitter bubble with live ProcessValue readout and tag code.",
                ["isa-5.1", "instrument", "pt", "pressure", "sensor", "transmitter"], SupportsProcessValue: true),
            (d, t, l) => GenerateIsaInstrument(d, t, l, "PT", "bar", panelMounted: false, sharedDisplay: false));

        yield return new DelegateSymbolGenerator(
            new("isa-instrument-temperature", "IsaTemperatureTransmitter", "ISA-5.1 Temperature Transmitter (TT)", SymbolCategory.ElectricalPiping, "ISA-5.1",
                "ISA-5.1 panel-mounted temperature transmitter bubble (horizontal center line) with live °C readout.",
                ["isa-5.1", "instrument", "tt", "temperature", "sensor", "rtd"], SupportsProcessValue: true),
            (d, t, l) => GenerateIsaInstrument(d, t, l, "TT", "°C", panelMounted: true, sharedDisplay: false));

        yield return new DelegateSymbolGenerator(
            new("isa-instrument-flow", "IsaFlowTransmitter", "ISA-5.1 Flow Transmitter (FT)", SymbolCategory.ElectricalPiping, "ISA-5.1",
                "ISA-5.1 shared-display DCS/PLC flow transmitter (circle inside square) with live m3/h readout.",
                ["isa-5.1", "instrument", "ft", "flow", "flowmeter", "sensor"], SupportsProcessValue: true),
            (d, t, l) => GenerateIsaInstrument(d, t, l, "FT", "m3/h", panelMounted: true, sharedDisplay: true));

        yield return new DelegateSymbolGenerator(
            new("isa-instrument-level", "IsaLevelTransmitter", "ISA-5.1 Level Transmitter (LT)", SymbolCategory.ElectricalPiping, "ISA-5.1",
                "ISA-5.1 level transmitter bubble with live percentage bar and ProcessValue readout.",
                ["isa-5.1", "instrument", "lt", "level", "radar", "sensor"], SupportsFillLevel: true, SupportsProcessValue: true),
            GenerateIsaLevelInstrument);

        yield return new DelegateSymbolGenerator(
            new("isa-instrument-weight", "IsaWeightTransmitter", "ISA-5.1 Weight Transmitter (WT)", SymbolCategory.ElectricalPiping, "ISA-5.1",
                "ISA-5.1 load-cell weight transmitter / indicator (WT) with shared PLC display frame and kg readout.",
                ["isa-5.1", "instrument", "wt", "weight", "loadcell", "kantar"], SupportsProcessValue: true),
            (d, t, l) => GenerateIsaInstrument(d, t, l, "WT", "kg", panelMounted: true, sharedDisplay: true));

        yield return new DelegateSymbolGenerator(
            new("circuit-breaker", "CircuitBreaker", "IEC Circuit Breaker", SymbolCategory.ElectricalPiping, "IEC-60617",
                "Low/medium-voltage circuit breaker with busbar stubs, cross arc-interrupter symbol, and state-driven open/closed contact arm.",
                ["electrical", "breaker", "switchgear", "mcc", "iec-60617"]),
            GenerateCircuitBreaker);

        yield return new DelegateSymbolGenerator(
            new("contactor-relay", "ContactorRelay", "Motor Contactor / Starter", SymbolCategory.ElectricalPiping, "IEC-60617",
                "IEC contactor switching block with coil indicator, contact blade driven by State, and auxiliary status LED.",
                ["electrical", "contactor", "relay", "starter", "mcc"]),
            GenerateContactor);

        yield return new DelegateSymbolGenerator(
            new("vfd-drive", "VfdDrive", "Variable Frequency Drive (VFD)", SymbolCategory.ElectricalPiping, "IEC-60617",
                "Inverter / VFD drive cabinet with heatsink fins, live Hz frequency display, AC/DC/AC conversion symbol, and status bar.",
                ["vfd", "inverter", "drive", "frequency", "electrical", "mcc"], SupportsProcessValue: true),
            GenerateVfdDrive);

        yield return new DelegateSymbolGenerator(
            new("pipe-straight", "PipeStraight", "Process Pipe Segment", SymbolCategory.ElectricalPiping, "ISO-10628",
                "Flanged straight process pipe segment with dynamic state/flow fill color and metallic shading.",
                ["pipe", "piping", "duct", "line", "process"]),
            GeneratePipeStraight);

        yield return new DelegateSymbolGenerator(
            new("pipe-elbow-90", "PipeElbow90", "90° Process Pipe Elbow", SymbolCategory.ElectricalPiping, "ISO-10628",
                "90-degree sweeping flanged pipe elbow with clean mitered flanges and dynamic flow color.",
                ["pipe", "elbow", "bend", "piping", "fitting"]),
            GeneratePipeElbow);

        yield return new DelegateSymbolGenerator(
            new("pipe-tee", "PipeTee", "3-Way Process Pipe Tee", SymbolCategory.ElectricalPiping, "ISO-10628",
                "3-way flanged tee junction fitting with unified branch geometry and dynamic flow color.",
                ["pipe", "tee", "junction", "branch", "piping"]),
            GeneratePipeTee);

        yield return new DelegateSymbolGenerator(
            new("flow-arrow-badge", "FlowArrowBadge", "Process Flow Arrow & Status Tile", SymbolCategory.ElectricalPiping, "ISA-101",
                "Directional process flow chevron arrow with state-driven color and ISA-101 alarm status badge.",
                ["arrow", "flow", "direction", "status", "badge", "isa-101"]),
            GenerateFlowArrowBadge);
    }

    private static ScadaSymbolDocument GenerateShellHeatExchanger(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top & bottom shell nozzles
        foreach (double nx in new[] { 38.0, 82.0 })
        {
            var topN = new VectorRect { X = nx, Y = 24, Width = 10, Height = 16 };
            SymbolBuilder.ApplyDarkShadePaint(topN, theme);
            body.Children.Add(topN);
            var botN = new VectorRect { X = nx, Y = 86, Width = 10, Height = 16 };
            SymbolBuilder.ApplyDarkShadePaint(botN, theme);
            body.Children.Add(botN);
        }

        // Main cylindrical shell with dished bonnets
        var shell = new VectorPath { Id = "hx-shell", Data = "M 26 40 L 102 40 A 14 23 0 0 1 102 86 L 26 86 A 14 23 0 0 1 26 40 Z" };
        SymbolBuilder.ApplyBodyPaint(shell, theme, verticalGradient: true);
        body.Children.Add(shell);

        // Bonnet flange divider lines
        body.Children.Add(new VectorLine { X1 = 28, Y1 = 38, X2 = 28, Y2 = 88, Stroke = theme.BodyStroke, StrokeWidth = 2.6 });
        body.Children.Add(new VectorLine { X1 = 100, Y1 = 38, X2 = 100, Y2 = 88, Stroke = theme.BodyStroke, StrokeWidth = 2.6 });

        // Internal tubes & alternating baffles
        for (int i = 0; i < 3; i++)
        {
            double ty = 52 + i * 11;
            body.Children.Add(SymbolBuilder.DetailLine(30, ty, 98, ty, theme, 1.4));
        }
        body.Children.Add(SymbolBuilder.DetailLine(50, 42, 50, 74, theme, 1.8));
        body.Children.Add(SymbolBuilder.DetailLine(66, 52, 66, 84, theme, 1.8));
        body.Children.Add(SymbolBuilder.DetailLine(82, 42, 82, 74, theme, 1.8));

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 118);
        return doc;
    }

    private static ScadaSymbolDocument GeneratePlateHeatExchanger(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // 4 corner ports
        foreach (double py in new[] { 34.0, 86.0 })
        {
            var lp = new VectorRect { X = 12, Y = py - 5, Width = 14, Height = 10 };
            SymbolBuilder.ApplyDarkShadePaint(lp, theme);
            body.Children.Add(lp);
            var rp = new VectorRect { X = 102, Y = py - 5, Width = 14, Height = 10 };
            SymbolBuilder.ApplyDarkShadePaint(rp, theme);
            body.Children.Add(rp);
        }

        // Frame pressure plates
        var mainFrame = new VectorRect { Id = "phx-frame", X = 26, Y = 22, Width = 76, Height = 76, Rx = 4 };
        SymbolBuilder.ApplyBodyPaint(mainFrame, theme);
        body.Children.Add(mainFrame);

        // Internal corrugated plate stack + zig-zag thermal transfer cue
        for (double x = 38; x <= 90; x += 10)
            body.Children.Add(SymbolBuilder.DetailLine(x, 26, x, 94, theme, 1.5));

        body.Children.Add(new VectorPath
        {
            Data = "M 32 36 L 44 48 L 32 60 L 44 72 L 32 84 M 96 36 L 84 48 L 96 60 L 84 72 L 96 84",
            Fill = "none", Stroke = theme.MaterialFill, StrokeWidth = 2.0, StrokeLineJoin = "round"
        });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 118);
        return doc;
    }

    private static ScadaSymbolDocument GenerateRotaryAirlock(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top & bottom inlet/outlet flanges
        var topSpout = new VectorRect { X = 44, Y = 16, Width = 40, Height = 18 };
        SymbolBuilder.ApplyDarkShadePaint(topSpout, theme);
        body.Children.Add(topSpout);
        var botSpout = new VectorRect { X = 44, Y = 90, Width = 40, Height = 18 };
        SymbolBuilder.ApplyDarkShadePaint(botSpout, theme);
        body.Children.Add(botSpout);

        // Circular rotor body
        var housing = new VectorCircle { Id = "airlock-housing", Cx = 64, Cy = 62, R = 32 };
        SymbolBuilder.ApplyBodyPaint(housing, theme);
        body.Children.Add(housing);

        // 6-vane star rotor wheel
        for (int i = 0; i < 6; i++)
        {
            double rad = i * Math.PI / 3.0;
            body.Children.Add(new VectorLine
            {
                X1 = 64, Y1 = 62,
                X2 = 64 + Math.Cos(rad) * 28,
                Y2 = 62 + Math.Sin(rad) * 28,
                Stroke = theme.BodyStroke,
                StrokeWidth = 2.4,
                StrokeLineCap = "round"
            });
        }
        var hub = new VectorCircle { Cx = 64, Cy = 62, R = 7 };
        SymbolBuilder.ApplyDarkShadePaint(hub, theme);
        body.Children.Add(hub);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateScrewCompressor(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Suction (wide left) & discharge (narrow right) nozzles
        var suction = new VectorRect { X = 10, Y = 54, Width = 16, Height = 20 };
        SymbolBuilder.ApplyDarkShadePaint(suction, theme);
        body.Children.Add(suction);
        var discharge = new VectorRect { X = 102, Y = 57, Width = 16, Height = 14 };
        SymbolBuilder.ApplyDarkShadePaint(discharge, theme);
        body.Children.Add(discharge);

        // ISO-10628 tapered compressor trapezoid
        var trap = new VectorPolygon { Id = "compressor-body", Points = [(26, 28), (102, 44), (102, 84), (26, 100)] };
        SymbolBuilder.ApplyBodyPaint(trap, theme, verticalGradient: true);
        body.Children.Add(trap);

        // Internal twin helical compression waves
        body.Children.Add(new VectorPath
        {
            Data = "M 36 52 Q 46 42 56 54 T 76 56 T 92 58 M 36 76 Q 46 86 56 74 T 76 72 T 92 70",
            Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = 2.0, StrokeLineCap = "round"
        });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 118);
        return doc;
    }

    private static ScadaSymbolDocument GenerateIsaInstrument(
        SymbolDescriptor desc, ScadaTheme theme, string? label,
        string tagPrefix, string unit, bool panelMounted, bool sharedDisplay)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Process impulse line stub at bottom
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 100, X2 = 64, Y2 = 114, Stroke = theme.BodyStroke, StrokeWidth = 2.4 });

        if (sharedDisplay)
        {
            var sq = new VectorRect { Id = "isa-shared-frame", X = 22, Y = 18, Width = 84, Height = 84, Rx = 4 };
            SymbolBuilder.ApplyDarkShadePaint(sq, theme);
            body.Children.Add(sq);
        }

        // ISA-5.1 circular bubble
        var bubble = new VectorCircle { Id = "isa-bubble", Cx = 64, Cy = 60, R = 38 };
        SymbolBuilder.ApplyFlatBodyPaint(bubble, theme);
        body.Children.Add(bubble);

        if (panelMounted)
        {
            body.Children.Add(new VectorLine { X1 = 27, Y1 = 60, X2 = 101, Y2 = 60, Stroke = theme.BodyStroke, StrokeWidth = 1.8 });
        }

        // Top ISA tag code (PT / TT / FT / WT)
        body.Children.Add(new VectorText { X = 64, Y = 45, Text = tagPrefix, FontSize = 18, FontWeight = "bold", Fill = theme.LabelColor });

        // Live ProcessValue + unit readout in bottom half
        body.Children.Add(new VectorText
        {
            Id = "isa-pv",
            X = 64, Y = 75, FontSize = 12, FontWeight = "bold", Fill = theme.LabelColor,
            HmiTextBinding = $"{{{{ ParamProps.ProcessValue + ' {unit}' }}}}"
        });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateIsaLevelInstrument(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        doc.ClipPaths.Add(new VectorClipPath
        {
            Id = "lt-clip",
            Shapes = [new VectorCircle { Cx = 64, Cy = 60, R = 36 }]
        });

        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 98, X2 = 64, Y2 = 114, Stroke = theme.BodyStroke, StrokeWidth = 2.4 });

        var bubble = new VectorCircle { Id = "lt-bubble", Cx = 64, Cy = 60, R = 38 };
        SymbolBuilder.ApplyFlatBodyPaint(bubble, theme);
        body.Children.Add(bubble);

        // Live clipped background fill inside bubble
        var fill = SymbolBuilder.BuildFillLevelRect("lt-fill", 26, 24, 76, 72, "lt-clip", theme);
        fill.FillOpacity = 0.45;
        body.Children.Add(fill);

        body.Children.Add(new VectorCircle { Cx = 64, Cy = 60, R = 38, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = theme.StrokeWidth, Bindings = { ["stroke"] = SymbolBuilder.StrokeExpr } });
        body.Children.Add(new VectorLine { X1 = 27, Y1 = 60, X2 = 101, Y2 = 60, Stroke = theme.BodyStroke, StrokeWidth = 1.6 });
        body.Children.Add(new VectorText { X = 64, Y = 45, Text = "LT", FontSize = 18, FontWeight = "bold", Fill = theme.LabelColor });
        body.Children.Add(new VectorText
        {
            Id = "lt-pv",
            X = 64, Y = 75, FontSize = 12, FontWeight = "bold", Fill = theme.LabelColor,
            HmiTextBinding = "{{ ParamProps.FillLevel + ' %' }}"
        });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateCircuitBreaker(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Enclosure tile
        var tile = new VectorRect { Id = "breaker-tile", X = 28, Y = 22, Width = 72, Height = 82, Rx = 6 };
        SymbolBuilder.ApplyFlatBodyPaint(tile, theme);
        body.Children.Add(tile);

        // Upper & lower busbars
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 6, X2 = 64, Y2 = 42, Stroke = theme.BodyStroke, StrokeWidth = 3.2 });
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 84, X2 = 64, Y2 = 114, Stroke = theme.BodyStroke, StrokeWidth = 3.2 });

        // IEC circuit breaker cross ('X') on upper fixed contact
        body.Children.Add(new VectorLine { X1 = 58, Y1 = 36, X2 = 70, Y2 = 48, Stroke = theme.BodyStroke, StrokeWidth = 2.6 });
        body.Children.Add(new VectorLine { X1 = 70, Y1 = 36, X2 = 58, Y2 = 48, Stroke = theme.BodyStroke, StrokeWidth = 2.6 });
        body.Children.Add(new VectorCircle { Cx = 64, Cy = 84, R = 4.5, Fill = theme.BodyStroke });

        // Moving contact arm: closed when State == 1 (vertical), open otherwise (angled left)
        var arm = new VectorLine { Id = "breaker-arm", X1 = 64, Y1 = 84, X2 = 44, Y2 = 46, Stroke = theme.BodyStroke, StrokeWidth = 3.6, StrokeLineCap = "round" };
        arm.Bindings["x2"] = "{{ eq(ParamProps.State, 1) ? 64 : 44 }}";
        arm.Bindings["y2"] = "{{ eq(ParamProps.State, 1) ? 42 : 46 }}";
        body.Children.Add(arm);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateContactor(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        var housing = new VectorRect { Id = "contactor-housing", X = 26, Y = 20, Width = 76, Height = 86, Rx = 5 };
        SymbolBuilder.ApplyFlatBodyPaint(housing, theme);
        body.Children.Add(housing);

        // Top & bottom terminals
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 6, X2 = 64, Y2 = 40, Stroke = theme.BodyStroke, StrokeWidth = 3.0 });
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 86, X2 = 64, Y2 = 114, Stroke = theme.BodyStroke, StrokeWidth = 3.0 });

        // IEC contactor semicircle arc at upper fixed contact
        body.Children.Add(new VectorPath { Data = "M 57 42 A 7 7 0 0 1 71 42", Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = 2.4 });
        body.Children.Add(new VectorCircle { Cx = 64, Cy = 86, R = 4, Fill = theme.BodyStroke });

        // Contact blade
        var blade = new VectorLine { Id = "contactor-blade", X1 = 64, Y1 = 86, X2 = 48, Y2 = 46, Stroke = theme.BodyStroke, StrokeWidth = 3.4, StrokeLineCap = "round" };
        blade.Bindings["x2"] = "{{ eq(ParamProps.State, 1) ? 64 : 48 }}";
        blade.Bindings["y2"] = "{{ eq(ParamProps.State, 1) ? 42 : 46 }}";
        body.Children.Add(blade);

        // Coil symbol box on left
        var coil = new VectorRect { X = 32, Y = 54, Width = 14, Height = 20, Rx = 1.5, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = 1.6 };
        body.Children.Add(coil);
        body.Children.Add(SymbolBuilder.DetailLine(46, 64, 57, 64, theme, 1.3, "3,2"));

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateVfdDrive(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Rear heatsink fins peeking out top & bottom
        for (double fx = 34; fx <= 94; fx += 8)
            body.Children.Add(new VectorLine { X1 = fx, Y1 = 12, X2 = fx, Y2 = 108, Stroke = theme.DetailStroke, StrokeWidth = 2.4 });

        // VFD enclosure chassis
        var chassis = new VectorRect { Id = "vfd-chassis", X = 26, Y = 18, Width = 76, Height = 84, Rx = 5 };
        SymbolBuilder.ApplyBodyPaint(chassis, theme);
        body.Children.Add(chassis);

        // OLED frequency display screen
        body.Children.Add(new VectorRect { X = 35, Y = 26, Width = 58, Height = 24, Rx = 3, Fill = "#121921", Stroke = theme.BodyStroke, StrokeWidth = 1.5 });
        body.Children.Add(new VectorText
        {
            Id = "vfd-freq",
            X = 64, Y = 38.5, FontSize = 11.5, FontWeight = "bold", Fill = "#38BDF8",
            HmiTextBinding = "{{ ParamProps.ProcessValue + ' Hz' }}"
        });

        // Diagonal AC / DC / AC inverter symbol
        body.Children.Add(new VectorRect { X = 35, Y = 56, Width = 58, Height = 36, Rx = 3, Fill = theme.CanvasBackground, FillOpacity = 0.25, Stroke = theme.BodyStroke, StrokeWidth = 1.4 });
        body.Children.Add(new VectorLine { X1 = 37, Y1 = 90, X2 = 91, Y2 = 58, Stroke = theme.BodyStroke, StrokeWidth = 1.5 });
        // Sine wave top-left
        body.Children.Add(new VectorPath { Data = "M 41 68 Q 46 61 51 68 T 61 68", Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = 2.0 });
        // PWM / DC line bottom-right
        body.Children.Add(new VectorLine { X1 = 67, Y1 = 80, X2 = 86, Y2 = 80, Stroke = theme.BodyStroke, StrokeWidth = 2.0 });
        body.Children.Add(new VectorLine { X1 = 67, Y1 = 85, X2 = 86, Y2 = 85, Stroke = theme.BodyStroke, StrokeWidth = 1.6, StrokeDashArray = "3,2" });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GeneratePipeStraight(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        var pipe = new VectorRect { Id = "pipe-segment", X = 12, Y = 48, Width = 104, Height = 32 };
        SymbolBuilder.ApplyBodyPaint(pipe, theme, verticalGradient: true);
        body.Children.Add(pipe);

        // End flanges
        var flL = new VectorRect { X = 6, Y = 40, Width = 8, Height = 48, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(flL, theme);
        body.Children.Add(flL);
        var flR = new VectorRect { X = 114, Y = 40, Width = 8, Height = 48, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(flR, theme);
        body.Children.Add(flR);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 114);
        return doc;
    }

    private static ScadaSymbolDocument GeneratePipeElbow(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Sweeping 90-degree elbow from Left (y=48..80) turning Down (x=48..80)
        var elbow = new VectorPath
        {
            Id = "pipe-elbow",
            Data = "M 14 48 L 52 48 A 28 28 0 0 1 80 76 L 80 114 L 48 114 L 48 80 L 14 80 Z"
        };
        SymbolBuilder.ApplyBodyPaint(elbow, theme);
        body.Children.Add(elbow);

        // Left & bottom flanges
        var flL = new VectorRect { X = 8, Y = 40, Width = 8, Height = 48, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(flL, theme);
        body.Children.Add(flL);
        var flB = new VectorRect { X = 40, Y = 112, Width = 48, Height = 8, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(flB, theme);
        body.Children.Add(flB);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 124);
        return doc;
    }

    private static ScadaSymbolDocument GeneratePipeTee(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Unified 3-way T pipe polygon
        var tee = new VectorPath
        {
            Id = "pipe-tee",
            Data = "M 14 48 L 114 48 L 114 80 L 80 80 L 80 114 L 48 114 L 48 80 L 14 80 Z"
        };
        SymbolBuilder.ApplyBodyPaint(tee, theme);
        body.Children.Add(tee);

        // 3 flanges
        var flL = new VectorRect { X = 8, Y = 40, Width = 8, Height = 48, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(flL, theme);
        body.Children.Add(flL);
        var flR = new VectorRect { X = 112, Y = 40, Width = 8, Height = 48, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(flR, theme);
        body.Children.Add(flR);
        var flB = new VectorRect { X = 40, Y = 112, Width = 48, Height = 8, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(flB, theme);
        body.Children.Add(flB);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 124);
        return doc;
    }

    private static ScadaSymbolDocument GenerateFlowArrowBadge(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        var arrow = new VectorPolygon
        {
            Id = "flow-arrow",
            Points = [(14, 48), (74, 48), (74, 30), (114, 64), (74, 98), (74, 80), (14, 80)]
        };
        SymbolBuilder.ApplyBodyPaint(arrow, theme, verticalGradient: true);
        body.Children.Add(arrow);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 118);
        return doc;
    }
}

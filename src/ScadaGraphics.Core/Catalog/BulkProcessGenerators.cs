using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Catalog;

internal static class BulkProcessGenerators
{
    public static IEnumerable<ISymbolGenerator> All()
    {
        yield return new DelegateSymbolGenerator(
            new("silo-conical", "SiloConical", "Conical Storage Silo", SymbolCategory.BulkProcess, "ISA-101",
                "Cylindrical bulk storage silo with conical hopper bottom, structural support legs, vent cap, and clipped live 0-100% fill level.",
                ["silo", "storage", "bulk", "level", "hopper", "grain", "cement"], SupportsFillLevel: true),
            GenerateConicalSilo);

        yield return new DelegateSymbolGenerator(
            new("silo-flat", "SiloFlat", "Flat-Bottom Corrugated Silo", SymbolCategory.BulkProcess, "ISA-101",
                "Wide flat-bottom industrial grain/mineral silo with ribbed steel shell, pitched roof, and live 0-100% level fill.",
                ["silo", "flat-bottom", "grain", "bulk", "level"], SupportsFillLevel: true),
            GenerateFlatSilo);

        yield return new DelegateSymbolGenerator(
            new("bunker-hopper", "BunkerHopper", "Surge Bunker / Feed Hopper", SymbolCategory.BulkProcess, "ISA-101",
                "Rectangular intake bunker with converging discharge hopper throat and live 0-100% level indication.",
                ["bunker", "hopper", "surge", "bin", "bulk", "level"], SupportsFillLevel: true),
            GenerateBunkerHopper);

        yield return new DelegateSymbolGenerator(
            new("weigh-hopper", "WeighHopper", "Weigh Hopper / Batching Scale", SymbolCategory.BulkProcess, "ISA-101",
                "Load-cell suspended weighing hopper (kantar) with twin load-cell brackets, live material fill, and digital weight readout.",
                ["scale", "weigh", "kantar", "batching", "loadcell", "hopper"], SupportsFillLevel: true, SupportsProcessValue: true),
            GenerateWeighHopper);

        yield return new DelegateSymbolGenerator(
            new("bucket-elevator", "BucketElevator", "Vertical Bucket Elevator", SymbolCategory.BulkProcess, "ISA-101",
                "Vertical belt/chain bucket elevator with head drive housing, boot section, twin leg trunking, buckets, and discharge chute.",
                ["elevator", "bucket", "vertical", "bulk", "conveying"]),
            GenerateBucketElevator);

        yield return new DelegateSymbolGenerator(
            new("screw-conveyor", "ScrewConveyor", "Helical Screw Conveyor", SymbolCategory.BulkProcess, "ISA-101",
                "Enclosed U-trough screw auger (helezon) with helical flight spiral, inlet/outlet spouts, and end motor drive.",
                ["screw", "auger", "helezon", "conveyor", "bulk"]),
            GenerateScrewConveyor);

        yield return new DelegateSymbolGenerator(
            new("belt-conveyor", "BeltConveyor", "Industrial Belt Conveyor", SymbolCategory.BulkProcess, "ISA-101",
                "Horizontal belt conveyor with head/tail drive drums, support idlers, frame stringer, and directional flow chevron.",
                ["belt", "conveyor", "transport", "bulk"]),
            GenerateBeltConveyor);

        yield return new DelegateSymbolGenerator(
            new("chain-conveyor", "ChainConveyor", "Enclosed Chain / Drag Conveyor", SymbolCategory.BulkProcess, "ISA-101",
                "Enclosed Redler-type drag chain conveyor with head/tail sprockets, drag flights, inlet flange, and discharge drop.",
                ["chain", "redler", "drag", "conveyor", "bulk"]),
            GenerateChainConveyor);

        yield return new DelegateSymbolGenerator(
            new("industrial-mixer", "IndustrialMixer", "Horizontal Batch Mixer", SymbolCategory.BulkProcess, "ISA-101",
                "Horizontal ribbon/paddle mixer with top charge port, central agitator shaft and paddles, bomb-bay discharge, and live level.",
                ["mixer", "blender", "agitator", "batch", "process"], SupportsFillLevel: true),
            GenerateIndustrialMixer);

        yield return new DelegateSymbolGenerator(
            new("cyclone-separator", "CycloneSeparator", "Cyclone Dust Separator", SymbolCategory.BulkProcess, "ISO-10628",
                "Tangential inlet cyclone separator with upper vortex cylinder, conical dust collector body, top vortex finder exhaust, and rotary discharge.",
                ["cyclone", "separator", "dust", "aspiration", "air"]),
            GenerateCyclone);

        yield return new DelegateSymbolGenerator(
            new("jet-pulse-filter", "JetPulseFilter", "Jet-Pulse Baghouse Filter", SymbolCategory.BulkProcess, "ISO-10628",
                "Industrial dust collector with pleated bag/cartridge array, compressed air jet-pulse header manifold, and hopper base.",
                ["filter", "baghouse", "jet-pulse", "dust", "aspiration"]),
            GenerateJetPulseFilter);

        yield return new DelegateSymbolGenerator(
            new("vibrating-screen", "VibratingScreen", "Vibrating Screener / Sifter", SymbolCategory.BulkProcess, "ISO-10628",
                "Inclined double-deck vibrating screen mounted on coil isolation springs with rotary eccentric vibrator drive.",
                ["screen", "sifter", "vibrating", "classifier", "bulk"]),
            GenerateVibratingScreen);
    }

    private static ScadaSymbolDocument GenerateConicalSilo(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        const string siloOutline = "M 30 24 Q 64 8 98 24 L 98 78 L 72 108 L 56 108 L 30 78 Z";

        doc.ClipPaths.Add(new VectorClipPath
        {
            Id = "silo-clip",
            Shapes = [new VectorPath { Data = "M 32 25 Q 64 11 96 25 L 96 77 L 71 106 L 57 106 L 32 77 Z" }]
        });

        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Support legs
        body.Children.Add(new VectorLine { X1 = 36, Y1 = 83, X2 = 36, Y2 = 114, Stroke = theme.BodyStroke, StrokeWidth = 3.2, StrokeLineCap = "round" });
        body.Children.Add(new VectorLine { X1 = 92, Y1 = 83, X2 = 92, Y2 = 114, Stroke = theme.BodyStroke, StrokeWidth = 3.2, StrokeLineCap = "round" });
        body.Children.Add(new VectorLine { X1 = 31, Y1 = 114, X2 = 42, Y2 = 114, Stroke = theme.BodyStroke, StrokeWidth = 2.6, StrokeLineCap = "round" });
        body.Children.Add(new VectorLine { X1 = 86, Y1 = 114, X2 = 97, Y2 = 114, Stroke = theme.BodyStroke, StrokeWidth = 2.6, StrokeLineCap = "round" });

        // Top vent/manhole
        var vent = new VectorRect { X = 57, Y = 8, Width = 14, Height = 8, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(vent, theme);
        body.Children.Add(vent);

        // Main shell
        var shell = new VectorPath { Id = "silo-shell", Data = siloOutline };
        SymbolBuilder.ApplyBodyPaint(shell, theme);
        body.Children.Add(shell);

        // Clipped live fill level (y: 22..106, height 84)
        body.Children.Add(SymbolBuilder.BuildFillLevelRect("silo-fill", 30, 22, 68, 84, "silo-clip", theme));

        // Shell crisp re-outline + cone seam + level gauge ticks
        body.Children.Add(new VectorPath { Data = siloOutline, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = theme.StrokeWidth, StrokeLineJoin = "round", Bindings = { ["stroke"] = SymbolBuilder.StrokeExpr } });
        body.Children.Add(SymbolBuilder.DetailLine(30, 78, 98, 78, theme));
        body.Children.Add(SymbolBuilder.DetailLine(30, 24, 98, 24, theme));
        for (int i = 0; i < 4; i++)
        {
            double ty = 34 + i * 12;
            body.Children.Add(SymbolBuilder.DetailLine(88, ty, 95, ty, theme, 1.3));
        }

        // Bottom discharge collar
        var spout = new VectorRect { X = 56, Y = 107, Width = 16, Height = 6 };
        SymbolBuilder.ApplyDarkShadePaint(spout, theme);
        body.Children.Add(spout);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateFlatSilo(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        const string outline = "M 22 32 L 64 12 L 106 32 L 106 108 L 22 108 Z";

        doc.ClipPaths.Add(new VectorClipPath
        {
            Id = "flat-silo-clip",
            Shapes = [new VectorPath { Data = "M 24 33 L 64 14 L 104 33 L 104 106 L 24 106 Z" }]
        });

        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        var shell = new VectorPath { Id = "flat-silo-shell", Data = outline };
        SymbolBuilder.ApplyBodyPaint(shell, theme);
        body.Children.Add(shell);

        body.Children.Add(SymbolBuilder.BuildFillLevelRect("flat-silo-fill", 22, 32, 84, 74, "flat-silo-clip", theme));

        // Corrugated horizontal ribs
        for (int i = 0; i < 6; i++)
        {
            double ry = 42 + i * 11;
            body.Children.Add(SymbolBuilder.DetailLine(24, ry, 104, ry, theme, 1.1));
        }
        body.Children.Add(SymbolBuilder.DetailLine(22, 32, 106, 32, theme, 1.8));

        // Re-stroke outline + concrete foundation plinth
        body.Children.Add(new VectorPath { Data = outline, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = theme.StrokeWidth, StrokeLineJoin = "round", Bindings = { ["stroke"] = SymbolBuilder.StrokeExpr } });
        var plinth = new VectorRect { X = 16, Y = 108, Width = 96, Height = 6, Rx = 1 };
        SymbolBuilder.ApplyDarkShadePaint(plinth, theme);
        body.Children.Add(plinth);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateBunkerHopper(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        const string outline = "M 18 22 L 110 22 L 110 56 L 78 102 L 50 102 L 18 56 Z";

        doc.ClipPaths.Add(new VectorClipPath
        {
            Id = "hopper-clip",
            Shapes = [new VectorPath { Data = "M 20 24 L 108 24 L 108 55 L 77 100 L 51 100 L 20 55 Z" }]
        });

        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top flanged rim
        var rim = new VectorRect { X = 14, Y = 18, Width = 100, Height = 5, Rx = 1 };
        SymbolBuilder.ApplyDarkShadePaint(rim, theme);
        body.Children.Add(rim);

        var shell = new VectorPath { Id = "hopper-shell", Data = outline };
        SymbolBuilder.ApplyBodyPaint(shell, theme);
        body.Children.Add(shell);

        body.Children.Add(SymbolBuilder.BuildFillLevelRect("hopper-fill", 18, 24, 92, 76, "hopper-clip", theme));

        body.Children.Add(new VectorPath { Data = outline, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = theme.StrokeWidth, StrokeLineJoin = "round", Bindings = { ["stroke"] = SymbolBuilder.StrokeExpr } });
        body.Children.Add(SymbolBuilder.DetailLine(18, 56, 110, 56, theme));

        // Discharge throat
        var throat = new VectorRect { X = 49, Y = 102, Width = 30, Height = 10 };
        SymbolBuilder.ApplyDarkShadePaint(throat, theme);
        body.Children.Add(throat);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateWeighHopper(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        const string outline = "M 28 24 L 100 24 L 100 66 L 76 98 L 52 98 L 28 66 Z";

        doc.ClipPaths.Add(new VectorClipPath
        {
            Id = "weigh-clip",
            Shapes = [new VectorPath { Data = "M 30 26 L 98 26 L 98 65 L 75 96 L 53 96 L 30 65 Z" }]
        });

        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Left & right load-cell mounts
        foreach (double lx in new[] { 14.0, 100.0 })
        {
            var bracket = new VectorRect { X = lx, Y = 36, Width = 14, Height = 8, Rx = 1.5 };
            SymbolBuilder.ApplyDarkShadePaint(bracket, theme);
            body.Children.Add(bracket);
            body.Children.Add(new VectorCircle { Cx = lx + 7, Cy = 48, R = 3.5, Fill = theme.WarningFill, Stroke = theme.BodyStroke, StrokeWidth = 1.4 });
            body.Children.Add(new VectorLine { X1 = lx + 7, Y1 = 52, X2 = lx + 7, Y2 = 66, Stroke = theme.BodyStroke, StrokeWidth = 2.2 });
            body.Children.Add(new VectorLine { X1 = lx + 1, Y1 = 66, X2 = lx + 13, Y2 = 66, Stroke = theme.BodyStroke, StrokeWidth = 2.4 });
        }

        var shell = new VectorPath { Id = "weigh-shell", Data = outline };
        SymbolBuilder.ApplyBodyPaint(shell, theme);
        body.Children.Add(shell);

        body.Children.Add(SymbolBuilder.BuildFillLevelRect("weigh-fill", 28, 26, 72, 70, "weigh-clip", theme));
        body.Children.Add(new VectorPath { Data = outline, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = theme.StrokeWidth, StrokeLineJoin = "round", Bindings = { ["stroke"] = SymbolBuilder.StrokeExpr } });

        // Digital scale readout window
        body.Children.Add(new VectorRect { X = 37, Y = 42, Width = 54, Height = 20, Rx = 3, Fill = "#141B22", Stroke = theme.BodyStroke, StrokeWidth = 1.5 });
        body.Children.Add(new VectorText
        {
            Id = "weigh-readout",
            X = 64, Y = 52.5, FontSize = 10.5, FontWeight = "bold", Fill = "#38E58D",
            HmiTextBinding = "{{ ParamProps.ProcessValue + ' kg' }}"
        });

        var gate = new VectorRect { X = 51, Y = 98, Width = 26, Height = 9 };
        SymbolBuilder.ApplyDarkShadePaint(gate, theme);
        body.Children.Add(gate);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateBucketElevator(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Discharge chute (top right)
        var discharge = new VectorPolygon { Points = [(78, 22), (108, 32), (104, 44), (78, 36)] };
        SymbolBuilder.ApplyDarkShadePaint(discharge, theme);
        body.Children.Add(discharge);

        // Intake chute (bottom left)
        var intake = new VectorPolygon { Points = [(20, 88), (50, 96), (50, 108), (24, 102)] };
        SymbolBuilder.ApplyDarkShadePaint(intake, theme);
        body.Children.Add(intake);

        // Twin leg trunking casing
        var trunk = new VectorRect { Id = "elevator-trunk", X = 48, Y = 22, Width = 32, Height = 82 };
        SymbolBuilder.ApplyBodyPaint(trunk, theme);
        body.Children.Add(trunk);
        body.Children.Add(SymbolBuilder.DetailLine(64, 24, 64, 102, theme, 1.5));

        // Head & boot rounded housings
        var head = new VectorCircle { Id = "elevator-head", Cx = 64, Cy = 24, R = 16 };
        SymbolBuilder.ApplyBodyPaint(head, theme);
        body.Children.Add(head);
        body.Children.Add(new VectorCircle { Cx = 64, Cy = 24, R = 6, Fill = theme.AccentFill, Stroke = theme.BodyStroke, StrokeWidth = 1.6 });

        var boot = new VectorCircle { Id = "elevator-boot", Cx = 64, Cy = 102, R = 15 };
        SymbolBuilder.ApplyBodyPaint(boot, theme);
        body.Children.Add(boot);
        body.Children.Add(new VectorCircle { Cx = 64, Cy = 102, R = 5.5, Fill = theme.AccentFill, Stroke = theme.BodyStroke, StrokeWidth = 1.6 });

        // Ascending & descending buckets
        for (int i = 0; i < 4; i++)
        {
            double by = 43 + i * 13;
            body.Children.Add(new VectorPolygon { Points = [(51, by), (60, by), (58, by + 6), (52, by + 6)], Fill = theme.MaterialFill, Stroke = theme.BodyStroke, StrokeWidth = 1.1 });
            body.Children.Add(new VectorPolygon { Points = [(68, by + 5), (77, by + 5), (75, by - 1), (70, by - 1)], Fill = theme.DetailStroke, Stroke = theme.BodyStroke, StrokeWidth = 1.0 });
        }

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 123);
        return doc;
    }

    private static ScadaSymbolDocument GenerateScrewConveyor(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Inlet spout top-left & outlet spout bottom-right
        var inlet = new VectorRect { X = 26, Y = 34, Width = 18, Height = 18 };
        SymbolBuilder.ApplyDarkShadePaint(inlet, theme);
        body.Children.Add(inlet);

        var outlet = new VectorRect { X = 86, Y = 74, Width = 18, Height = 18 };
        SymbolBuilder.ApplyDarkShadePaint(outlet, theme);
        body.Children.Add(outlet);

        // Main cylindrical/U-trough body
        var trough = new VectorRect { Id = "screw-trough", X = 22, Y = 50, Width = 86, Height = 26, Rx = 3 };
        SymbolBuilder.ApplyBodyPaint(trough, theme, verticalGradient: true);
        body.Children.Add(trough);

        // Drive motor on left end
        var motor = new VectorRect { X = 6, Y = 53, Width = 16, Height = 20, Rx = 3 };
        SymbolBuilder.ApplyDarkShadePaint(motor, theme);
        body.Children.Add(motor);

        // Center shaft + helical auger flights
        body.Children.Add(new VectorLine { X1 = 22, Y1 = 63, X2 = 108, Y2 = 63, Stroke = theme.BodyStroke, StrokeWidth = 2.0 });
        body.Children.Add(new VectorPath
        {
            Id = "screw-helix",
            Data = "M 28 73 L 38 53 L 48 73 L 58 53 L 68 73 L 78 53 L 88 73 L 98 53 L 104 68",
            Fill = "none",
            Stroke = theme.BodyStroke,
            StrokeWidth = 2.2,
            StrokeLineJoin = "round",
            StrokeLineCap = "round"
        });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 114);
        return doc;
    }

    private static ScadaSymbolDocument GenerateBeltConveyor(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Outer belt loop (stadium shape)
        var belt = new VectorRect { Id = "belt-loop", X = 10, Y = 48, Width = 108, Height = 28, Rx = 14, Ry = 14 };
        SymbolBuilder.ApplyBodyPaint(belt, theme, verticalGradient: true);
        body.Children.Add(belt);

        // Support frame beam
        body.Children.Add(SymbolBuilder.DetailLine(24, 62, 104, 62, theme, 1.5, "4,3"));

        // Tail & head drive pulleys
        foreach (double cx in new[] { 24.0, 104.0 })
        {
            var pulley = new VectorCircle { Cx = cx, Cy = 62, R = 10 };
            SymbolBuilder.ApplyDarkShadePaint(pulley, theme);
            body.Children.Add(pulley);
            body.Children.Add(new VectorCircle { Cx = cx, Cy = 62, R = 3.2, Fill = theme.LabelColor });
        }

        // Intermediate carry idlers
        foreach (double ix in new[] { 46.0, 64.0, 82.0 })
        {
            body.Children.Add(new VectorCircle { Cx = ix, Cy = 56, R = 3.2, Fill = theme.DetailStroke, Stroke = theme.BodyStroke, StrokeWidth = 1.2 });
        }

        // Support legs
        body.Children.Add(new VectorLine { X1 = 30, Y1 = 76, X2 = 24, Y2 = 96, Stroke = theme.BodyStroke, StrokeWidth = 2.6, StrokeLineCap = "round" });
        body.Children.Add(new VectorLine { X1 = 98, Y1 = 76, X2 = 104, Y2 = 96, Stroke = theme.BodyStroke, StrokeWidth = 2.6, StrokeLineCap = "round" });

        // Directional flow chevron above belt
        body.Children.Add(new VectorPolygon
        {
            Id = "belt-direction",
            Points = [(56, 32), (68, 32), (68, 28), (78, 36), (68, 44), (68, 40), (56, 40)],
            Fill = theme.MaterialFill,
            Stroke = theme.BodyStroke,
            StrokeWidth = 1.3,
            StrokeLineJoin = "round"
        });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 114);
        return doc;
    }

    private static ScadaSymbolDocument GenerateChainConveyor(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top inlet & bottom outlet flanges
        var inlet = new VectorRect { X = 22, Y = 34, Width = 20, Height = 14 };
        SymbolBuilder.ApplyDarkShadePaint(inlet, theme);
        body.Children.Add(inlet);

        var outlet = new VectorRect { X = 88, Y = 78, Width = 20, Height = 14 };
        SymbolBuilder.ApplyDarkShadePaint(outlet, theme);
        body.Children.Add(outlet);

        // Enclosed rectangular Redler box casing
        var casing = new VectorRect { Id = "chain-casing", X = 12, Y = 46, Width = 104, Height = 34, Rx = 4 };
        SymbolBuilder.ApplyBodyPaint(casing, theme, verticalGradient: true);
        body.Children.Add(casing);

        // Sprocket ends
        foreach (double cx in new[] { 25.0, 103.0 })
        {
            var sp = new VectorCircle { Cx = cx, Cy = 63, R = 9 };
            SymbolBuilder.ApplyDarkShadePaint(sp, theme);
            body.Children.Add(sp);
            body.Children.Add(new VectorCircle { Cx = cx, Cy = 63, R = 3, Fill = theme.LabelColor });
        }

        // Upper/lower chain runs + flight paddles
        body.Children.Add(new VectorLine { X1 = 25, Y1 = 54, X2 = 103, Y2 = 54, Stroke = theme.BodyStroke, StrokeWidth = 1.8 });
        body.Children.Add(new VectorLine { X1 = 25, Y1 = 72, X2 = 103, Y2 = 72, Stroke = theme.BodyStroke, StrokeWidth = 1.8 });
        for (double fx = 38; fx <= 90; fx += 13)
        {
            body.Children.Add(new VectorLine { X1 = fx, Y1 = 51, X2 = fx, Y2 = 57, Stroke = theme.BodyStroke, StrokeWidth = 2.0 });
            body.Children.Add(new VectorLine { X1 = fx, Y1 = 69, X2 = fx, Y2 = 75, Stroke = theme.BodyStroke, StrokeWidth = 2.0 });
        }

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 114);
        return doc;
    }

    private static ScadaSymbolDocument GenerateIndustrialMixer(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        const string drumPath = "M 22 36 L 106 36 L 106 74 A 42 22 0 0 1 22 74 Z";

        doc.ClipPaths.Add(new VectorClipPath
        {
            Id = "mixer-clip",
            Shapes = [new VectorPath { Data = "M 24 38 L 104 38 L 104 73 A 40 20 0 0 1 24 73 Z" }]
        });

        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top intake neck
        var intake = new VectorRect { X = 52, Y = 20, Width = 24, Height = 16 };
        SymbolBuilder.ApplyDarkShadePaint(intake, theme);
        body.Children.Add(intake);

        // Mixer drum shell
        var drum = new VectorPath { Id = "mixer-drum", Data = drumPath };
        SymbolBuilder.ApplyBodyPaint(drum, theme);
        body.Children.Add(drum);

        body.Children.Add(SymbolBuilder.BuildFillLevelRect("mixer-fill", 22, 38, 84, 57, "mixer-clip", theme));
        body.Children.Add(new VectorPath { Data = drumPath, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = theme.StrokeWidth, StrokeLineJoin = "round", Bindings = { ["stroke"] = SymbolBuilder.StrokeExpr } });

        // Agitator shaft + ribbon paddles
        body.Children.Add(new VectorLine { X1 = 10, Y1 = 64, X2 = 114, Y2 = 64, Stroke = theme.BodyStroke, StrokeWidth = 2.6 });
        foreach (double px in new[] { 38.0, 56.0, 74.0, 92.0 })
        {
            body.Children.Add(new VectorLine { X1 = px, Y1 = 48, X2 = px, Y2 = 80, Stroke = theme.BodyStroke, StrokeWidth = 2.2, StrokeLineCap = "round" });
            body.Children.Add(new VectorRect { X = px - 4, Y = 46, Width = 8, Height = 5, Fill = theme.AccentFill, Stroke = theme.BodyStroke, StrokeWidth = 1.2 });
            body.Children.Add(new VectorRect { X = px - 4, Y = 77, Width = 8, Height = 5, Fill = theme.AccentFill, Stroke = theme.BodyStroke, StrokeWidth = 1.2 });
        }

        // End drive gearbox
        var drive = new VectorRect { X = 6, Y = 54, Width = 14, Height = 20, Rx = 2 };
        SymbolBuilder.ApplyDarkShadePaint(drive, theme);
        body.Children.Add(drive);

        // Bottom discharge bomb-bay gate
        var gate = new VectorRect { X = 50, Y = 95, Width = 28, Height = 9 };
        SymbolBuilder.ApplyDarkShadePaint(gate, theme);
        body.Children.Add(gate);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateCyclone(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top clean-air exhaust stack (vortex finder)
        var stack = new VectorRect { X = 54, Y = 8, Width = 20, Height = 18 };
        SymbolBuilder.ApplyDarkShadePaint(stack, theme);
        body.Children.Add(stack);

        // Tangential side inlet duct
        var inlet = new VectorRect { X = 14, Y = 28, Width = 24, Height = 14 };
        SymbolBuilder.ApplyDarkShadePaint(inlet, theme);
        body.Children.Add(inlet);

        // Main cyclone cylinder + conical separator body
        var shell = new VectorPath { Id = "cyclone-body", Data = "M 36 26 L 92 26 L 92 56 L 72 104 L 56 104 L 36 56 Z" };
        SymbolBuilder.ApplyBodyPaint(shell, theme);
        body.Children.Add(shell);

        // Internal vortex finder dip-tube dashed line & helical airflow cue
        body.Children.Add(SymbolBuilder.DetailLine(36, 56, 92, 56, theme, 1.6));
        body.Children.Add(new VectorRect { X = 55, Y = 26, Width = 18, Height = 22, Fill = "none", Stroke = theme.DetailStroke, StrokeWidth = 1.4, StrokeDashArray = "3,2" });
        body.Children.Add(new VectorPath { Data = "M 46 66 Q 64 74 82 66 M 52 80 Q 64 86 76 80", Fill = "none", Stroke = theme.DetailStroke, StrokeWidth = 1.4 });

        // Bottom dust discharge flange
        var dust = new VectorRect { X = 54, Y = 104, Width = 20, Height = 8 };
        SymbolBuilder.ApplyDarkShadePaint(dust, theme);
        body.Children.Add(dust);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateJetPulseFilter(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Compressed air jet-pulse header manifold on top
        var header = new VectorRect { X = 32, Y = 12, Width = 64, Height = 8, Rx = 4 };
        SymbolBuilder.ApplyDarkShadePaint(header, theme);
        body.Children.Add(header);
        foreach (double vx in new[] { 44.0, 64.0, 84.0 })
            body.Children.Add(new VectorLine { X1 = vx, Y1 = 20, X2 = vx, Y2 = 28, Stroke = theme.BodyStroke, StrokeWidth = 2.2 });

        // Upper filter housing + lower dust hopper
        var housing = new VectorPath { Id = "filter-housing", Data = "M 26 28 L 102 28 L 102 78 L 76 106 L 52 106 L 26 78 Z" };
        SymbolBuilder.ApplyBodyPaint(housing, theme);
        body.Children.Add(housing);

        body.Children.Add(SymbolBuilder.DetailLine(26, 78, 102, 78, theme, 1.6));

        // 3 pleated filter bag cartridges inside housing
        foreach (double bx in new[] { 38.0, 58.0, 78.0 })
        {
            body.Children.Add(new VectorRect
            {
                X = bx, Y = 34, Width = 12, Height = 38, Rx = 3,
                Fill = theme.CanvasBackground,
                Stroke = theme.BodyStroke,
                StrokeWidth = 1.4
            });
            body.Children.Add(SymbolBuilder.DetailLine(bx + 6, 36, bx + 6, 70, theme, 1.0, "3,2"));
        }

        // Dirty air inlet on side
        var sideIn = new VectorRect { X = 12, Y = 78, Width = 18, Height = 12 };
        SymbolBuilder.ApplyDarkShadePaint(sideIn, theme);
        body.Children.Add(sideIn);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }

    private static ScadaSymbolDocument GenerateVibratingScreen(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Tilted screen box
        var screenBox = new VectorPolygon { Id = "screen-box", Points = [(18, 34), (108, 52), (104, 82), (14, 64)] };
        SymbolBuilder.ApplyBodyPaint(screenBox, theme);
        body.Children.Add(screenBox);

        // Double-deck dashed screening mesh lines
        body.Children.Add(new VectorLine { X1 = 18, Y1 = 44, X2 = 106, Y2 = 62, Stroke = theme.BodyStroke, StrokeWidth = 1.6, StrokeDashArray = "4,3" });
        body.Children.Add(new VectorLine { X1 = 16, Y1 = 55, X2 = 104, Y2 = 73, Stroke = theme.BodyStroke, StrokeWidth = 1.6, StrokeDashArray = "4,3" });

        // Top eccentric vibrator motor
        var vib = new VectorCircle { Cx = 62, Cy = 34, R = 10 };
        SymbolBuilder.ApplyDarkShadePaint(vib, theme);
        body.Children.Add(vib);
        body.Children.Add(new VectorPath { Data = "M 56 34 A 6 6 0 0 1 68 34", Fill = "none", Stroke = theme.BadgeTextColor, StrokeWidth = 1.8 });

        // Isolation coil springs (left and right)
        body.Children.Add(new VectorPath { Data = "M 26 68 L 22 74 L 30 78 L 22 82 L 30 86 L 26 92", Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = 2.0, StrokeLineJoin = "round" });
        body.Children.Add(new VectorPath { Data = "M 92 80 L 88 85 L 96 89 L 88 93 L 96 97 L 92 102", Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = 2.0, StrokeLineJoin = "round" });

        // Base feet
        body.Children.Add(new VectorLine { X1 = 18, Y1 = 92, X2 = 34, Y2 = 92, Stroke = theme.BodyStroke, StrokeWidth = 2.8 });
        body.Children.Add(new VectorLine { X1 = 84, Y1 = 102, X2 = 100, Y2 = 102, Stroke = theme.BodyStroke, StrokeWidth = 2.8 });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }
}

internal sealed class DelegateSymbolGenerator(
    SymbolDescriptor descriptor,
    Func<SymbolDescriptor, ScadaTheme, string?, ScadaSymbolDocument> factory) : ISymbolGenerator
{
    public SymbolDescriptor Descriptor => descriptor;
    public ScadaSymbolDocument Generate(ScadaTheme theme, string? defaultLabel = null) => factory(descriptor, theme, defaultLabel);
}

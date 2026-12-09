using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Catalog;

internal static class FluidMechanicalGenerators
{
    public static IEnumerable<ISymbolGenerator> All()
    {
        yield return new DelegateSymbolGenerator(
            new("centrifugal-pump", "CentrifugalPump", "Centrifugal Volute Pump", SymbolCategory.FluidMechanical, "ISO-10628",
                "Industrial centrifugal pump with spiral volute casing, tangential discharge nozzle, suction flange, impeller hub, and baseplate.",
                ["pump", "centrifugal", "fluid", "volute", "water"]),
            GenerateCentrifugalPump);

        yield return new DelegateSymbolGenerator(
            new("positive-displacement-pump", "PositiveDisplacementPump", "Rotary Gear / Lobe Pump", SymbolCategory.FluidMechanical, "ISO-10628",
                "Positive displacement rotary pump with dual meshing rotor lobes and flanged suction/discharge ports.",
                ["pump", "gear", "lobe", "dosing", "fluid"]),
            GeneratePositiveDisplacementPump);

        yield return new DelegateSymbolGenerator(
            new("centrifugal-fan", "CentrifugalFan", "Centrifugal Fan / Aspirator", SymbolCategory.FluidMechanical, "ISO-10628",
                "Radial centrifugal blower / dust aspirator fan with scroll housing, central intake eye, impeller vanes, and discharge duct.",
                ["fan", "blower", "aspirator", "air", "ventilation"]),
            GenerateCentrifugalFan);

        yield return new DelegateSymbolGenerator(
            new("axial-fan", "AxialFan", "Inline Axial Duct Fan", SymbolCategory.FluidMechanical, "ISO-10628",
                "Inline cylindrical duct axial fan with central motor hub and 4 pitched aerodynamic blades.",
                ["fan", "axial", "duct", "ventilation", "air"]),
            GenerateAxialFan);

        yield return new DelegateSymbolGenerator(
            new("electric-motor", "ElectricMotor", "IEC Electric Motor", SymbolCategory.FluidMechanical, "IEC-60617",
                "Three-phase IEC squirrel-cage electric motor with cooling fins, top terminal junction box, mounting feet, and drive shaft.",
                ["motor", "drive", "iec", "electric", "rotating"]),
            GenerateElectricMotor);

        yield return new DelegateSymbolGenerator(
            new("geared-motor", "GearedMotor", "Helical Geared Motor", SymbolCategory.FluidMechanical, "IEC-60617",
                "Combined electric motor and inline helical reduction gearbox with stepped housing and heavy output shaft.",
                ["gearmotor", "reducer", "motor", "drive", "gearbox"]),
            GenerateGearedMotor);

        yield return new DelegateSymbolGenerator(
            new("motorized-slide-gate", "MotorizedSlideGate", "Motorized Slide Gate / Knife Gate", SymbolCategory.FluidMechanical, "ISA-101",
                "Motorized silo/bunker slide gate (klape/kapak) with frame flanges, electric actuator, and live 0-100% sliding blade position.",
                ["gate", "slide-gate", "klape", "kapak", "knife-gate", "bulk"], SupportsPosition: true),
            GenerateMotorizedSlideGate);

        yield return new DelegateSymbolGenerator(
            new("butterfly-damper", "ButterflyDamper", "Motorized Butterfly Damper", SymbolCategory.FluidMechanical, "ISO-10628",
                "Circular air/process butterfly damper with flanged ring, electric actuator head, and live 0-100% rotating disc blade.",
                ["damper", "butterfly", "louver", "klape", "air"], SupportsPosition: true),
            GenerateButterflyDamper);

        yield return new DelegateSymbolGenerator(
            new("diverter-2way", "Diverter2Way", "2-Way Y-Diverter Valve", SymbolCategory.FluidMechanical, "ISA-101",
                "2-way flapper diverter chute (divertör) with live ActivePath (0=Left, 1=Right) deflecting blade indicator.",
                ["diverter", "2-way", "flapper", "chute", "bulk"], SupportsActivePath: true),
            GenerateDiverter2Way);

        yield return new DelegateSymbolGenerator(
            new("diverter-3way", "Diverter3Way", "3-Way Pant-Leg Diverter", SymbolCategory.FluidMechanical, "ISA-101",
                "3-way bulk material diverter with Left/Center/Right discharge legs and live ActivePath (0/1/2) flow highlight.",
                ["diverter", "3-way", "pant-leg", "chute", "bulk"], SupportsActivePath: true),
            GenerateDiverter3Way);

        yield return new DelegateSymbolGenerator(
            new("control-valve-pneumatic", "ControlValvePneumatic", "Pneumatic Diaphragm Control Valve", SymbolCategory.FluidMechanical, "ISA-5.1",
                "ISA-5.1 globe control valve with bowtie body, rising stem, positioner block, and pneumatic dome diaphragm actuator.",
                ["valve", "pneumatic", "control", "diaphragm", "isa-5.1"], SupportsPosition: true),
            GeneratePneumaticValve);

        yield return new DelegateSymbolGenerator(
            new("control-valve-motorized", "ControlValveMotorized", "Electric Motorized Control Valve", SymbolCategory.FluidMechanical, "ISA-5.1",
                "ISA-5.1 flanged bowtie process valve with electric rotary actuator box ('M'), handwheel stem, and opening bar.",
                ["valve", "motorized", "electric", "actuator", "isa-5.1"], SupportsPosition: true),
            GenerateMotorizedValve);

        yield return new DelegateSymbolGenerator(
            new("check-valve", "CheckValve", "Non-Return Check Valve", SymbolCategory.FluidMechanical, "ISO-10628",
                "Flanged inline swing check valve with internal directional stop seat and flow arrow.",
                ["valve", "check-valve", "non-return", "backflow"]),
            GenerateCheckValve);

        yield return new DelegateSymbolGenerator(
            new("storage-tank", "StorageTank", "Vertical Liquid Storage Tank", SymbolCategory.FluidMechanical, "ISO-10628",
                "Vertical process vessel with elliptical dished top/bottom heads, inlet/outlet nozzles, sight glass scale, and live 0-100% fill.",
                ["tank", "vessel", "liquid", "level", "storage"], SupportsFillLevel: true),
            GenerateStorageTank);
    }

    private static ScadaSymbolDocument GenerateCentrifugalPump(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Baseplate pedestal
        var baseplate = new VectorPolygon { Points = [(34, 98), (94, 98), (84, 82), (44, 82)] };
        SymbolBuilder.ApplyDarkShadePaint(baseplate, theme);
        body.Children.Add(baseplate);
        var plinth = new VectorRect { X = 26, Y = 98, Width = 76, Height = 7, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(plinth, theme);
        body.Children.Add(plinth);

        // Tangential upper discharge nozzle + flange
        var discharge = new VectorRect { X = 60, Y = 26, Width = 44, Height = 18 };
        SymbolBuilder.ApplyBodyPaint(discharge, theme);
        body.Children.Add(discharge);
        var dFlange = new VectorRect { X = 104, Y = 22, Width = 6, Height = 26, Rx = 1 };
        SymbolBuilder.ApplyDarkShadePaint(dFlange, theme);
        body.Children.Add(dFlange);

        // Suction pipe left + flange
        var suction = new VectorRect { X = 18, Y = 54, Width = 24, Height = 18 };
        SymbolBuilder.ApplyBodyPaint(suction, theme);
        body.Children.Add(suction);
        var sFlange = new VectorRect { X = 12, Y = 50, Width = 6, Height = 26, Rx = 1 };
        SymbolBuilder.ApplyDarkShadePaint(sFlange, theme);
        body.Children.Add(sFlange);

        // Volute circular casing
        var volute = new VectorCircle { Id = "pump-volute", Cx = 62, Cy = 60, R = 32 };
        SymbolBuilder.ApplyBodyPaint(volute, theme);
        body.Children.Add(volute);

        // Impeller vanes & central eye
        body.Children.Add(new VectorCircle { Cx = 62, Cy = 60, R = 18, Fill = "none", Stroke = theme.DetailStroke, StrokeWidth = 1.6, StrokeDashArray = "5,3" });
        body.Children.Add(new VectorPath { Data = "M 62 42 Q 72 52 62 60 Q 52 68 62 78 M 44 60 Q 54 50 62 60 Q 70 70 80 60", Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = 1.8 });
        var hub = new VectorCircle { Cx = 62, Cy = 60, R = 7 };
        SymbolBuilder.ApplyDarkShadePaint(hub, theme);
        body.Children.Add(hub);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GeneratePositiveDisplacementPump(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Left & right flanged ports
        var leftPipe = new VectorRect { X = 12, Y = 54, Width = 24, Height = 20 };
        SymbolBuilder.ApplyDarkShadePaint(leftPipe, theme);
        body.Children.Add(leftPipe);
        var rightPipe = new VectorRect { X = 92, Y = 54, Width = 24, Height = 20 };
        SymbolBuilder.ApplyDarkShadePaint(rightPipe, theme);
        body.Children.Add(rightPipe);

        // Figure-8 lobe housing
        var housing = new VectorRect { Id = "pd-housing", X = 32, Y = 26, Width = 64, Height = 76, Rx = 26, Ry = 26 };
        SymbolBuilder.ApplyBodyPaint(housing, theme);
        body.Children.Add(housing);

        // Twin meshing rotors
        foreach (double cy in new[] { 48.0, 80.0 })
        {
            var rotor = new VectorCircle { Cx = 64, Cy = cy, R = 14 };
            SymbolBuilder.ApplyLightShadePaint(rotor, theme);
            body.Children.Add(rotor);
            body.Children.Add(new VectorCircle { Cx = 64, Cy = cy, R = 4, Fill = theme.BodyStroke });
        }
        // Rotor mesh crosshairs
        body.Children.Add(SymbolBuilder.DetailLine(52, 48, 76, 48, theme, 1.5));
        body.Children.Add(SymbolBuilder.DetailLine(64, 36, 64, 60, theme, 1.5));
        body.Children.Add(SymbolBuilder.DetailLine(55, 71, 73, 89, theme, 1.5));
        body.Children.Add(SymbolBuilder.DetailLine(73, 71, 55, 89, theme, 1.5));

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateCentrifugalFan(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Base feet
        var feet = new VectorPolygon { Points = [(38, 102), (88, 102), (78, 86), (48, 86)] };
        SymbolBuilder.ApplyDarkShadePaint(feet, theme);
        body.Children.Add(feet);

        // Tangential outlet duct top-right
        var duct = new VectorRect { X = 60, Y = 20, Width = 46, Height = 24 };
        SymbolBuilder.ApplyBodyPaint(duct, theme);
        body.Children.Add(duct);
        var flange = new VectorRect { X = 106, Y = 16, Width = 6, Height = 32, Rx = 1 };
        SymbolBuilder.ApplyDarkShadePaint(flange, theme);
        body.Children.Add(flange);

        // Scroll casing
        var scroll = new VectorCircle { Id = "fan-scroll", Cx = 60, Cy = 60, R = 36 };
        SymbolBuilder.ApplyBodyPaint(scroll, theme);
        body.Children.Add(scroll);

        // Intake grill & curved radial blades
        body.Children.Add(new VectorCircle { Cx = 60, Cy = 60, R = 24, Fill = theme.CanvasBackground, FillOpacity = 0.28, Stroke = theme.BodyStroke, StrokeWidth = 1.6 });
        for (int a = 0; a < 6; a++)
        {
            double rad = a * Math.PI / 3.0;
            double x2 = 60 + Math.Cos(rad) * 22;
            double y2 = 60 + Math.Sin(rad) * 22;
            body.Children.Add(new VectorLine { X1 = 60, Y1 = 60, X2 = x2, Y2 = y2, Stroke = theme.BodyStroke, StrokeWidth = 2.0 });
        }
        var hub = new VectorCircle { Cx = 60, Cy = 60, R = 7 };
        SymbolBuilder.ApplyDarkShadePaint(hub, theme);
        body.Children.Add(hub);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateAxialFan(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Outer circular duct shroud
        var shroud = new VectorCircle { Id = "axial-shroud", Cx = 64, Cy = 62, R = 42 };
        SymbolBuilder.ApplyBodyPaint(shroud, theme);
        body.Children.Add(shroud);

        // Inner airflow bore
        body.Children.Add(new VectorCircle { Cx = 64, Cy = 62, R = 34, Fill = theme.CanvasBackground, FillOpacity = 0.35, Stroke = theme.BodyStroke, StrokeWidth = 1.6 });

        // 4 pitched blades
        foreach (string bladePath in new[]
        {
            "M 64 62 C 56 44 60 30 70 30 C 78 32 74 48 64 62 Z",
            "M 64 62 C 82 54 96 58 96 68 C 94 76 78 72 64 62 Z",
            "M 64 62 C 72 80 68 94 58 94 C 50 92 54 76 64 62 Z",
            "M 64 62 C 46 70 32 66 32 56 C 34 48 50 52 64 62 Z"
        })
        {
            var blade = new VectorPath { Data = bladePath };
            SymbolBuilder.ApplyDarkShadePaint(blade, theme);
            body.Children.Add(blade);
        }

        // Hub cap
        var hub = new VectorCircle { Cx = 64, Cy = 62, R = 10 };
        SymbolBuilder.ApplyBodyPaint(hub, theme);
        body.Children.Add(hub);
        body.Children.Add(new VectorCircle { Cx = 64, Cy = 62, R = 3.5, Fill = theme.BodyStroke });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateElectricMotor(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top terminal box
        var tbox = new VectorRect { X = 48, Y = 22, Width = 28, Height = 16, Rx = 2 };
        SymbolBuilder.ApplyDarkShadePaint(tbox, theme);
        body.Children.Add(tbox);

        // Mounting feet
        var footL = new VectorRect { X = 28, Y = 88, Width = 18, Height = 10, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(footL, theme);
        body.Children.Add(footL);
        var footR = new VectorRect { X = 74, Y = 88, Width = 18, Height = 10, Rx = 1.5 };
        SymbolBuilder.ApplyDarkShadePaint(footR, theme);
        body.Children.Add(footR);

        // Drive shaft on right
        var shaft = new VectorRect { X = 96, Y = 58, Width = 22, Height = 10, Rx = 1 };
        SymbolBuilder.ApplyDarkShadePaint(shaft, theme);
        body.Children.Add(shaft);

        // Fan cowl (left end)
        var cowl = new VectorPath { Data = "M 26 38 C 14 38 14 88 26 88 Z" };
        SymbolBuilder.ApplyDarkShadePaint(cowl, theme);
        body.Children.Add(cowl);

        // Main stator barrel
        var stator = new VectorRect { Id = "motor-stator", X = 26, Y = 36, Width = 70, Height = 54, Rx = 4 };
        SymbolBuilder.ApplyBodyPaint(stator, theme, verticalGradient: true);
        body.Children.Add(stator);

        // Cooling fins
        for (int i = 0; i < 5; i++)
        {
            double fy = 45 + i * 9;
            body.Children.Add(SymbolBuilder.DetailLine(32, fy, 88, fy, theme, 1.5));
        }

        // IEC 'M' emblem center badge
        body.Children.Add(new VectorCircle { Cx = 61, Cy = 63, R = 12, Fill = theme.CanvasBackground, FillOpacity = 0.85, Stroke = theme.BodyStroke, StrokeWidth = 1.4 });
        body.Children.Add(new VectorText { X = 61, Y = 63.5, Text = "M", FontSize = 13, FontWeight = "bold", Fill = theme.LabelColor });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 116);
        return doc;
    }

    private static ScadaSymbolDocument GenerateGearedMotor(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label, includeHorizontalGradient: false, includeVerticalGradient: true);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Terminal box on motor side
        var tbox = new VectorRect { X = 32, Y = 26, Width = 20, Height = 12, Rx = 2 };
        SymbolBuilder.ApplyDarkShadePaint(tbox, theme);
        body.Children.Add(tbox);

        // Motor section (left)
        var motor = new VectorRect { Id = "gearmotor-motor", X = 14, Y = 38, Width = 50, Height = 44, Rx = 6 };
        SymbolBuilder.ApplyBodyPaint(motor, theme, verticalGradient: true);
        body.Children.Add(motor);
        for (int i = 0; i < 4; i++)
            body.Children.Add(SymbolBuilder.DetailLine(20, 46 + i * 9, 58, 46 + i * 9, theme, 1.3));

        // Gearbox housing (right, offset downward)
        var gearbox = new VectorPath { Id = "gearmotor-box", Data = "M 64 34 L 96 40 L 96 92 L 64 92 Z" };
        SymbolBuilder.ApplyBodyPaint(gearbox, theme, verticalGradient: true);
        body.Children.Add(gearbox);

        // Gear emblem inside gearbox
        body.Children.Add(new VectorCircle { Cx = 80, Cy = 66, R = 10, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = 1.8, StrokeDashArray = "3,2" });
        body.Children.Add(new VectorCircle { Cx = 80, Cy = 66, R = 4, Fill = theme.BodyStroke });

        // Output shaft
        var shaft = new VectorRect { X = 96, Y = 61, Width = 22, Height = 10, Rx = 1 };
        SymbolBuilder.ApplyDarkShadePaint(shaft, theme);
        body.Children.Add(shaft);

        // Mounting foot under gearbox
        var foot = new VectorRect { X = 60, Y = 92, Width = 40, Height = 7, Rx = 1 };
        SymbolBuilder.ApplyDarkShadePaint(foot, theme);
        body.Children.Add(foot);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 116);
        return doc;
    }

    private static ScadaSymbolDocument GenerateMotorizedSlideGate(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Vertical material duct passage
        var topFlange = new VectorRect { X = 32, Y = 22, Width = 44, Height = 26 };
        SymbolBuilder.ApplyDarkShadePaint(topFlange, theme);
        body.Children.Add(topFlange);
        var botFlange = new VectorRect { X = 32, Y = 72, Width = 44, Height = 26 };
        SymbolBuilder.ApplyDarkShadePaint(botFlange, theme);
        body.Children.Add(botFlange);

        // Slide gate frame housing
        var frame = new VectorRect { Id = "gate-frame", X = 22, Y = 48, Width = 70, Height = 24, Rx = 2 };
        SymbolBuilder.ApplyBodyPaint(frame, theme);
        body.Children.Add(frame);

        // Opening bore window inside frame
        body.Children.Add(new VectorRect { X = 36, Y = 52, Width = 36, Height = 16, Fill = "#1A222B", Stroke = theme.BodyStroke, StrokeWidth = 1.3 });

        // Sliding knife-gate blade driven by ParamProps.Position (0=closed full width 36, 100=open width 4)
        var blade = new VectorRect
        {
            Id = "gate-blade",
            X = 36, Y = 53, Width = 18, Height = 14,
            Fill = theme.MaterialFill, Stroke = theme.BodyStroke, StrokeWidth = 1.2
        };
        blade.Bindings["width"] = "{{ 36 * (1 - Converter.Bounds(ParamProps.Position, 0, 100) / 100) }}";
        body.Children.Add(blade);

        // Side electric/pneumatic linear actuator cylinder
        var actuator = new VectorRect { X = 92, Y = 51, Width = 24, Height = 18, Rx = 3 };
        SymbolBuilder.ApplyDarkShadePaint(actuator, theme);
        body.Children.Add(actuator);
        body.Children.Add(new VectorText { X = 104, Y = 60.5, Text = "M", FontSize = 10, FontWeight = "bold", Fill = theme.BadgeTextColor });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 116);
        return doc;
    }

    private static ScadaSymbolDocument GenerateButterflyDamper(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top actuator box & stem
        var act = new VectorRect { X = 48, Y = 14, Width = 32, Height = 20, Rx = 3 };
        SymbolBuilder.ApplyDarkShadePaint(act, theme);
        body.Children.Add(act);
        body.Children.Add(new VectorText { X = 64, Y = 24.5, Text = "M", FontSize = 11, FontWeight = "bold", Fill = theme.BadgeTextColor });
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 34, X2 = 64, Y2 = 44, Stroke = theme.BodyStroke, StrokeWidth = 3.0 });

        // Circular duct ring
        var ring = new VectorCircle { Id = "damper-ring", Cx = 64, Cy = 72, R = 30 };
        SymbolBuilder.ApplyBodyPaint(ring, theme);
        body.Children.Add(ring);
        body.Children.Add(new VectorCircle { Cx = 64, Cy = 72, R = 23, Fill = theme.CanvasBackground, FillOpacity = 0.4, Stroke = theme.BodyStroke, StrokeWidth = 1.4 });

        // Rotating butterfly disc blade (0% = vertical closed 0 deg, 100% = horizontal open 90 deg)
        var discGroup = new VectorGroup { Id = "damper-disc", Transform = "rotate(45 64 72)" };
        discGroup.Bindings["transform"] = "{{ 'rotate(' + (Converter.Bounds(ParamProps.Position, 0, 100) * 0.9) + ' 64 72)' }}";
        discGroup.Children.Add(new VectorLine { X1 = 64, Y1 = 50, X2 = 64, Y2 = 94, Stroke = theme.BodyStroke, StrokeWidth = 4.2, StrokeLineCap = "round" });
        discGroup.Children.Add(new VectorCircle { Cx = 64, Cy = 72, R = 5, Fill = theme.AccentFill, Stroke = theme.BodyStroke, StrokeWidth = 1.5 });
        body.Children.Add(discGroup);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 118);
        return doc;
    }

    private static ScadaSymbolDocument GenerateDiverter2Way(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Y-chute housing
        var chute = new VectorPath
        {
            Id = "diverter2-body",
            Data = "M 50 16 L 78 16 L 78 46 L 106 96 L 84 106 L 64 72 L 44 106 L 22 96 L 50 46 Z"
        };
        SymbolBuilder.ApplyBodyPaint(chute, theme);
        body.Children.Add(chute);

        // Active flow path highlight arrows (ActivePath == 0 -> Left, 1 -> Right)
        var leftFlow = new VectorLine { Id = "path-left", X1 = 64, Y1 = 22, X2 = 36, Y2 = 96, Stroke = theme.MaterialFill, StrokeWidth = 4.5, StrokeLineCap = "round" };
        leftFlow.Bindings["display"] = "{{ eq(ParamProps.ActivePath, 0) ? 'inline' : 'none' }}";
        body.Children.Add(leftFlow);

        var rightFlow = new VectorLine { Id = "path-right", X1 = 64, Y1 = 22, X2 = 92, Y2 = 96, Stroke = theme.MaterialFill, StrokeWidth = 4.5, StrokeLineCap = "round", Display = "none" };
        rightFlow.Bindings["display"] = "{{ eq(ParamProps.ActivePath, 1) ? 'inline' : 'none' }}";
        body.Children.Add(rightFlow);

        // Pivoting internal flapper blade
        var blade = new VectorLine { Id = "diverter-blade", X1 = 64, Y1 = 68, X2 = 76, Y2 = 44, Stroke = theme.BodyStroke, StrokeWidth = 3.6, StrokeLineCap = "round" };
        blade.Bindings["x2"] = "{{ eq(ParamProps.ActivePath, 1) ? 52 : 76 }}";
        body.Children.Add(blade);
        body.Children.Add(new VectorCircle { Cx = 64, Cy = 68, R = 4.5, Fill = theme.AccentFill, Stroke = theme.BodyStroke, StrokeWidth = 1.5 });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateDiverter3Way(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // 3-leg pant-leg diverter body
        var chute = new VectorPath
        {
            Id = "diverter3-body",
            Data = "M 50 14 L 78 14 L 78 40 L 110 96 L 92 104 L 74 72 L 74 104 L 54 104 L 54 72 L 36 104 L 18 96 L 50 40 Z"
        };
        SymbolBuilder.ApplyBodyPaint(chute, theme);
        body.Children.Add(chute);

        // Path 0 (Left), Path 1 (Center), Path 2 (Right)
        var p0 = new VectorLine { Id = "path-0", X1 = 64, Y1 = 20, X2 = 28, Y2 = 96, Stroke = theme.MaterialFill, StrokeWidth = 4.0, StrokeLineCap = "round" };
        p0.Bindings["display"] = "{{ eq(ParamProps.ActivePath, 0) ? 'inline' : 'none' }}";
        body.Children.Add(p0);

        var p1 = new VectorLine { Id = "path-1", X1 = 64, Y1 = 20, X2 = 64, Y2 = 100, Stroke = theme.MaterialFill, StrokeWidth = 4.0, StrokeLineCap = "round", Display = "none" };
        p1.Bindings["display"] = "{{ eq(ParamProps.ActivePath, 1) ? 'inline' : 'none' }}";
        body.Children.Add(p1);

        var p2 = new VectorLine { Id = "path-2", X1 = 64, Y1 = 20, X2 = 100, Y2 = 96, Stroke = theme.MaterialFill, StrokeWidth = 4.0, StrokeLineCap = "round", Display = "none" };
        p2.Bindings["display"] = "{{ eq(ParamProps.ActivePath, 2) ? 'inline' : 'none' }}";
        body.Children.Add(p2);

        // Twin pivot hubs
        body.Children.Add(new VectorCircle { Cx = 54, Cy = 66, R = 4, Fill = theme.AccentFill, Stroke = theme.BodyStroke, StrokeWidth = 1.4 });
        body.Children.Add(new VectorCircle { Cx = 74, Cy = 66, R = 4, Fill = theme.AccentFill, Stroke = theme.BodyStroke, StrokeWidth = 1.4 });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GeneratePneumaticValve(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Pneumatic diaphragm dome actuator (ISA-5.1 half-moon dome)
        var dome = new VectorPath { Id = "valve-dome", Data = "M 36 42 A 28 24 0 0 1 92 42 Z" };
        SymbolBuilder.ApplyDarkShadePaint(dome, theme);
        body.Children.Add(dome);

        // Stem + positioner indicator
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 42, X2 = 64, Y2 = 76, Stroke = theme.BodyStroke, StrokeWidth = 3.0 });
        var posBox = new VectorRect { X = 68, Y = 50, Width = 14, Height = 12, Rx = 1.5 };
        SymbolBuilder.ApplyLightShadePaint(posBox, theme);
        body.Children.Add(posBox);

        // Pipe flanges left & right
        body.Children.Add(new VectorLine { X1 = 10, Y1 = 76, X2 = 24, Y2 = 76, Stroke = theme.BodyStroke, StrokeWidth = 4.0 });
        body.Children.Add(new VectorLine { X1 = 104, Y1 = 76, X2 = 118, Y2 = 76, Stroke = theme.BodyStroke, StrokeWidth = 4.0 });
        body.Children.Add(new VectorLine { X1 = 22, Y1 = 60, X2 = 22, Y2 = 92, Stroke = theme.BodyStroke, StrokeWidth = 3.0 });
        body.Children.Add(new VectorLine { X1 = 106, Y1 = 60, X2 = 106, Y2 = 92, Stroke = theme.BodyStroke, StrokeWidth = 3.0 });

        // Bowtie ISA valve body
        var bowtie = new VectorPolygon { Id = "valve-bowtie", Points = [(24, 58), (64, 76), (104, 58), (104, 94), (64, 76), (24, 94)] };
        SymbolBuilder.ApplyBodyPaint(bowtie, theme);
        body.Children.Add(bowtie);

        // Globe center seat circle
        var seat = new VectorCircle { Cx = 64, Cy = 76, R = 7 };
        SymbolBuilder.ApplyDarkShadePaint(seat, theme);
        body.Children.Add(seat);

        // Live opening indicator bar below valve
        body.Children.Add(new VectorRect { X = 34, Y = 100, Width = 60, Height = 6, Rx = 2, Fill = "#1E252D", Stroke = theme.BodyStroke, StrokeWidth = 1.0 });
        var bar = new VectorRect { Id = "valve-pos-bar", X = 35, Y = 101, Width = 29, Height = 4, Rx = 1, Fill = theme.MaterialFill };
        bar.Bindings["width"] = "{{ 58 * (Converter.Bounds(ParamProps.Position, 0, 100) / 100) }}";
        body.Children.Add(bar);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateMotorizedValve(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Electric rotary actuator housing ('M')
        var act = new VectorRect { Id = "valve-actuator", X = 44, Y = 16, Width = 40, Height = 28, Rx = 4 };
        SymbolBuilder.ApplyDarkShadePaint(act, theme);
        body.Children.Add(act);
        body.Children.Add(new VectorText { X = 64, Y = 30.5, Text = "M", FontSize = 14, FontWeight = "bold", Fill = theme.BadgeTextColor });

        // Stem
        body.Children.Add(new VectorLine { X1 = 64, Y1 = 44, X2 = 64, Y2 = 76, Stroke = theme.BodyStroke, StrokeWidth = 3.0 });

        // Flanges
        body.Children.Add(new VectorLine { X1 = 10, Y1 = 76, X2 = 24, Y2 = 76, Stroke = theme.BodyStroke, StrokeWidth = 4.0 });
        body.Children.Add(new VectorLine { X1 = 104, Y1 = 76, X2 = 118, Y2 = 76, Stroke = theme.BodyStroke, StrokeWidth = 4.0 });

        // Bowtie body
        var bowtie = new VectorPolygon { Id = "mvalve-bowtie", Points = [(24, 58), (64, 76), (104, 58), (104, 94), (64, 76), (24, 94)] };
        SymbolBuilder.ApplyBodyPaint(bowtie, theme);
        body.Children.Add(bowtie);

        // Live opening bar
        body.Children.Add(new VectorRect { X = 34, Y = 100, Width = 60, Height = 6, Rx = 2, Fill = "#1E252D", Stroke = theme.BodyStroke, StrokeWidth = 1.0 });
        var bar = new VectorRect { Id = "mvalve-pos-bar", X = 35, Y = 101, Width = 29, Height = 4, Rx = 1, Fill = theme.MaterialFill };
        bar.Bindings["width"] = "{{ 58 * (Converter.Bounds(ParamProps.Position, 0, 100) / 100) }}";
        body.Children.Add(bar);

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 120);
        return doc;
    }

    private static ScadaSymbolDocument GenerateCheckValve(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Pipe stubs & flanges
        body.Children.Add(new VectorLine { X1 = 10, Y1 = 64, X2 = 28, Y2 = 64, Stroke = theme.BodyStroke, StrokeWidth = 4.0 });
        body.Children.Add(new VectorLine { X1 = 100, Y1 = 64, X2 = 118, Y2 = 64, Stroke = theme.BodyStroke, StrokeWidth = 4.0 });
        body.Children.Add(new VectorLine { X1 = 28, Y1 = 44, X2 = 28, Y2 = 84, Stroke = theme.BodyStroke, StrokeWidth = 3.2 });
        body.Children.Add(new VectorLine { X1 = 100, Y1 = 44, X2 = 100, Y2 = 84, Stroke = theme.BodyStroke, StrokeWidth = 3.2 });

        // Valve body container
        var box = new VectorRect { Id = "check-body", X = 28, Y = 46, Width = 72, Height = 36, Rx = 3 };
        SymbolBuilder.ApplyBodyPaint(box, theme);
        body.Children.Add(box);

        // Diagonal swing-check bar + arrow (ISO-10628)
        body.Children.Add(new VectorLine { X1 = 36, Y1 = 50, X2 = 90, Y2 = 76, Stroke = theme.BodyStroke, StrokeWidth = 2.8, StrokeLineCap = "round" });
        body.Children.Add(new VectorCircle { Cx = 36, Cy = 50, R = 3.5, Fill = theme.BodyStroke });
        body.Children.Add(new VectorPolygon { Points = [(90, 76), (78, 76), (84, 67)], Fill = theme.BodyStroke });

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 114);
        return doc;
    }

    private static ScadaSymbolDocument GenerateStorageTank(SymbolDescriptor desc, ScadaTheme theme, string? label)
    {
        ScadaSymbolDocument doc = SymbolBuilder.CreateBase(desc, theme, label);
        const string outline = "M 30 30 A 34 14 0 0 1 98 30 L 98 94 A 34 14 0 0 1 30 94 Z";

        doc.ClipPaths.Add(new VectorClipPath
        {
            Id = "tank-clip",
            Shapes = [new VectorPath { Data = "M 32 31 A 32 12 0 0 1 96 31 L 96 93 A 32 12 0 0 1 32 93 Z" }]
        });

        VectorGroup body = SymbolBuilder.CreateRotatableBodyGroup();

        // Top & side process nozzles
        var topNozzle = new VectorRect { X = 58, Y = 8, Width = 12, Height = 10 };
        SymbolBuilder.ApplyDarkShadePaint(topNozzle, theme);
        body.Children.Add(topNozzle);
        var sideNozzle = new VectorRect { X = 16, Y = 80, Width = 14, Height = 10 };
        SymbolBuilder.ApplyDarkShadePaint(sideNozzle, theme);
        body.Children.Add(sideNozzle);
        var outNozzle = new VectorRect { X = 98, Y = 80, Width = 14, Height = 10 };
        SymbolBuilder.ApplyDarkShadePaint(outNozzle, theme);
        body.Children.Add(outNozzle);

        // Tank shell
        var shell = new VectorPath { Id = "tank-shell", Data = outline };
        SymbolBuilder.ApplyBodyPaint(shell, theme);
        body.Children.Add(shell);

        // Live clipped liquid fill (y: 19..105, height 86)
        body.Children.Add(SymbolBuilder.BuildFillLevelRect("tank-fill", 30, 19, 68, 86, "tank-clip", theme));
        body.Children.Add(new VectorPath { Data = outline, Fill = "none", Stroke = theme.BodyStroke, StrokeWidth = theme.StrokeWidth, Bindings = { ["stroke"] = SymbolBuilder.StrokeExpr } });

        // Weld seams & sight-glass scale ticks
        body.Children.Add(SymbolBuilder.DetailLine(30, 30, 98, 30, theme, 1.3));
        body.Children.Add(SymbolBuilder.DetailLine(30, 94, 98, 94, theme, 1.3));
        for (int i = 0; i < 5; i++)
        {
            double ty = 38 + i * 12;
            body.Children.Add(SymbolBuilder.DetailLine(87, ty, 95, ty, theme, 1.4));
        }

        doc.Nodes.Add(body);
        SymbolBuilder.AppendStandardOverlays(doc, theme, 122);
        return doc;
    }
}

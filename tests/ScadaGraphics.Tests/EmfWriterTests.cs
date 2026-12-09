using ScadaGraphics.Core.Catalog;
using ScadaGraphics.Core.Export.Emf;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class EmfWriterTests
{
    [Fact]
    public void EmfWriter_ProducesSpecCompliantBinaryHeader_BoundsFrame_ExtCreatePen_PolyFillMode_AndPolyBezierTo16()
    {
        // Curved SVG path (cubic Bezier + arc + line + close) + rotated rect + text
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128">
              <g transform="rotate(90 64 64)">
                <path d="M 20 30 C 40 10 88 10 108 30 A 20 20 0 0 1 108 90 L 20 90 Z"
                      fill="#526B82" stroke="#22262B" stroke-width="2" fill-rule="evenodd" />
                <rect x="30" y="40" width="40" height="20" rx="4" fill="#26A84C" stroke="#111" stroke-width="1.5" />
                <circle cx="64" cy="64" r="12" fill="#E02424" stroke="#000" />
              </g>
              <text x="64" y="118" font-family="Arial" font-size="12" font-weight="bold" text-anchor="middle" fill="#111111">P-101</text>
            </svg>
            """;

        byte[] emf = SvgToEmfConverter.Convert(svg);
        EmfValidationReport report = EmfValidator.Validate(emf);

        Assert.True(report.IsValid, string.Join("; ", report.Errors));
        Assert.Equal(EmfWriter.EmfSignature, report.Signature);
        Assert.Equal(EmfWriter.EmfVersion, report.Version);
        Assert.Equal((uint)emf.Length, report.DeclaredBytes);
        Assert.Equal(report.DeclaredRecords, report.ParsedRecords);
        Assert.Equal(EmfWriter.EMR_EOF, report.RecordTypes[^1]);
        Assert.True(report.Handles >= 2);

        // Verify required GDI records from spec
        Assert.Contains(EmfWriter.EMR_EXTCREATEPEN, report.RecordTypes);
        Assert.Contains(EmfWriter.EMR_SETPOLYFILLMODE, report.RecordTypes);
        Assert.Contains(EmfWriter.EMR_POLYBEZIERTO16, report.RecordTypes);
        Assert.Contains(EmfWriter.EMR_EXTTEXTOUTW, report.RecordTypes);

        // Bounds & Frame proportionality (96 DPI -> 2540/96 = 26.4583 hundredths of mm per px)
        Assert.True(report.Bounds.Right > report.Bounds.Left);
        Assert.True(report.Bounds.Bottom > report.Bounds.Top);
        int expectedFrameWidth = (int)Math.Round((report.Bounds.Right - report.Bounds.Left) * 2540.0 / 96.0);
        int actualFrameWidth = report.Frame.Right - report.Frame.Left;
        Assert.InRange(Math.Abs(actualFrameWidth - expectedFrameWidth), 0, 30);
    }

    [Fact]
    public void EmfWriter_HandlesEmptySvgAndDisplayNoneSafely()
    {
        const string emptySvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
              <rect x="0" y="0" width="64" height="64" display="none" fill="#FF0000" />
            </svg>
            """;

        byte[] emf = SvgToEmfConverter.Convert(emptySvg);
        EmfValidationReport report = EmfValidator.Validate(emf);
        Assert.True(report.IsValid, string.Join("; ", report.Errors));
        Assert.Equal(EmfWriter.EMR_EOF, report.RecordTypes[^1]);
    }

    [Fact]
    public void EmfValidator_RejectsCorruptStreams()
    {
        Assert.False(EmfValidator.Validate([]).IsValid);
        Assert.False(EmfValidator.Validate(new byte[200]).IsValid);

        string svg = SvgHmiCompiler.CompileStaticSvg(SymbolCatalog.Generate("silo-conical", ScadaThemeRegistry.Isa101));
        byte[] valid = SvgToEmfConverter.Convert(svg);
        // Truncate last 4 bytes -> must fail validation
        Assert.False(EmfValidator.Validate(valid[..^4]).IsValid);
    }

    [Fact]
    public void EmfWriter_HandlesNegativeOriginViewBox_QuadraticBezier_RelativeArcs_AndFlippedScale()
    {
        const string edgeSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="-50 -50 100 100">
              <g transform="scale(-1 1)">
                <path d="M -30 -20 Q 0 -45 30 -20 T 40 20 a 15 10 25 0 1 -60 10 z" fill="#4682B4" stroke="#111111" stroke-width="2" />
                <ellipse cx="0" cy="0" rx="18" ry="9" fill="#E6A800" stroke="#222" />
              </g>
            </svg>
            """;

        byte[] emf = SvgToEmfConverter.Convert(edgeSvg);
        EmfValidationReport report = EmfValidator.Validate(emf);
        Assert.True(report.IsValid, string.Join("; ", report.Errors));
        Assert.Contains(EmfWriter.EMR_POLYBEZIERTO16, report.RecordTypes);
    }

    [Fact]
    public void EmfWriter_ClipsConicalSiloFill_KeepsConsistentViewportBoundsAcrossStates_AndRecyclesGdiHandles()
    {
        var siloDoc = SymbolCatalog.Generate("silo-conical", ScadaThemeRegistry.Isa101);
        string svghmi = SvgHmiCompiler.CompileWidget(siloDoc);

        string svgState0 = Core.Rtpu.RtpuSvgSimulator.EvaluateToStandardSvg(svghmi, new Dictionary<string, Core.Rtpu.RtpuValue>
        {
            ["State"] = Core.Rtpu.RtpuValue.FromNumber(0),
            ["FillLevel"] = Core.Rtpu.RtpuValue.FromNumber(70),
            ["Rotation"] = Core.Rtpu.RtpuValue.FromNumber(0)
        });
        string svgState2 = Core.Rtpu.RtpuSvgSimulator.EvaluateToStandardSvg(svghmi, new Dictionary<string, Core.Rtpu.RtpuValue>
        {
            ["State"] = Core.Rtpu.RtpuValue.FromNumber(2),
            ["FillLevel"] = Core.Rtpu.RtpuValue.FromNumber(70),
            ["Rotation"] = Core.Rtpu.RtpuValue.FromNumber(0)
        });
        string svgRot90 = Core.Rtpu.RtpuSvgSimulator.EvaluateToStandardSvg(svghmi, new Dictionary<string, Core.Rtpu.RtpuValue>
        {
            ["State"] = Core.Rtpu.RtpuValue.FromNumber(1),
            ["FillLevel"] = Core.Rtpu.RtpuValue.FromNumber(70),
            ["Rotation"] = Core.Rtpu.RtpuValue.FromNumber(90)
        });

        EmfValidationReport r0 = EmfValidator.Validate(SvgToEmfConverter.Convert(svgState0));
        EmfValidationReport r2 = EmfValidator.Validate(SvgToEmfConverter.Convert(svgState2));
        EmfValidationReport r90 = EmfValidator.Validate(SvgToEmfConverter.Convert(svgRot90));

        Assert.True(r0.IsValid && r2.IsValid && r90.IsValid);

        // ClipPath records must be emitted for conical silo fill clipping
        Assert.Contains(EmfWriter.EMR_SAVEDC, r0.RecordTypes);
        Assert.Contains(EmfWriter.EMR_SELECTCLIPPATH, r0.RecordTypes);
        Assert.Contains(EmfWriter.EMR_RESTOREDC, r0.RecordTypes);

        // Bounds and Frame must remain identically locked to the 128x128 viewBox across all states & rotations
        Assert.Equal((0, 0, 128, 128), r0.Bounds);
        Assert.Equal(r0.Bounds, r2.Bounds);
        Assert.Equal(r0.Bounds, r90.Bounds);
        Assert.Equal(r0.Frame, r2.Frame);
        Assert.Equal(r0.Frame, r90.Frame);

        // GDI handle table recycling keeps handle count minimal (<= 6 instead of 30+)
        Assert.True(r0.Handles <= 6, $"Expected recycled GDI handles <= 6, got {r0.Handles}.");
        Assert.True(r2.Handles <= 6, $"Expected recycled GDI handles <= 6, got {r2.Handles}.");
    }

    [Fact]
    public void EmfWriter_PreservesRotatedRoundedRect_SupportsUseRef_AndDashedGeometricPen()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 128 128">
              <defs>
                <circle id="reusable-dot" cx="10" cy="10" r="6" fill="#26A84C" />
              </defs>
              <g transform="rotate(90 64 64)">
                <rect x="24" y="34" width="80" height="40" rx="8" ry="8" fill="#526B82" stroke="#111" stroke-width="2" stroke-dasharray="4,2" />
              </g>
              <use xlink:href="#reusable-dot" x="40" y="50" />
            </svg>
            """;

        byte[] emf = SvgToEmfConverter.Convert(svg);
        EmfValidationReport report = EmfValidator.Validate(emf);
        Assert.True(report.IsValid, string.Join("; ", report.Errors));
        // Rotated rounded rect must emit Bezier curves (not degrade to a sharp polygon)
        Assert.Contains(EmfWriter.EMR_POLYBEZIERTO16, report.RecordTypes);
        // <use> must emit the referenced circle
        Assert.Contains(EmfWriter.EMR_ELLIPSE, report.RecordTypes);
    }
}

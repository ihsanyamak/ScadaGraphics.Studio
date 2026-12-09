using ScadaGraphics.Core.Catalog;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;
using ScadaGraphics.Rendering.Skia;
using Xunit;

namespace ScadaGraphics.Tests;

public sealed class SkiaAndCitectBmpTests
{
    private readonly SkiaSvgRenderer _renderer = new();

    [Fact]
    public void RenderPng_Supports1x2x4xHiDpi_WithValidPngHeaderAndDimensions()
    {
        string svg = SvgHmiCompiler.CompileStaticSvg(SymbolCatalog.Generate("centrifugal-pump", ScadaThemeRegistry.ClassicWinCc));

        foreach (int scale in new[] { 1, 2, 4 })
        {
            byte[] png = _renderer.RenderPng(svg, 64, 64, background: null, scale: scale);
            Assert.True(png.Length > 200);
            // PNG magic signature
            Assert.Equal(0x89, png[0]);
            Assert.Equal((byte)'P', png[1]);
            Assert.Equal((byte)'N', png[2]);
            Assert.Equal((byte)'G', png[3]);

            // Big-endian IHDR width & height at bytes 16..23
            int w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            int h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            Assert.Equal(64 * scale, w);
            Assert.Equal(64 * scale, h);
        }
    }

    [Fact]
    public void CitectChromaKeyBmp_HasZeroMagentaHaloFringeOnDiagonalAndCurvedEdges()
    {
        // High-contrast dark-gray circle & diagonal line on transparent canvas -> worst case for AA halo!
        const string edgeStressSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128">
              <circle cx="64" cy="64" r="44" fill="#304050" stroke="#182028" stroke-width="4" />
              <line x1="16" y1="112" x2="112" y2="16" stroke="#26A84C" stroke-width="6" />
            </svg>
            """;

        HmiColor chromaKey = HmiColor.FromRgb(255, 0, 255); // Classic Citect magenta chroma key
        byte[] bmp = _renderer.RenderCitectBmp(edgeStressSvg, 128, 128, CitectBmpMode.ChromaKeyNonAa, chromaKey);

        var (w, h, pixels) = Bmp24Writer.DecodeBmp24(bmp);
        Assert.Equal(128, w);
        Assert.Equal(128, h);

        int chromaCount = 0;
        int fgCount = 0;
        int haloViolations = 0;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                HmiColor p = pixels[x, y];
                if (p.R == 255 && p.G == 0 && p.B == 255)
                {
                    chromaCount++;
                    continue;
                }

                fgCount++;
                // No foreground pixel in this artwork contains magenta (high R + high B with low G).
                // Any pixel with R > 120 && B > 120 && G < 100 would prove magenta chroma bleed/halo!
                if (p.R > 120 && p.B > 120 && p.G < 100)
                {
                    haloViolations++;
                }
            }
        }

        Assert.True(chromaCount > 1000, "Expected chroma-key background pixels.");
        Assert.True(fgCount > 1000, "Expected foreground equipment pixels.");
        Assert.Equal(0, haloViolations);
    }

    [Fact]
    public void CitectMatteBmp_CompositesOntoExactTargetBackground_WithValid24BitDibStructure()
    {
        string svg = SvgHmiCompiler.CompileStaticSvg(SymbolCatalog.Generate("electric-motor", ScadaThemeRegistry.ClassicWinCc));
        HmiColor matte = HmiColor.FromRgb(0xC0, 0xC0, 0xC0);

        byte[] bmp = _renderer.RenderCitectBmp(svg, 96, 96, CitectBmpMode.MatteBackground, matte);
        var (w, h, pixels) = Bmp24Writer.DecodeBmp24(bmp);

        Assert.Equal(96, w);
        Assert.Equal(96, h);
        // Corner pixels must be exact Citect canvas gray #C0C0C0
        Assert.Equal(matte, pixels[0, 0]);
        Assert.Equal(matte, pixels[95, 0]);
        Assert.Equal(matte, pixels[0, 95]);
        Assert.Equal(matte, pixels[95, 95]);
    }

    [Fact]
    public void EveryCatalogSymbol_RendersCleanPngAndZeroHaloCitectChromaKeyBmp()
    {
        HmiColor chromaKey = HmiColor.FromRgb(255, 0, 255);

        foreach (var desc in SymbolCatalog.All)
        {
            string svg = SvgHmiCompiler.CompileStaticSvg(SymbolCatalog.Generate(desc.Id, ScadaThemeRegistry.Isa101, "T1"));
            byte[] png = _renderer.RenderPng(svg, 64, 64, scale: 1);
            Assert.True(png.Length > 100, $"PNG render failed for '{desc.Id}'.");

            byte[] bmp = _renderer.RenderCitectBmp(svg, 64, 64, CitectBmpMode.ChromaKeyNonAa, chromaKey);
            var (w, h, pixels) = Bmp24Writer.DecodeBmp24(bmp);
            Assert.Equal(64, w);
            Assert.Equal(64, h);

            int fgPixels = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    HmiColor p = pixels[x, y];
                    if (p.R == 255 && p.G == 0 && p.B == 255) continue;
                    fgPixels++;
                    Assert.False(p.R > 200 && p.B > 200 && p.G < 80,
                        $"Symbol '{desc.Id}' leaked magenta halo pixel ({p.R},{p.G},{p.B}) at ({x},{y}).");
                }
            }

            Assert.True(fgPixels > 50, $"Symbol '{desc.Id}' produced blank Citect BMP.");
        }
    }

    [Fact]
    public void CitectBmp_SupportsOddDimensions_StateRegistrationAlignment_AndOpaqueMatteGuarantee()
    {
        var doc = SymbolCatalog.Generate("silo-conical", ScadaThemeRegistry.Isa101);
        string svghmi = SvgHmiCompiler.CompileWidget(doc);
        string svg0 = Core.Rtpu.RtpuSvgSimulator.EvaluateToStandardSvg(svghmi);
        string svg2 = Core.Rtpu.RtpuSvgSimulator.EvaluateToStandardSvg(svghmi, new Dictionary<string, Core.Rtpu.RtpuValue>
        {
            ["State"] = Core.Rtpu.RtpuValue.FromNumber(2)
        });

        HmiColor chroma = HmiColor.FromRgb(255, 0, 255);
        byte[] oddBmp = _renderer.RenderCitectBmp(svg0, 65, 63, CitectBmpMode.ChromaKeyNonAa, chroma);
        var (ow, oh, _) = Bmp24Writer.DecodeBmp24(oddBmp);
        Assert.Equal(65, ow);
        Assert.Equal(63, oh);

        // State 0 vs State 2 pixel registration on row y=50 must match identically
        var (_, _, px0) = Bmp24Writer.DecodeBmp24(_renderer.RenderCitectBmp(svg0, 128, 128, CitectBmpMode.ChromaKeyNonAa, chroma));
        var (_, _, px2) = Bmp24Writer.DecodeBmp24(_renderer.RenderCitectBmp(svg2, 128, 128, CitectBmpMode.ChromaKeyNonAa, chroma));
        int left0 = Enumerable.Range(0, 128).First(x => px0[x, 50] != chroma);
        int left2 = Enumerable.Range(0, 128).First(x => px2[x, 50] != chroma);
        Assert.Equal(left0, left2);

        // Even if caller supplies semi-transparent matte alpha, corner pixels must stay exact un-darkened RGB (#C0C0C0)
        HmiColor semiMatte = HmiColor.FromArgb(0x80, 0xC0, 0xC0, 0xC0);
        var (_, _, mattePx) = Bmp24Writer.DecodeBmp24(_renderer.RenderCitectBmp(svg0, 64, 64, CitectBmpMode.MatteBackground, semiMatte));
        Assert.Equal(HmiColor.FromRgb(0xC0, 0xC0, 0xC0), mattePx[0, 0]);
    }
}

using System.Text;
using System.Xml.Linq;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.Themes;
using SkiaSharp;
using Svg.Skia;

namespace ScadaGraphics.Rendering.Skia;

/// <summary>
/// SkiaSharp + <c>Svg.Skia</c> rendering backend producing HiDPI <c>.png</c> assets,
/// Avalonia BGRA preview bitmaps, and halo-free Classic Citect SCADA <c>.bmp</c> assets
/// (both non-anti-aliased binary chroma-key mode and matte-composited background mode).
/// </summary>
public sealed class SkiaSvgRenderer : IRasterExportBackend
{
    public byte[] RenderPng(string standardSvgXml, int width, int height, HmiColor? background = null, int scale = 1)
    {
        int s = Math.Clamp(scale, 1, 4);
        int w = Math.Clamp(width * s, 1, 4096);
        int h = Math.Clamp(height * s, 1, 4096);

        using SKBitmap bitmap = RenderToSkBitmap(standardSvgXml, w, h, background, forceCrispEdges: false);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public (byte[] BgraPixels, int Width, int Height) RenderBgra(string standardSvgXml, int width, int height, HmiColor? background = null)
    {
        int w = Math.Clamp(width, 1, 4096);
        int h = Math.Clamp(height, 1, 4096);

        using SKBitmap bitmap = RenderToSkBitmap(standardSvgXml, w, h, background, forceCrispEdges: false);
        byte[] bgra = ConvertToBgra8888(bitmap);
        return (bgra, w, h);
    }

    public byte[] RenderCitectBmp(
        string standardSvgXml,
        int width,
        int height,
        CitectBmpMode mode,
        HmiColor chromaOrMatteColor,
        byte alphaThreshold = 128)
    {
        int w = Math.Clamp(width, 1, 4096);
        int h = Math.Clamp(height, 1, 4096);

        if (mode == CitectBmpMode.MatteBackground)
        {
            // Force opaque matte background so premultiplied RGB extraction matches exact target screen color
            HmiColor opaqueMatte = HmiColor.FromRgb(chromaOrMatteColor.R, chromaOrMatteColor.G, chromaOrMatteColor.B);
            using SKBitmap bmp = RenderToSkBitmap(standardSvgXml, w, h, opaqueMatte, forceCrispEdges: false);
            byte[] rgb = ExtractRgb24(bmp);
            return Bmp24Writer.EncodeFromRgb24TopDown(rgb, w, h);
        }

        // Non-AA binary chroma-key mode:
        // 1. Render on completely transparent canvas (alpha=0) with crispEdges hint so zero chroma color blends in.
        // 2. Apply hard alpha threshold and unpremultiply foreground RGB so EVERY pixel is strictly either
        //    exact chromaKey or pure unblended foreground (0% halo/fringe on Citect Swap Colors -> Transparent).
        using SKBitmap transparentBmp = RenderToSkBitmap(standardSvgXml, w, h, background: null, forceCrispEdges: true);
        byte[] rgbChroma = ApplyNonAaChromaKey(transparentBmp, chromaOrMatteColor, alphaThreshold);
        return Bmp24Writer.EncodeFromRgb24TopDown(rgbChroma, w, h);
    }

    public (byte[] BgraPixels, int Width, int Height) RenderCitectPreviewBgra(
        string standardSvgXml,
        int width,
        int height,
        CitectBmpMode mode,
        HmiColor chromaOrMatteColor,
        byte alphaThreshold = 128)
    {
        byte[] bmpBytes = RenderCitectBmp(standardSvgXml, width, height, mode, chromaOrMatteColor, alphaThreshold);
        var (w, h, pixels) = Bmp24Writer.DecodeBmp24(bmpBytes);
        byte[] bgra = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                HmiColor c = pixels[x, y];
                int idx = (y * w + x) * 4;
                bgra[idx] = c.B;
                bgra[idx + 1] = c.G;
                bgra[idx + 2] = c.R;
                bgra[idx + 3] = 255;
            }
        }
        return (bgra, w, h);
    }

    private static SKBitmap RenderToSkBitmap(string standardSvgXml, int width, int height, HmiColor? background, bool forceCrispEdges)
    {
        string svgToLoad = forceCrispEdges ? InjectCrispEdges(standardSvgXml) : standardSvgXml;

        using var svg = new SKSvg();
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(svgToLoad));
        svg.Load(ms);

        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        using var canvas = new SKCanvas(bitmap);

        if (background.HasValue)
        {
            HmiColor bg = background.Value;
            canvas.Clear(new SKColor(bg.R, bg.G, bg.B, bg.A));
        }
        else
        {
            canvas.Clear(SKColors.Transparent);
        }

        if (svg.Picture is not null)
        {
            SKRect cull = svg.Picture.CullRect;
            float srcW = cull.Width > 0 ? cull.Width : width;
            float srcH = cull.Height > 0 ? cull.Height : height;

            float scale = Math.Min(width / srcW, height / srcH);
            float dx = (width - srcW * scale) * 0.5f - cull.Left * scale;
            float dy = (height - srcH * scale) * 0.5f - cull.Top * scale;

            canvas.Save();
            canvas.Translate(dx, dy);
            canvas.Scale(scale, scale);
            canvas.DrawPicture(svg.Picture);
            canvas.Restore();
        }

        canvas.Flush();
        return bitmap;
    }

    private static string InjectCrispEdges(string svgXml)
    {
        try
        {
            XDocument doc = RtpuSvgSimulator.ParseXmlSafely(svgXml);
            if (doc.Root is not null)
            {
                doc.Root.SetAttributeValue("shape-rendering", "crispEdges");
                doc.Root.SetAttributeValue("text-rendering", "geometricPrecision");
            }
            return doc.ToString(SaveOptions.DisableFormatting);
        }
        catch
        {
            return svgXml;
        }
    }

    private static byte[] ApplyNonAaChromaKey(SKBitmap rgbaPremulBitmap, HmiColor chromaKey, byte alphaThreshold)
    {
        int w = rgbaPremulBitmap.Width;
        int h = rgbaPremulBitmap.Height;
        byte[] rgb = new byte[w * h * 3];
        ReadOnlySpan<byte> src = rgbaPremulBitmap.GetPixelSpan();

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int si = (y * w + x) * 4;
                int di = (y * w + x) * 3;
                byte a = src[si + 3];

                if (a < alphaThreshold)
                {
                    rgb[di] = chromaKey.R;
                    rgb[di + 1] = chromaKey.G;
                    rgb[di + 2] = chromaKey.B;
                }
                else
                {
                    // Unpremultiply from transparent canvas -> pure foreground RGB with zero chroma contamination
                    double invA = 255.0 / a;
                    byte r = (byte)Math.Clamp((int)Math.Round(src[si] * invA), 0, 255);
                    byte g = (byte)Math.Clamp((int)Math.Round(src[si + 1] * invA), 0, 255);
                    byte b = (byte)Math.Clamp((int)Math.Round(src[si + 2] * invA), 0, 255);

                    // Prevent accidental foreground-chroma collision
                    if (r == chromaKey.R && g == chromaKey.G && b == chromaKey.B)
                        b = b == 255 ? (byte)254 : (byte)(b + 1);

                    rgb[di] = r;
                    rgb[di + 1] = g;
                    rgb[di + 2] = b;
                }
            }
        }

        return rgb;
    }

    private static byte[] ExtractRgb24(SKBitmap rgbaPremulBitmap)
    {
        int w = rgbaPremulBitmap.Width;
        int h = rgbaPremulBitmap.Height;
        byte[] rgb = new byte[w * h * 3];
        ReadOnlySpan<byte> src = rgbaPremulBitmap.GetPixelSpan();

        for (int i = 0, j = 0; i < w * h * 4; i += 4, j += 3)
        {
            rgb[j] = src[i];
            rgb[j + 1] = src[i + 1];
            rgb[j + 2] = src[i + 2];
        }

        return rgb;
    }

    private static byte[] ConvertToBgra8888(SKBitmap rgbaBitmap)
    {
        int w = rgbaBitmap.Width;
        int h = rgbaBitmap.Height;
        byte[] bgra = new byte[w * h * 4];
        ReadOnlySpan<byte> src = rgbaBitmap.GetPixelSpan();

        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = src[i + 2];     // B
            bgra[i + 1] = src[i + 1]; // G
            bgra[i + 2] = src[i];     // R
            bgra[i + 3] = src[i + 3]; // A
        }

        return bgra;
    }
}

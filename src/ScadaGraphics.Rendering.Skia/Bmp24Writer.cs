using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Rendering.Skia;

/// <summary>
/// Pure-C# 24-bit uncompressed Windows DIB (<c>.bmp</c>, <c>BI_RGB</c>) encoder.
/// Works identically across Windows and Linux without GDI+ dependencies and is accepted natively
/// by Classic Citect SCADA (7.10 / 7.50 / 2016) Graphics Builder.
/// </summary>
public static class Bmp24Writer
{
    public static byte[] EncodeFromRgb24TopDown(byte[] rgbPixels, int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "BMP dimensions must be positive.");
        if (rgbPixels.Length < width * height * 3)
            throw new ArgumentException("RGB pixel buffer is smaller than width * height * 3.", nameof(rgbPixels));

        int rowBytes = width * 3;
        int stride = (rowBytes + 3) & ~3;
        int pixelDataSize = stride * height;
        int fileSize = 54 + pixelDataSize;

        byte[] bmp = new byte[fileSize];
        using var ms = new MemoryStream(bmp);
        using var bw = new BinaryWriter(ms);

        // BITMAPFILEHEADER (14 bytes)
        bw.Write((byte)'B');
        bw.Write((byte)'M');
        bw.Write(fileSize);      // bfSize
        bw.Write((ushort)0);     // bfReserved1
        bw.Write((ushort)0);     // bfReserved2
        bw.Write(54);            // bfOffBits

        // BITMAPINFOHEADER (40 bytes)
        bw.Write(40);            // biSize
        bw.Write(width);         // biWidth
        bw.Write(height);        // biHeight (positive = bottom-up DIB, universal Citect compatibility)
        bw.Write((ushort)1);     // biPlanes
        bw.Write((ushort)24);    // biBitCount
        bw.Write(0);             // biCompression = BI_RGB
        bw.Write(pixelDataSize); // biSizeImage
        bw.Write(3780);          // biXPelsPerMeter (~96 DPI)
        bw.Write(3780);          // biYPelsPerMeter (~96 DPI)
        bw.Write(0);             // biClrUsed
        bw.Write(0);             // biClrImportant

        byte[] rowPad = new byte[stride - rowBytes];
        // Write scanlines bottom-up in BGR order
        for (int y = height - 1; y >= 0; y--)
        {
            int rowStart = y * width * 3;
            for (int x = 0; x < width; x++)
            {
                int i = rowStart + x * 3;
                bw.Write(rgbPixels[i + 2]); // B
                bw.Write(rgbPixels[i + 1]); // G
                bw.Write(rgbPixels[i]);     // R
            }
            if (rowPad.Length > 0)
                bw.Write(rowPad);
        }

        return bmp;
    }

    public static (int Width, int Height, HmiColor[,] Pixels) DecodeBmp24(byte[] bmpData)
    {
        if (bmpData.Length < 54 || bmpData[0] != (byte)'B' || bmpData[1] != (byte)'M')
            throw new InvalidDataException("Invalid BMP signature.");

        using var ms = new MemoryStream(bmpData, writable: false);
        using var br = new BinaryReader(ms);

        ms.Position = 10;
        int offBits = br.ReadInt32();
        int headerSize = br.ReadInt32();
        int width = br.ReadInt32();
        int rawHeight = br.ReadInt32();
        ushort planes = br.ReadUInt16();
        ushort bitCount = br.ReadUInt16();
        int compression = br.ReadInt32();

        if (headerSize < 40 || planes != 1 || bitCount != 24 || compression != 0)
            throw new InvalidDataException($"Unsupported BMP format (header={headerSize}, planes={planes}, bpp={bitCount}, comp={compression}).");

        bool topDown = rawHeight < 0;
        int height = Math.Abs(rawHeight);
        int stride = ((width * 3) + 3) & ~3;

        var pixels = new HmiColor[width, height];
        for (int row = 0; row < height; row++)
        {
            int y = topDown ? row : (height - 1 - row);
            int rowOffset = offBits + row * stride;
            for (int x = 0; x < width; x++)
            {
                int idx = rowOffset + x * 3;
                byte b = bmpData[idx];
                byte g = bmpData[idx + 1];
                byte r = bmpData[idx + 2];
                pixels[x, y] = HmiColor.FromRgb(r, g, b);
            }
        }

        return (width, height, pixels);
    }
}

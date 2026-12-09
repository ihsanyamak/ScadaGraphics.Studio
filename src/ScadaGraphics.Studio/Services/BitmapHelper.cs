using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ScadaGraphics.Studio.Services;

internal static class BitmapHelper
{
    public static WriteableBitmap FromBgra8888(byte[] bgraPixels, int width, int height)
    {
        var bmp = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using ILockedFramebuffer fb = bmp.Lock();
        int rowBytes = width * 4;
        if (fb.RowBytes == rowBytes)
        {
            Marshal.Copy(bgraPixels, 0, fb.Address, bgraPixels.Length);
        }
        else
        {
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(bgraPixels, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
            }
        }

        return bmp;
    }
}

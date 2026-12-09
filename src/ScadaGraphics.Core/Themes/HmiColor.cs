using System.Globalization;

namespace ScadaGraphics.Core.Themes;

/// <summary>
/// Represents a 32-bit ARGB color (<c>0xAARRGGBB</c>) matching Siemens WinCC Unified HmiColor semantics,
/// together with RTPU-faithful HSV illumination converters (<c>Darker</c>, <c>Lighter</c>, <c>Illuminate</c>).
/// </summary>
public readonly record struct HmiColor(uint Argb)
{
    public byte A => (byte)((Argb >> 24) & 0xFF);
    public byte R => (byte)((Argb >> 16) & 0xFF);
    public byte G => (byte)((Argb >> 8) & 0xFF);
    public byte B => (byte)(Argb & 0xFF);

    public HmiColor(byte r, byte g, byte b, byte a = 0xFF)
        : this(((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b)
    {
    }

    public static HmiColor FromRgb(byte r, byte g, byte b) => new(r, g, b, 0xFF);
    public static HmiColor FromArgb(byte a, byte r, byte g, byte b) => new(r, g, b, a);

    public string ToHexRgb() => $"#{R:X2}{G:X2}{B:X2}";
    public string ToHexArgb() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
    public string ToHmiHex() => $"0x{Argb:X8}";
    public string ToCssRgb() => $"rgb({R},{G},{B})";

    public string ToCssRgba()
    {
        double alpha = A / 255.0;
        string alphaStr = alpha == 1.0
            ? "1"
            : alpha == 0.0
                ? "0"
                : alpha.ToString("0.######", CultureInfo.InvariantCulture);
        return $"rgba({R},{G},{B},{alphaStr})";
    }

    public double AlphaNormalized => A / 255.0;

    /// <summary>
    /// Converts to Win32 GDI COLORREF (<c>0x00BBGGRR</c>) for MS-EMF records.
    /// </summary>
    public uint ToColorRef() => ((uint)B << 16) | ((uint)G << 8) | R;

    public static bool TryParse(string? text, out HmiColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string s = text.Trim();

        if (s.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("transparent", StringComparison.OrdinalIgnoreCase))
        {
            color = new HmiColor(0x00000000u);
            return true;
        }

        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            string hex = s[2..];
            if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                color = new HmiColor(0xFF000000u | rgb);
                return true;
            }
            if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
            {
                color = new HmiColor(argb);
                return true;
            }
            return false;
        }

        if (s.StartsWith('#'))
        {
            string hex = s[1..];
            if (hex.Length == 3 &&
                byte.TryParse($"{hex[0]}{hex[0]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r3) &&
                byte.TryParse($"{hex[1]}{hex[1]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g3) &&
                byte.TryParse($"{hex[2]}{hex[2]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b3))
            {
                color = FromRgb(r3, g3, b3);
                return true;
            }
            if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb6))
            {
                color = new HmiColor(0xFF000000u | rgb6);
                return true;
            }
            if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb8))
            {
                color = new HmiColor(argb8);
                return true;
            }
            return false;
        }

        if (s.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(')'))
        {
            string[] parts = s[4..^1].Split(',');
            if (parts.Length == 3 &&
                TryParseChannel(parts[0], out byte r) &&
                TryParseChannel(parts[1], out byte g) &&
                TryParseChannel(parts[2], out byte b))
            {
                color = FromRgb(r, g, b);
                return true;
            }
            return false;
        }

        if (s.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(')'))
        {
            string[] parts = s[5..^1].Split(',');
            if (parts.Length == 4 &&
                TryParseChannel(parts[0], out byte r) &&
                TryParseChannel(parts[1], out byte g) &&
                TryParseChannel(parts[2], out byte b) &&
                double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double af))
            {
                byte a = (byte)Math.Clamp((int)Math.Round(af <= 1.0 ? af * 255.0 : af), 0, 255);
                color = FromArgb(a, r, g, b);
                return true;
            }
            return false;
        }

        if (NamedColors.TryGetValue(s, out uint named))
        {
            color = new HmiColor(named);
            return true;
        }

        return false;
    }

    public static HmiColor Parse(string text)
    {
        if (TryParse(text, out HmiColor c))
            return c;
        throw new FormatException($"Invalid HMI/CSS color value: '{text}'.");
    }

    private static bool TryParseChannel(string s, out byte channel)
    {
        channel = 0;
        if (double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
        {
            channel = (byte)Math.Clamp((int)Math.Round(d), 0, 255);
            return true;
        }
        return false;
    }

    private static readonly Dictionary<string, uint> NamedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = 0xFF000000,
        ["white"] = 0xFFFFFFFF,
        ["red"] = 0xFFFF0000,
        ["lime"] = 0xFF00FF00,
        ["green"] = 0xFF008000,
        ["blue"] = 0xFF0000FF,
        ["yellow"] = 0xFFFFFF00,
        ["cyan"] = 0xFF00FFFF,
        ["aqua"] = 0xFF00FFFF,
        ["magenta"] = 0xFFFF00FF,
        ["fuchsia"] = 0xFFFF00FF,
        ["silver"] = 0xFFC0C0C0,
        ["gray"] = 0xFF808080,
        ["grey"] = 0xFF808080,
        ["maroon"] = 0xFF800000,
        ["olive"] = 0xFF808000,
        ["purple"] = 0xFF800080,
        ["teal"] = 0xFF008080,
        ["navy"] = 0xFF000080,
        ["orange"] = 0xFFFFA500,
        ["darkgray"] = 0xFFA9A9A9,
        ["darkgrey"] = 0xFFA9A9A9,
        ["lightgray"] = 0xFFD3D3D3,
        ["lightgrey"] = 0xFFD3D3D3,
        ["dimgray"] = 0xFF696969,
        ["steelblue"] = 0xFF4682B4,
        ["slategray"] = 0xFF708090,
        ["gold"] = 0xFFFFD700
    };
}

/// <summary>
/// Implements the exact HSV color space conversion and illumination equations used by Siemens WinCC Unified RTPU
/// (<c>Converter.RGB</c>, <c>Converter.RGBA</c>, <c>Converter.Alpha</c>, <c>Converter.Darker</c>,
/// <c>Converter.Lighter</c>, <c>Converter.Illuminate</c>, and <c>Converter.MergeColors</c>).
/// </summary>
public static class HmiColorMath
{
    public static (int H, int S, int V) RgbToHsv(byte rx, byte gx, byte bx)
    {
        double r = rx / 255.0;
        double g = gx / 255.0;
        double b = bx / 255.0;

        double min = Math.Min(Math.Min(r, g), b);
        double max = Math.Max(Math.Max(r, g), b);
        double delta = max - min;

        double value = max;
        double saturation;
        double hue;

        if (max == 0.0 || delta == 0.0)
        {
            saturation = 0.0;
            hue = 0.0;
        }
        else
        {
            saturation = delta / max;
            if (r == max)
                hue = (g - b) / delta;
            else if (g == max)
                hue = 2.0 + (b - r) / delta;
            else
                hue = 4.0 + (r - g) / delta;
        }

        hue *= 60.0;
        if (hue < 0.0)
            hue += 360.0;

        return (
            (int)Math.Floor(hue / 360.0 * 255.0),
            (int)Math.Floor(saturation * 255.0),
            (int)Math.Floor(value * 255.0)
        );
    }

    public static (byte R, byte G, byte B) HsvToRgb(double hx, double sx, double vx)
    {
        double s = sx / 255.0;
        double v = vx / 255.0;
        double h = (hx / 255.0) * 360.0;

        int hi = (int)Math.Floor((h / 60.0) % 6.0);
        if (hi < 0) hi += 6;
        double f = (h / 60.0) - hi;
        double p = v * (1.0 - s);
        double q = v * (1.0 - f * s);
        double t = v * (1.0 - (1.0 - f) * s);

        (double cr, double cg, double cb) = hi switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            5 => (v, p, q),
            _ => (0.0, 0.0, 0.0)
        };

        byte r = (byte)Math.Min(255, Math.Round(Math.Max(0.0, cr) * 255.0, MidpointRounding.AwayFromZero));
        byte g = (byte)Math.Min(255, Math.Round(Math.Max(0.0, cg) * 255.0, MidpointRounding.AwayFromZero));
        byte b = (byte)Math.Min(255, Math.Round(Math.Max(0.0, cb) * 255.0, MidpointRounding.AwayFromZero));
        return (r, g, b);
    }

    public static uint Illuminate(uint hmiColor, double deviation, uint? lowColor = null, uint? highColor = null)
    {
        double clampedDev = Math.Clamp(deviation, -1.0, 1.0);
        uint low = lowColor is > 0 ? lowColor.Value : 0x00FFFFFFu;
        uint high = highColor ?? 0x00000000u;

        var (_, _, lowV) = RgbToHsv((byte)((low >> 16) & 0xFF), (byte)((low >> 8) & 0xFF), (byte)(low & 0xFF));
        var (_, _, highV) = RgbToHsv((byte)((high >> 16) & 0xFF), (byte)((high >> 8) & 0xFF), (byte)(high & 0xFF));

        if (highV == lowV)
            return hmiColor;

        var (h, s, v) = RgbToHsv((byte)((hmiColor >> 16) & 0xFF), (byte)((hmiColor >> 8) & 0xFF), (byte)(hmiColor & 0xFF));
        double direction = highV > lowV ? clampedDev : -clampedDev;
        double newV = Math.Clamp(v + (direction * v), 0.0, 255.0);

        var (r, g, b) = HsvToRgb(h, s, newV);
        uint alpha = hmiColor & 0xFF000000u;
        return alpha | ((uint)r << 16) | ((uint)g << 8) | b;
    }

    public static uint Darker(uint hmiColor, double deviation) => Illuminate(hmiColor, deviation);

    public static uint Lighter(uint hmiColor, double deviation) => Illuminate(hmiColor, -deviation);

    public static double Alpha(uint hmiColor) => ((hmiColor >> 24) & 0xFF) / 255.0;

    public static string ToRgbString(uint hmiColor)
    {
        byte r = (byte)((hmiColor >> 16) & 0xFF);
        byte g = (byte)((hmiColor >> 8) & 0xFF);
        byte b = (byte)(hmiColor & 0xFF);
        return $"rgb({r},{g},{b})";
    }

    public static string ToRgbaString(uint hmiColor)
    {
        byte a = (byte)((hmiColor >> 24) & 0xFF);
        byte r = (byte)((hmiColor >> 16) & 0xFF);
        byte g = (byte)((hmiColor >> 8) & 0xFF);
        byte b = (byte)(hmiColor & 0xFF);
        double af = a / 255.0;
        string afStr = af == 1.0 ? "1" : af == 0.0 ? "0" : af.ToString("0.######", CultureInfo.InvariantCulture);
        return $"rgba({r},{g},{b},{afStr})";
    }

    public static uint MergeColors(uint c1, uint c2, double ratio)
    {
        double t = Math.Clamp(ratio, 0.0, 1.0);
        byte a = (byte)Math.Round(((c1 >> 24) & 0xFF) * (1.0 - t) + ((c2 >> 24) & 0xFF) * t);
        byte r = (byte)Math.Round(((c1 >> 16) & 0xFF) * (1.0 - t) + ((c2 >> 16) & 0xFF) * t);
        byte g = (byte)Math.Round(((c1 >> 8) & 0xFF) * (1.0 - t) + ((c2 >> 8) & 0xFF) * t);
        byte b = (byte)Math.Round((c1 & 0xFF) * (1.0 - t) + (c2 & 0xFF) * t);
        return ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
    }
}

using System.Globalization;

namespace ScadaGraphics.Core.Rtpu;

public enum RtpuValueKind
{
    Null,
    Boolean,
    Number,
    String
}

/// <summary>
/// Dynamically typed value used during WinCC Unified RTPU expression evaluation.
/// Mirrors JavaScript/TEE coercion rules used by Siemens WebRTPU.
/// </summary>
public readonly struct RtpuValue : IEquatable<RtpuValue>
{
    public RtpuValueKind Kind { get; }
    public double NumberValue { get; }
    public bool BoolValue { get; }
    public string? StringValue { get; }

    private RtpuValue(RtpuValueKind kind, double num, bool b, string? str)
    {
        Kind = kind;
        NumberValue = num;
        BoolValue = b;
        StringValue = str;
    }

    public static RtpuValue Null => new(RtpuValueKind.Null, 0, false, null);
    public static RtpuValue FromBool(bool v) => new(RtpuValueKind.Boolean, v ? 1.0 : 0.0, v, null);
    public static RtpuValue FromNumber(double v) => new(RtpuValueKind.Number, v, v != 0 && !double.IsNaN(v), null);
    public static RtpuValue FromUInt(uint v) => FromNumber(v);
    public static RtpuValue FromColor(Themes.HmiColor c) => FromUInt(c.Argb);
    public static RtpuValue FromString(string? v) => v is null ? Null : new(RtpuValueKind.String, 0, v.Length > 0, v);

    public static RtpuValue ParseTyped(string? raw, string? hmiType)
    {
        if (raw is null)
            return Null;

        string t = (hmiType ?? string.Empty).Trim().ToLowerInvariant();
        string s = raw.Trim();

        if (t == "boolean" || t == "bool")
        {
            if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1")
                return FromBool(true);
            return FromBool(false);
        }

        if (t == "hmicolor")
        {
            if (Themes.HmiColor.TryParse(s, out Themes.HmiColor c))
                return FromUInt(c.Argb);
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double dc))
                return FromNumber(dc);
            return FromUInt(0xFF808080u);
        }

        if (t == "number" || t == "int" || t == "double" || t == "float")
        {
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                ulong.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hx))
            {
                return FromNumber(hx);
            }
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                return FromNumber(d);
            return FromNumber(0);
        }

        if (t == "string" || t == "enum")
            return FromString(raw);

        // Untyped fallback heuristic
        if (s.Equals("true", StringComparison.OrdinalIgnoreCase)) return FromBool(true);
        if (s.Equals("false", StringComparison.OrdinalIgnoreCase)) return FromBool(false);
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hexVal))
            return FromNumber(hexVal);
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
            return FromNumber(num);

        return FromString(raw);
    }

    public bool AsBoolean() => Kind switch
    {
        RtpuValueKind.Null => false,
        RtpuValueKind.Boolean => BoolValue,
        RtpuValueKind.Number => NumberValue != 0.0 && !double.IsNaN(NumberValue),
        RtpuValueKind.String => !string.IsNullOrEmpty(StringValue) && !StringValue.Equals("false", StringComparison.OrdinalIgnoreCase) && StringValue != "0",
        _ => false
    };

    public double AsNumber() => Kind switch
    {
        RtpuValueKind.Null => 0.0,
        RtpuValueKind.Boolean => BoolValue ? 1.0 : 0.0,
        RtpuValueKind.Number => NumberValue,
        RtpuValueKind.String => ParseNumberFromString(StringValue),
        _ => double.NaN
    };

    public uint AsUInt32()
    {
        double n = AsNumber();
        if (double.IsNaN(n) || double.IsInfinity(n))
            return 0;
        long lv = (long)Math.Truncate(n);
        return unchecked((uint)lv);
    }

    public string AsString() => Kind switch
    {
        RtpuValueKind.Null => string.Empty,
        RtpuValueKind.Boolean => BoolValue ? "true" : "false",
        RtpuValueKind.Number => FormatNumber(NumberValue),
        RtpuValueKind.String => StringValue ?? string.Empty,
        _ => string.Empty
    };

    private static double ParseNumberFromString(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0.0;
        string t = s.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hx))
            return hx;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
            return d;
        return double.NaN;
    }

    public static string FormatNumber(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        if (Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < 1e15)
            return ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture);
        return d.ToString("0.######", CultureInfo.InvariantCulture);
    }

    public static bool LooseEquals(RtpuValue a, RtpuValue b)
    {
        if (a.Kind == RtpuValueKind.Null && b.Kind == RtpuValueKind.Null) return true;
        if (a.Kind == RtpuValueKind.Null || b.Kind == RtpuValueKind.Null) return false;
        if (a.Kind == RtpuValueKind.String && b.Kind == RtpuValueKind.String)
            return string.Equals(a.StringValue, b.StringValue, StringComparison.Ordinal);
        if (a.Kind == RtpuValueKind.String || b.Kind == RtpuValueKind.String)
        {
            double na = a.AsNumber();
            double nb = b.AsNumber();
            if (!double.IsNaN(na) && !double.IsNaN(nb))
                return Math.Abs(na - nb) < 1e-9;
            return string.Equals(a.AsString(), b.AsString(), StringComparison.Ordinal);
        }
        return Math.Abs(a.AsNumber() - b.AsNumber()) < 1e-9;
    }

    public bool Equals(RtpuValue other) => LooseEquals(this, other);
    public override bool Equals(object? obj) => obj is RtpuValue other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Kind, NumberValue, BoolValue, StringValue);
    public override string ToString() => AsString();
}

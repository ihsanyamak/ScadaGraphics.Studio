using System.Globalization;

namespace ScadaGraphics.Core.Export.Emf;

/// <summary>
/// 2D affine transformation matrix <c>[a c e; b d f; 0 0 1]</c> supporting full SVG transform syntax.
/// </summary>
public readonly record struct AffineMatrix2D(double A, double B, double C, double D, double E, double F)
{
    public static AffineMatrix2D Identity => new(1, 0, 0, 1, 0, 0);

    public static AffineMatrix2D Translate(double tx, double ty) => new(1, 0, 0, 1, tx, ty);
    public static AffineMatrix2D Scale(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);

    public static AffineMatrix2D Rotate(double angleDeg, double cx = 0, double cy = 0)
    {
        double rad = angleDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        var rot = new AffineMatrix2D(cos, sin, -sin, cos, 0, 0);
        if (cx == 0 && cy == 0)
            return rot;
        return Multiply(Multiply(Translate(cx, cy), rot), Translate(-cx, -cy));
    }

    public static AffineMatrix2D Multiply(AffineMatrix2D m1, AffineMatrix2D m2) => new(
        m1.A * m2.A + m1.C * m2.B,
        m1.B * m2.A + m1.D * m2.B,
        m1.A * m2.C + m1.C * m2.D,
        m1.B * m2.C + m1.D * m2.D,
        m1.A * m2.E + m1.C * m2.F + m1.E,
        m1.B * m2.E + m1.D * m2.F + m1.F);

    public (double X, double Y) TransformPoint(double x, double y) =>
        (A * x + C * y + E, B * x + D * y + F);

    public double ApproximateScale()
    {
        double sx = Math.Sqrt(A * A + B * B);
        double sy = Math.Sqrt(C * C + D * D);
        return (sx + sy) * 0.5;
    }

    public static AffineMatrix2D ParseSvgTransform(string? transform)
    {
        if (string.IsNullOrWhiteSpace(transform))
            return Identity;

        AffineMatrix2D current = Identity;
        int i = 0;
        while (i < transform.Length)
        {
            while (i < transform.Length && (char.IsWhiteSpace(transform[i]) || transform[i] == ',')) i++;
            if (i >= transform.Length) break;

            int nameStart = i;
            while (i < transform.Length && char.IsLetter(transform[i])) i++;
            string op = transform[nameStart..i].Trim().ToLowerInvariant();

            while (i < transform.Length && char.IsWhiteSpace(transform[i])) i++;
            if (i >= transform.Length || transform[i] != '(') break;
            i++;
            int argsStart = i;
            int close = transform.IndexOf(')', argsStart);
            if (close < 0) break;
            string argStr = transform[argsStart..close];
            i = close + 1;

            double[] nums = ParseNumberList(argStr);
            AffineMatrix2D next = op switch
            {
                "translate" when nums.Length >= 1 => Translate(nums[0], nums.Length >= 2 ? nums[1] : 0),
                "scale" when nums.Length >= 1 => Scale(nums[0], nums.Length >= 2 ? nums[1] : nums[0]),
                "rotate" when nums.Length >= 3 => Rotate(nums[0], nums[1], nums[2]),
                "rotate" when nums.Length >= 1 => Rotate(nums[0]),
                "skewx" when nums.Length >= 1 => new AffineMatrix2D(1, 0, Math.Tan(nums[0] * Math.PI / 180.0), 1, 0, 0),
                "skewy" when nums.Length >= 1 => new AffineMatrix2D(1, Math.Tan(nums[0] * Math.PI / 180.0), 0, 1, 0, 0),
                "matrix" when nums.Length >= 6 => new AffineMatrix2D(nums[0], nums[1], nums[2], nums[3], nums[4], nums[5]),
                _ => Identity
            };

            current = Multiply(current, next);
        }
        return current;
    }

    public static double[] ParseNumberList(string text)
    {
        var list = new List<double>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == ',')) i++;
            if (i >= text.Length) break;
            int start = i;
            if (text[i] == '+' || text[i] == '-') i++;
            bool hasDot = false;
            while (i < text.Length && (char.IsDigit(text[i]) || (!hasDot && text[i] == '.')))
            {
                if (text[i] == '.') hasDot = true;
                i++;
            }
            if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
            {
                i++;
                if (i < text.Length && (text[i] == '+' || text[i] == '-')) i++;
                while (i < text.Length && char.IsDigit(text[i])) i++;
            }
            if (i == start) { i++; continue; }
            if (double.TryParse(text[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                list.Add(v);
        }
        return [.. list];
    }
}

public enum PathSegmentKind
{
    MoveTo,
    LineTo,
    CubicTo,
    Close
}

public readonly record struct PathSegment(
    PathSegmentKind Kind,
    double X1 = 0, double Y1 = 0,
    double X2 = 0, double Y2 = 0,
    double X = 0, double Y = 0);

/// <summary>
/// Full SVG <c>d</c> path parser that normalizes all commands (<c>M/m</c>, <c>L/l</c>, <c>H/h</c>,
/// <c>V/v</c>, <c>C/c</c>, <c>S/s</c>, <c>Q/q</c>, <c>T/t</c>, <c>A/a</c>, <c>Z/z</c>)
/// into absolute MoveTo / LineTo / CubicBezierTo / Close segments suitable for MS-EMF paths.
/// </summary>
public static class SvgPathParser
{
    public static List<PathSegment> Parse(string? d)
    {
        var result = new List<PathSegment>();
        if (string.IsNullOrWhiteSpace(d))
            return result;

        int i = 0;
        char cmd = '\0';
        double cx = 0, cy = 0;
        double sx = 0, sy = 0;
        double lastCtrlX = 0, lastCtrlY = 0;
        char lastCmd = '\0';

        while (i < d.Length)
        {
            SkipSep(d, ref i);
            if (i >= d.Length) break;

            if (char.IsLetter(d[i]))
            {
                cmd = d[i++];
            }
            else if (cmd == '\0')
            {
                break;
            }

            switch (cmd)
            {
                case 'M':
                case 'm':
                {
                    bool rel = cmd == 'm';
                    if (!ReadNum(d, ref i, out double x) || !ReadNum(d, ref i, out double y)) break;
                    if (rel) { x += cx; y += cy; }
                    cx = sx = x; cy = sy = y;
                    result.Add(new PathSegment(PathSegmentKind.MoveTo, X: cx, Y: cy));
                    lastCmd = cmd;
                    cmd = rel ? 'l' : 'L';
                    break;
                }
                case 'L':
                case 'l':
                {
                    bool rel = cmd == 'l';
                    if (!ReadNum(d, ref i, out double x) || !ReadNum(d, ref i, out double y)) break;
                    if (rel) { x += cx; y += cy; }
                    cx = x; cy = y;
                    result.Add(new PathSegment(PathSegmentKind.LineTo, X: cx, Y: cy));
                    lastCmd = cmd;
                    break;
                }
                case 'H':
                case 'h':
                {
                    bool rel = cmd == 'h';
                    if (!ReadNum(d, ref i, out double x)) break;
                    cx = rel ? cx + x : x;
                    result.Add(new PathSegment(PathSegmentKind.LineTo, X: cx, Y: cy));
                    lastCmd = cmd;
                    break;
                }
                case 'V':
                case 'v':
                {
                    bool rel = cmd == 'v';
                    if (!ReadNum(d, ref i, out double y)) break;
                    cy = rel ? cy + y : y;
                    result.Add(new PathSegment(PathSegmentKind.LineTo, X: cx, Y: cy));
                    lastCmd = cmd;
                    break;
                }
                case 'C':
                case 'c':
                {
                    bool rel = cmd == 'c';
                    if (!ReadNum(d, ref i, out double x1) || !ReadNum(d, ref i, out double y1) ||
                        !ReadNum(d, ref i, out double x2) || !ReadNum(d, ref i, out double y2) ||
                        !ReadNum(d, ref i, out double x) || !ReadNum(d, ref i, out double y)) break;
                    if (rel) { x1 += cx; y1 += cy; x2 += cx; y2 += cy; x += cx; y += cy; }
                    result.Add(new PathSegment(PathSegmentKind.CubicTo, x1, y1, x2, y2, x, y));
                    lastCtrlX = x2; lastCtrlY = y2;
                    cx = x; cy = y;
                    lastCmd = cmd;
                    break;
                }
                case 'S':
                case 's':
                {
                    bool rel = cmd == 's';
                    if (!ReadNum(d, ref i, out double x2) || !ReadNum(d, ref i, out double y2) ||
                        !ReadNum(d, ref i, out double x) || !ReadNum(d, ref i, out double y)) break;
                    if (rel) { x2 += cx; y2 += cy; x += cx; y += cy; }
                    double x1 = lastCmd is 'C' or 'c' or 'S' or 's' ? 2 * cx - lastCtrlX : cx;
                    double y1 = lastCmd is 'C' or 'c' or 'S' or 's' ? 2 * cy - lastCtrlY : cy;
                    result.Add(new PathSegment(PathSegmentKind.CubicTo, x1, y1, x2, y2, x, y));
                    lastCtrlX = x2; lastCtrlY = y2;
                    cx = x; cy = y;
                    lastCmd = cmd;
                    break;
                }
                case 'Q':
                case 'q':
                {
                    bool rel = cmd == 'q';
                    if (!ReadNum(d, ref i, out double qx) || !ReadNum(d, ref i, out double qy) ||
                        !ReadNum(d, ref i, out double x) || !ReadNum(d, ref i, out double y)) break;
                    if (rel) { qx += cx; qy += cy; x += cx; y += cy; }
                    // Degree elevation from quadratic to cubic Bezier
                    double c1x = cx + (2.0 / 3.0) * (qx - cx);
                    double c1y = cy + (2.0 / 3.0) * (qy - cy);
                    double c2x = x + (2.0 / 3.0) * (qx - x);
                    double c2y = y + (2.0 / 3.0) * (qy - y);
                    result.Add(new PathSegment(PathSegmentKind.CubicTo, c1x, c1y, c2x, c2y, x, y));
                    lastCtrlX = qx; lastCtrlY = qy;
                    cx = x; cy = y;
                    lastCmd = cmd;
                    break;
                }
                case 'T':
                case 't':
                {
                    bool rel = cmd == 't';
                    if (!ReadNum(d, ref i, out double x) || !ReadNum(d, ref i, out double y)) break;
                    if (rel) { x += cx; y += cy; }
                    double qx = lastCmd is 'Q' or 'q' or 'T' or 't' ? 2 * cx - lastCtrlX : cx;
                    double qy = lastCmd is 'Q' or 'q' or 'T' or 't' ? 2 * cy - lastCtrlY : cy;
                    double c1x = cx + (2.0 / 3.0) * (qx - cx);
                    double c1y = cy + (2.0 / 3.0) * (qy - cy);
                    double c2x = x + (2.0 / 3.0) * (qx - x);
                    double c2y = y + (2.0 / 3.0) * (qy - y);
                    result.Add(new PathSegment(PathSegmentKind.CubicTo, c1x, c1y, c2x, c2y, x, y));
                    lastCtrlX = qx; lastCtrlY = qy;
                    cx = x; cy = y;
                    lastCmd = cmd;
                    break;
                }
                case 'A':
                case 'a':
                {
                    bool rel = cmd == 'a';
                    if (!ReadNum(d, ref i, out double rx) || !ReadNum(d, ref i, out double ry) ||
                        !ReadNum(d, ref i, out double xRot) || !ReadFlag(d, ref i, out bool largeArc) ||
                        !ReadFlag(d, ref i, out bool sweep) || !ReadNum(d, ref i, out double x) ||
                        !ReadNum(d, ref i, out double y)) break;
                    if (rel) { x += cx; y += cy; }
                    ArcToCubics(cx, cy, rx, ry, xRot, largeArc, sweep, x, y, result);
                    cx = x; cy = y;
                    lastCmd = cmd;
                    break;
                }
                case 'Z':
                case 'z':
                {
                    result.Add(new PathSegment(PathSegmentKind.Close));
                    cx = sx; cy = sy;
                    lastCmd = cmd;
                    cmd = '\0';
                    break;
                }
                default:
                    i++;
                    break;
            }
        }

        return result;
    }

    private static void ArcToCubics(
        double x1, double y1, double rxIn, double ryIn, double phiDeg,
        bool largeArc, bool sweep, double x2, double y2, List<PathSegment> output)
    {
        if (Math.Abs(x1 - x2) < 1e-9 && Math.Abs(y1 - y2) < 1e-9)
            return;

        double rx = Math.Abs(rxIn);
        double ry = Math.Abs(ryIn);
        if (rx < 1e-9 || ry < 1e-9)
        {
            output.Add(new PathSegment(PathSegmentKind.LineTo, X: x2, Y: y2));
            return;
        }

        double phi = phiDeg * Math.PI / 180.0;
        double cosPhi = Math.Cos(phi);
        double sinPhi = Math.Sin(phi);

        double dx2 = (x1 - x2) * 0.5;
        double dy2 = (y1 - y2) * 0.5;
        double x1p = cosPhi * dx2 + sinPhi * dy2;
        double y1p = -sinPhi * dx2 + cosPhi * dy2;

        double lambda = (x1p * x1p) / (rx * rx) + (y1p * y1p) / (ry * ry);
        if (lambda > 1.0)
        {
            double s = Math.Sqrt(lambda);
            rx *= s;
            ry *= s;
        }

        double rx2 = rx * rx;
        double ry2 = ry * ry;
        double x1p2 = x1p * x1p;
        double y1p2 = y1p * y1p;

        double num = Math.Max(0.0, rx2 * ry2 - rx2 * y1p2 - ry2 * x1p2);
        double den = rx2 * y1p2 + ry2 * x1p2;
        double coef = (largeArc == sweep ? -1.0 : 1.0) * Math.Sqrt(den > 1e-12 ? num / den : 0.0);

        double cxp = coef * (rx * y1p / ry);
        double cyp = coef * (-ry * x1p / rx);

        double cx = cosPhi * cxp - sinPhi * cyp + (x1 + x2) * 0.5;
        double cy = sinPhi * cxp + cosPhi * cyp + (y1 + y2) * 0.5;

        static double VecAngle(double ux, double uy, double vx, double vy)
        {
            double dot = ux * vx + uy * vy;
            double len = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy));
            double cosA = len > 1e-12 ? Math.Clamp(dot / len, -1.0, 1.0) : 1.0;
            double ang = Math.Acos(cosA);
            return (ux * vy - uy * vx < 0) ? -ang : ang;
        }

        double theta1 = VecAngle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        double dTheta = VecAngle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);

        if (!sweep && dTheta > 0) dTheta -= 2 * Math.PI;
        else if (sweep && dTheta < 0) dTheta += 2 * Math.PI;

        int segs = Math.Max(1, (int)Math.Ceiling(Math.Abs(dTheta) / (Math.PI * 0.5)));
        double delta = dTheta / segs;
        double alpha = (4.0 / 3.0) * Math.Tan(delta / 4.0);

        for (int s = 0; s < segs; s++)
        {
            double t1 = theta1 + s * delta;
            double t2 = t1 + delta;

            double cos1 = Math.Cos(t1), sin1 = Math.Sin(t1);
            double cos2 = Math.Cos(t2), sin2 = Math.Sin(t2);

            double p1x = cos1 - alpha * sin1;
            double p1y = sin1 + alpha * cos1;
            double p2x = cos2 + alpha * sin2;
            double p2y = sin2 - alpha * cos2;

            (double c1x, double c1y) = MapEllipse(p1x, p1y, rx, ry, cosPhi, sinPhi, cx, cy);
            (double c2x, double c2y) = MapEllipse(p2x, p2y, rx, ry, cosPhi, sinPhi, cx, cy);
            (double ex, double ey) = MapEllipse(cos2, sin2, rx, ry, cosPhi, sinPhi, cx, cy);

            output.Add(new PathSegment(PathSegmentKind.CubicTo, c1x, c1y, c2x, c2y, ex, ey));
        }
    }

    private static (double X, double Y) MapEllipse(
        double px, double py, double rx, double ry, double cosPhi, double sinPhi, double cx, double cy)
    {
        double sx = px * rx;
        double sy = py * ry;
        return (cosPhi * sx - sinPhi * sy + cx, sinPhi * sx + cosPhi * sy + cy);
    }

    private static void SkipSep(string s, ref int i)
    {
        while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ',')) i++;
    }

    private static bool ReadFlag(string s, ref int i, out bool flag)
    {
        SkipSep(s, ref i);
        flag = false;
        if (i >= s.Length) return false;
        if (s[i] == '0' || s[i] == '1')
        {
            flag = s[i++] == '1';
            return true;
        }
        return false;
    }

    private static bool ReadNum(string s, ref int i, out double val)
    {
        SkipSep(s, ref i);
        val = 0;
        if (i >= s.Length) return false;
        int start = i;
        if (s[i] == '+' || s[i] == '-') i++;
        bool hasDot = false;
        int digits = 0;
        while (i < s.Length && (char.IsDigit(s[i]) || (!hasDot && s[i] == '.')))
        {
            if (s[i] == '.') hasDot = true;
            else digits++;
            i++;
        }
        if (digits == 0) { i = start; return false; }
        if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
        {
            int expPos = i;
            i++;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            int expDigits = 0;
            while (i < s.Length && char.IsDigit(s[i])) { i++; expDigits++; }
            if (expDigits == 0) i = expPos;
        }
        return double.TryParse(s[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out val);
    }
}

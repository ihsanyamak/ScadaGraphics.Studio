using System.Text;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Export.Emf;

/// <summary>
/// Pure-C#, zero-dependency Microsoft Enhanced Metafile ([MS-EMF]) binary writer.
/// Emits valid Windows GDI <c>.emf</c> files with accurate <c>ENHMETAHEADER</c> (<c>Bounds</c>/<c>Frame</c>),
/// <c>EMR_EXTCREATEPEN</c>, <c>EMR_SETPOLYFILLMODE</c>, cubic Bezier paths (<c>EMR_POLYBEZIERTO16</c>),
/// TrueType text (<c>EMR_EXTTEXTOUTW</c>), and <c>EMR_EOF</c>, running identically on Windows and Linux CI.
/// </summary>
public sealed class EmfWriter
{
    public const uint EmfSignature = 0x464D4520u; // " EMF"
    public const uint EmfVersion = 0x00010000u;

    public const uint EMR_HEADER = 1;
    public const uint EMR_SETWINDOWEXTEX = 9;
    public const uint EMR_SETWINDOWORGEX = 10;
    public const uint EMR_SETVIEWPORTEXTEX = 11;
    public const uint EMR_SETVIEWPORTORGEX = 12;
    public const uint EMR_EOF = 14;
    public const uint EMR_SETMAPMODE = 17;
    public const uint EMR_SETBKMODE = 18;
    public const uint EMR_SETPOLYFILLMODE = 19;
    public const uint EMR_SETTEXTALIGN = 22;
    public const uint EMR_SETTEXTCOLOR = 24;
    public const uint EMR_MOVETOEX = 27;
    public const uint EMR_SAVEDC = 33;
    public const uint EMR_RESTOREDC = 34;
    public const uint EMR_SELECTOBJECT = 37;
    public const uint EMR_CREATEBRUSHINDIRECT = 39;
    public const uint EMR_DELETEOBJECT = 40;
    public const uint EMR_ELLIPSE = 42;
    public const uint EMR_RECTANGLE = 43;
    public const uint EMR_ROUNDRECT = 44;
    public const uint EMR_LINETO = 54;
    public const uint EMR_BEGINPATH = 59;
    public const uint EMR_ENDPATH = 60;
    public const uint EMR_CLOSEFIGURE = 61;
    public const uint EMR_FILLPATH = 62;
    public const uint EMR_STROKEANDFILLPATH = 63;
    public const uint EMR_STROKEPATH = 64;
    public const uint EMR_SELECTCLIPPATH = 67;
    public const uint EMR_EXTCREATEFONTINDIRECTW = 82;
    public const uint EMR_EXTTEXTOUTW = 84;
    public const uint EMR_POLYGON16 = 86;
    public const uint EMR_POLYLINE16 = 87;
    public const uint EMR_POLYBEZIERTO16 = 88;
    public const uint EMR_EXTCREATEPEN = 95;

    public const uint STOCK_NULL_BRUSH = 0x80000005u;
    public const uint STOCK_NULL_PEN = 0x80000008u;
    public const uint STOCK_SYSTEM_FONT = 0x8000000Du;

    private const uint PS_GEOMETRIC = 0x00010000;
    private const uint PS_SOLID = 0x00000000;
    private const uint PS_NULL = 0x00000005;
    private const uint PS_USERSTYLE = 0x00000007;
    private const uint PS_ENDCAP_ROUND = 0x00000000;
    private const uint PS_ENDCAP_SQUARE = 0x00000100;
    private const uint PS_ENDCAP_FLAT = 0x00000200;
    private const uint PS_JOIN_ROUND = 0x00000000;
    private const uint PS_JOIN_BEVEL = 0x00001000;
    private const uint PS_JOIN_MITER = 0x00002000;
    private const uint BS_SOLID = 0;
    private const uint BS_NULL = 1;
    private const uint RGN_AND = 1;

    private readonly MemoryStream _body = new();
    private readonly BinaryWriter _bw;
    private readonly int _logicalWidth;
    private readonly int _logicalHeight;
    private readonly double _scaleFactor;

    private uint _recordCount;
    private ushort _maxHandle;
    private uint _nextHandle = 1;
    private readonly Stack<uint> _freeHandles = new();

    private int _boundMinX;
    private int _boundMinY;
    private int _boundMaxX;
    private int _boundMaxY;

    public EmfWriter(double width, double height, double scaleFactor = 10.0, bool lockBoundsToViewport = true)
    {
        _scaleFactor = Math.Max(1.0, scaleFactor);
        _logicalWidth = Math.Max(1, (int)Math.Round(width * _scaleFactor));
        _logicalHeight = Math.Max(1, (int)Math.Round(height * _scaleFactor));
        _bw = new BinaryWriter(_body, Encoding.Unicode, leaveOpen: true);

        if (lockBoundsToViewport)
        {
            _boundMinX = 0;
            _boundMinY = 0;
            _boundMaxX = Math.Max(1, (int)Math.Ceiling(width));
            _boundMaxY = Math.Max(1, (int)Math.Ceiling(height));
        }
        else
        {
            _boundMinX = int.MaxValue;
            _boundMinY = int.MaxValue;
            _boundMaxX = int.MinValue;
            _boundMaxY = int.MinValue;
        }

        // Configure logical coordinate space (MM_ANISOTROPIC = 8)
        WriteSetMapMode(8);
        WriteTwoIntsRecord(EMR_SETWINDOWORGEX, 0, 0);
        WriteTwoIntsRecord(EMR_SETWINDOWEXTEX, _logicalWidth, _logicalHeight);
        WriteTwoIntsRecord(EMR_SETVIEWPORTORGEX, 0, 0);
        WriteTwoIntsRecord(EMR_SETVIEWPORTEXTEX, Math.Max(1, (int)Math.Round(width)), Math.Max(1, (int)Math.Round(height)));
        WriteSingleUIntRecord(EMR_SETBKMODE, 1); // TRANSPARENT
        WriteSingleUIntRecord(EMR_SETPOLYFILLMODE, 2); // WINDING
    }

    public int ToLogical(double v) => (int)Math.Round(v * _scaleFactor);

    private void TrackBounds(int lx, int ly)
    {
        int px = (int)Math.Floor(lx / _scaleFactor);
        int py = (int)Math.Floor(ly / _scaleFactor);
        int px2 = (int)Math.Ceiling(lx / _scaleFactor);
        int py2 = (int)Math.Ceiling(ly / _scaleFactor);
        if (px < _boundMinX) _boundMinX = px;
        if (py < _boundMinY) _boundMinY = py;
        if (px2 > _boundMaxX) _boundMaxX = px2;
        if (py2 > _boundMaxY) _boundMaxY = py2;
    }

    private uint AllocHandle()
    {
        if (_freeHandles.Count > 0)
            return _freeHandles.Pop();
        uint h = _nextHandle++;
        if (h > _maxHandle) _maxHandle = (ushort)Math.Min(ushort.MaxValue - 1, h);
        return h;
    }

    public void SaveDc() => WriteHeader(EMR_SAVEDC, 8);

    public void RestoreDc(int relative = -1)
    {
        WriteHeader(EMR_RESTOREDC, 12);
        _bw.Write(relative);
    }

    /// <summary>
    /// Intersects the active GDI clipping region with one or more closed vector paths via
    /// <c>EMR_BEGINPATH</c> .. <c>EMR_ENDPATH</c> + <c>EMR_SELECTCLIPPATH</c> (<c>RGN_AND</c>).
    /// Call <see cref="SaveDc"/> beforehand and <see cref="RestoreDc"/> afterward to scope the clip.
    /// </summary>
    public void ApplyClipPath(IReadOnlyList<IReadOnlyList<PathSegment>> figures, bool evenOdd = false)
    {
        if (figures.Count == 0)
            return;

        if (evenOdd)
            SetPolyFillMode(true);

        WriteHeader(EMR_BEGINPATH, 8);
        int dummyMinX = int.MaxValue, dummyMinY = int.MaxValue, dummyMaxX = int.MinValue, dummyMaxY = int.MinValue;
        foreach (IReadOnlyList<PathSegment> fig in figures)
            EmitPathSegments(fig, ref dummyMinX, ref dummyMinY, ref dummyMaxX, ref dummyMaxY, trackBounds: false);
        WriteHeader(EMR_ENDPATH, 8);
        WriteSingleUIntRecord(EMR_SELECTCLIPPATH, RGN_AND);

        if (evenOdd)
            SetPolyFillMode(false);
    }

    public uint CreateSolidBrush(HmiColor color)
    {
        uint h = AllocHandle();
        WriteHeader(EMR_CREATEBRUSHINDIRECT, 24);
        _bw.Write(h);
        _bw.Write(BS_SOLID);
        _bw.Write(color.ToColorRef());
        _bw.Write(0u);
        return h;
    }

    public uint CreateNullBrush()
    {
        uint h = AllocHandle();
        WriteHeader(EMR_CREATEBRUSHINDIRECT, 24);
        _bw.Write(h);
        _bw.Write(BS_NULL);
        _bw.Write(0u);
        _bw.Write(0u);
        return h;
    }

    public uint CreateExtPen(
        HmiColor? color,
        double strokeWidth,
        string? lineCap = null,
        string? lineJoin = null,
        double[]? dashArray = null)
    {
        uint h = AllocHandle();
        bool hasPen = color.HasValue && color.Value.A > 0 && strokeWidth > 0;
        uint widthLogical = hasPen ? (uint)Math.Max(1, Math.Round(strokeWidth * _scaleFactor)) : 0u;
        uint colorRef = hasPen ? color!.Value.ToColorRef() : 0u;

        uint capFlag = (lineCap ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "butt" => PS_ENDCAP_FLAT,
            "square" => PS_ENDCAP_SQUARE,
            _ => PS_ENDCAP_ROUND
        };
        uint joinFlag = (lineJoin ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "miter" => PS_JOIN_MITER,
            "bevel" => PS_JOIN_BEVEL,
            _ => PS_JOIN_ROUND
        };

        uint[]? styleEntries = null;
        if (hasPen && dashArray is { Length: > 0 })
        {
            var valid = new List<uint>();
            foreach (double d in dashArray)
            {
                if (d > 0)
                    valid.Add((uint)Math.Max(1, Math.Round(d * _scaleFactor)));
            }
            if (valid.Count > 0)
            {
                if (valid.Count % 2 == 1)
                    valid.AddRange(valid.ToArray()); // SVG odd dasharray repeats
                styleEntries = [.. valid];
            }
        }

        uint penStyle = !hasPen
            ? PS_NULL
            : (PS_GEOMETRIC | (styleEntries is not null ? PS_USERSTYLE : PS_SOLID) | capFlag | joinFlag);

        uint numEntries = styleEntries is not null ? (uint)styleEntries.Length : 0u;
        // EMR_EXTCREATEPEN: 8 header + 20 pen header + 24 EXTLOGPEN32 fixed + 4 * max(1, numEntries)
        uint entrySlots = Math.Max(1u, numEntries);
        uint recSize = 52u + entrySlots * 4u;

        WriteHeader(EMR_EXTCREATEPEN, recSize);
        _bw.Write(h);            // ihPen
        _bw.Write(0u);           // offBmi
        _bw.Write(0u);           // cbBmi
        _bw.Write(0u);           // offBits
        _bw.Write(0u);           // cbBits
        _bw.Write(penStyle);     // elpPenStyle
        _bw.Write(widthLogical); // elpWidth
        _bw.Write(BS_SOLID);     // elpBrushStyle
        _bw.Write(colorRef);     // elpColor
        _bw.Write(0u);           // elpHatch
        _bw.Write(numEntries);   // elpNumEntries
        if (styleEntries is not null)
        {
            foreach (uint entry in styleEntries)
                _bw.Write(entry);
        }
        else
        {
            _bw.Write(0u); // elpStyleEntry[0]
        }
        return h;
    }

    public void SelectObject(uint handle) => WriteSingleUIntRecord(EMR_SELECTOBJECT, handle);

    public void DeleteObject(uint handle)
    {
        WriteSingleUIntRecord(EMR_DELETEOBJECT, handle);
        if (handle > 0 && (handle & 0x80000000u) == 0)
            _freeHandles.Push(handle);
    }

    public void SetPolyFillMode(bool evenOdd) =>
        WriteSingleUIntRecord(EMR_SETPOLYFILLMODE, evenOdd ? 1u : 2u);

    public void DrawRect(double x, double y, double w, double h, double rx = 0, double ry = 0)
    {
        int l = ToLogical(x);
        int t = ToLogical(y);
        int r = ToLogical(x + w);
        int b = ToLogical(y + h);
        TrackBounds(l, t);
        TrackBounds(r, b);

        if (rx > 0.01 || ry > 0.01)
        {
            WriteHeader(EMR_ROUNDRECT, 32);
            _bw.Write(l); _bw.Write(t); _bw.Write(r); _bw.Write(b);
            _bw.Write(ToLogical(rx * 2.0));
            _bw.Write(ToLogical(ry * 2.0));
        }
        else
        {
            WriteHeader(EMR_RECTANGLE, 24);
            _bw.Write(l); _bw.Write(t); _bw.Write(r); _bw.Write(b);
        }
    }

    public void DrawEllipse(double cx, double cy, double rx, double ry)
    {
        int l = ToLogical(cx - rx);
        int t = ToLogical(cy - ry);
        int r = ToLogical(cx + rx);
        int b = ToLogical(cy + ry);
        TrackBounds(l, t);
        TrackBounds(r, b);

        WriteHeader(EMR_ELLIPSE, 24);
        _bw.Write(l); _bw.Write(t); _bw.Write(r); _bw.Write(b);
    }

    public void DrawPolygon(IReadOnlyList<(double X, double Y)> points) =>
        WritePoly16(EMR_POLYGON16, points);

    public void DrawPolyline(IReadOnlyList<(double X, double Y)> points) =>
        WritePoly16(EMR_POLYLINE16, points);

    public void DrawPath(IReadOnlyList<PathSegment> segments, bool hasFill, bool hasStroke)
    {
        if (segments.Count == 0 || (!hasFill && !hasStroke))
            return;

        WriteHeader(EMR_BEGINPATH, 8);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        EmitPathSegments(segments, ref minX, ref minY, ref maxX, ref maxY, trackBounds: true);
        WriteHeader(EMR_ENDPATH, 8);

        if (minX > maxX) { minX = 0; minY = 0; maxX = 0; maxY = 0; }
        uint paintOp = (hasFill, hasStroke) switch
        {
            (true, true) => EMR_STROKEANDFILLPATH,
            (true, false) => EMR_FILLPATH,
            _ => EMR_STROKEPATH
        };
        WriteHeader(paintOp, 24);
        _bw.Write(minX); _bw.Write(minY); _bw.Write(maxX); _bw.Write(maxY);
    }

    private void EmitPathSegments(
        IReadOnlyList<PathSegment> segments,
        ref int minX, ref int minY, ref int maxX, ref int maxY,
        bool trackBounds)
    {
        for (int i = 0; i < segments.Count; i++)
        {
            PathSegment seg = segments[i];
            switch (seg.Kind)
            {
                case PathSegmentKind.MoveTo:
                {
                    int x = ToLogical(seg.X), y = ToLogical(seg.Y);
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                    if (trackBounds) TrackBounds(x, y);
                    WriteTwoIntsRecord(EMR_MOVETOEX, x, y);
                    break;
                }
                case PathSegmentKind.LineTo:
                {
                    int x = ToLogical(seg.X), y = ToLogical(seg.Y);
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                    if (trackBounds) TrackBounds(x, y);
                    WriteTwoIntsRecord(EMR_LINETO, x, y);
                    break;
                }
                case PathSegmentKind.CubicTo:
                {
                    // Batch consecutive CubicTo segments into a single EMR_POLYBEZIERTO16 record
                    var pts = new List<(short X, short Y)>();
                    int bMinX = int.MaxValue, bMinY = int.MaxValue, bMaxX = int.MinValue, bMaxY = int.MinValue;
                    while (i < segments.Count && segments[i].Kind == PathSegmentKind.CubicTo)
                    {
                        PathSegment cs = segments[i];
                        (int px, int py)[] tri =
                        [
                            (ToLogical(cs.X1), ToLogical(cs.Y1)),
                            (ToLogical(cs.X2), ToLogical(cs.Y2)),
                            (ToLogical(cs.X), ToLogical(cs.Y))
                        ];
                        foreach (var (px, py) in tri)
                        {
                            if (px < minX) minX = px;
                            if (py < minY) minY = py;
                            if (px > maxX) maxX = px;
                            if (py > maxY) maxY = py;
                            if (trackBounds) TrackBounds(px, py);
                            if (px < bMinX) bMinX = px;
                            if (py < bMinY) bMinY = py;
                            if (px > bMaxX) bMaxX = px;
                            if (py > bMaxY) bMaxY = py;
                            pts.Add((ClampInt16(px), ClampInt16(py)));
                        }
                        i++;
                    }
                    i--; // loop will increment
                    uint recSize = (uint)(28 + pts.Count * 4);
                    WriteHeader(EMR_POLYBEZIERTO16, recSize);
                    _bw.Write(bMinX); _bw.Write(bMinY); _bw.Write(bMaxX); _bw.Write(bMaxY);
                    _bw.Write((uint)pts.Count);
                    foreach (var (sx, sy) in pts)
                    {
                        _bw.Write(sx);
                        _bw.Write(sy);
                    }
                    break;
                }
                case PathSegmentKind.Close:
                    WriteHeader(EMR_CLOSEFIGURE, 8);
                    break;
            }
        }
    }

    public void DrawText(
        string text, double x, double y, double fontSize, string fontFamily,
        bool bold, HmiColor color, string textAnchor = "middle", string dominantBaseline = "central")
    {
        if (string.IsNullOrEmpty(text))
            return;

        uint fontHandle = CreateFont(fontFamily, fontSize, bold);
        SelectObject(fontHandle);
        WriteSingleUIntRecord(EMR_SETTEXTCOLOR, color.ToColorRef());

        string normAnchor = textAnchor.Trim().ToLowerInvariant();
        // TA_BASELINE (24) | alignment (TA_LEFT=0, TA_RIGHT=2, TA_CENTER=6)
        uint align = normAnchor switch
        {
            "end" => 2u | 24u,
            "start" => 0u | 24u,
            _ => 6u | 24u
        };
        WriteSingleUIntRecord(EMR_SETTEXTALIGN, align);

        double baselineShift = dominantBaseline.Trim().ToLowerInvariant() switch
        {
            "central" or "middle" => fontSize * 0.32,
            "hanging" or "text-before-edge" => fontSize * 0.85,
            _ => 0.0
        };

        int lx = ToLogical(x);
        int ly = ToLogical(y + baselineShift);

        int approxW = ToLogical(fontSize * text.Length * 0.62);
        int bLeft = normAnchor switch
        {
            "start" => lx,
            "end" => lx - approxW,
            _ => lx - approxW / 2
        };
        int bRight = bLeft + approxW;
        int bTop = ly - ToLogical(fontSize);
        int bBottom = ly + ToLogical(fontSize * 0.3);

        TrackBounds(bLeft, bTop);
        TrackBounds(bRight, bBottom);

        byte[] utf16 = Encoding.Unicode.GetBytes(text);
        int charCount = text.Length;
        int paddedStrBytes = (utf16.Length + 3) & ~3;
        int offString = 76; // 8 header + 28 emr_exttextoutw + 40 emrtext
        uint totalSize = (uint)(offString + paddedStrBytes);

        WriteHeader(EMR_EXTTEXTOUTW, totalSize);
        // Bounds (16)
        _bw.Write(bLeft);
        _bw.Write(bTop);
        _bw.Write(bRight);
        _bw.Write(bBottom);
        _bw.Write(1u);          // iGraphicsMode = GM_COMPATIBLE
        _bw.Write(1.0f);        // exScale
        _bw.Write(1.0f);        // eyScale
        // EMRTEXT (40 bytes)
        _bw.Write(lx);          // ptlReference.x
        _bw.Write(ly);          // ptlReference.y
        _bw.Write((uint)charCount); // nChars
        _bw.Write((uint)offString); // offString
        _bw.Write(0u);          // fOptions
        _bw.Write(0); _bw.Write(0); _bw.Write(0); _bw.Write(0); // rcl (unused)
        _bw.Write(0u);          // offDx = 0 -> let GDI use natural proportional glyph advances
        // UTF-16LE text + padding
        _bw.Write(utf16);
        for (int p = utf16.Length; p < paddedStrBytes; p++) _bw.Write((byte)0);

        // Deselect font before deleting handle (Win32 GDI spec requirement)
        SelectObject(STOCK_SYSTEM_FONT);
        DeleteObject(fontHandle);
    }

    private uint CreateFont(string family, double fontSize, bool bold)
    {
        uint h = AllocHandle();
        string primary = family.Split(',')[0].Trim().Trim('\'', '"');
        if (string.IsNullOrWhiteSpace(primary)) primary = "Arial";
        if (primary.Length > 31) primary = primary[..31];

        // EMR_EXTCREATEFONTINDIRECTW: 8 header + 4 ihFont + 320 EXTLOGFONTW = 332 bytes
        WriteHeader(EMR_EXTCREATEFONTINDIRECTW, 332);
        _bw.Write(h);
        // LOGFONTW (92 bytes)
        _bw.Write(-Math.Max(1, ToLogical(fontSize))); // lfHeight (negative = char height)
        _bw.Write(0);                                 // lfWidth
        _bw.Write(0);                                 // lfEscapement
        _bw.Write(0);                                 // lfOrientation
        _bw.Write(bold ? 700 : 400);                  // lfWeight
        _bw.Write((byte)0);                           // lfItalic
        _bw.Write((byte)0);                           // lfUnderline
        _bw.Write((byte)0);                           // lfStrikeOut
        _bw.Write((byte)1);                           // lfCharSet (DEFAULT_CHARSET)
        _bw.Write((byte)0);                           // lfOutPrecision
        _bw.Write((byte)0);                           // lfClipPrecision
        _bw.Write((byte)4);                           // lfQuality (ANTIALIASED_QUALITY)
        _bw.Write((byte)0);                           // lfPitchAndFamily
        WriteFixedUtf16(primary, 32);                 // lfFaceName (64 bytes)
        WriteFixedUtf16(primary, 64);                 // elfFullName (128 bytes)
        WriteFixedUtf16(bold ? "Bold" : "Regular", 32); // elfStyle (64 bytes)
        _bw.Write(0u);                                // elfVersion
        _bw.Write(0u);                                // elfStyleSize
        _bw.Write(0u);                                // elfMatch
        _bw.Write(0u);                                // elfReserved
        _bw.Write(new byte[4]);                       // elfVendorId
        _bw.Write(0u);                                // elfCulture
        _bw.Write(new byte[10]);                      // elfPanose
        _bw.Write((ushort)0);                         // padding to 320 bytes
        return h;
    }

    private void WriteFixedUtf16(string s, int charCapacity)
    {
        byte[] buf = new byte[charCapacity * 2];
        if (!string.IsNullOrEmpty(s))
        {
            string clipped = s.Length >= charCapacity ? s[..(charCapacity - 1)] : s;
            Encoding.Unicode.GetBytes(clipped, 0, clipped.Length, buf, 0);
        }
        _bw.Write(buf);
    }

    private void WritePoly16(uint recType, IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count < 2) return;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        var lpts = new (short X, short Y)[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            int lx = ToLogical(points[i].X);
            int ly = ToLogical(points[i].Y);
            TrackBounds(lx, ly);
            if (lx < minX) minX = lx;
            if (ly < minY) minY = ly;
            if (lx > maxX) maxX = lx;
            if (ly > maxY) maxY = ly;
            lpts[i] = (ClampInt16(lx), ClampInt16(ly));
        }

        uint size = (uint)(28 + points.Count * 4);
        WriteHeader(recType, size);
        _bw.Write(minX); _bw.Write(minY); _bw.Write(maxX); _bw.Write(maxY);
        _bw.Write((uint)points.Count);
        foreach (var (sx, sy) in lpts)
        {
            _bw.Write(sx);
            _bw.Write(sy);
        }
    }

    private void WriteSetMapMode(uint mode) => WriteSingleUIntRecord(EMR_SETMAPMODE, mode);

    private void WriteSingleUIntRecord(uint type, uint value)
    {
        WriteHeader(type, 12);
        _bw.Write(value);
    }

    private void WriteTwoIntsRecord(uint type, int a, int b)
    {
        WriteHeader(type, 16);
        _bw.Write(a);
        _bw.Write(b);
    }

    private void WriteHeader(uint type, uint size)
    {
        _bw.Write(type);
        _bw.Write(size);
        _recordCount++;
    }

    private static short ClampInt16(int v) =>
        (short)Math.Clamp(v, short.MinValue, short.MaxValue);

    public byte[] ToBytes()
    {
        // Append EMR_EOF (20 bytes)
        WriteHeader(EMR_EOF, 20);
        _bw.Write(0u);  // nPalEntries
        _bw.Write(16u); // offPalEntries
        _bw.Write(20u); // nSizeLast
        _bw.Flush();

        byte[] bodyBytes = _body.ToArray();
        const uint headerSize = 108;
        uint totalBytes = headerSize + (uint)bodyBytes.Length;
        uint totalRecords = _recordCount + 1; // +1 for EMR_HEADER
        ushort handleTableSize = (ushort)Math.Max(1, _maxHandle + 1);

        int bLeft = _boundMinX <= _boundMaxX ? _boundMinX : 0;
        int bTop = _boundMinY <= _boundMaxY ? _boundMinY : 0;
        int bRight = _boundMinX <= _boundMaxX ? _boundMaxX : Math.Max(1, (int)Math.Round(_logicalWidth / _scaleFactor));
        int bBottom = _boundMinY <= _boundMaxY ? _boundMaxY : Math.Max(1, (int)Math.Round(_logicalHeight / _scaleFactor));

        // 0.01 mm units at 96 DPI: px * 2540 / 96
        const double pxToHmm = 2540.0 / 96.0;
        int fLeft = (int)Math.Round(bLeft * pxToHmm);
        int fTop = (int)Math.Round(bTop * pxToHmm);
        int fRight = (int)Math.Round(bRight * pxToHmm);
        int fBottom = (int)Math.Round(bBottom * pxToHmm);

        using var ms = new MemoryStream((int)totalBytes);
        using var w = new BinaryWriter(ms, Encoding.Unicode, leaveOpen: true);

        w.Write(EMR_HEADER);        // iType (0)
        w.Write(headerSize);        // nSize (4)
        w.Write(bLeft);             // rclBounds.left (8)
        w.Write(bTop);              // rclBounds.top (12)
        w.Write(bRight);            // rclBounds.right (16)
        w.Write(bBottom);           // rclBounds.bottom (20)
        w.Write(fLeft);             // rclFrame.left (24)
        w.Write(fTop);              // rclFrame.top (28)
        w.Write(fRight);            // rclFrame.right (32)
        w.Write(fBottom);           // rclFrame.bottom (36)
        w.Write(EmfSignature);      // dSignature = 0x464D4520 (40)
        w.Write(EmfVersion);        // nVersion = 0x00010000 (44)
        w.Write(totalBytes);        // nBytes (48)
        w.Write(totalRecords);      // nRecords (52)
        w.Write(handleTableSize);   // nHandles (56)
        w.Write((ushort)0);         // sReserved (58)
        w.Write(0u);                // nDescription (60)
        w.Write(0u);                // offDescription (64)
        w.Write(0u);                // nPalEntries (68)
        w.Write(1920);              // szlDevice.cx (72)
        w.Write(1080);              // szlDevice.cy (76)
        w.Write(508);               // szlMillimeters.cx (80)
        w.Write(286);               // szlMillimeters.cy (84)
        w.Write(0u);                // cbPixelFormat (88)
        w.Write(0u);                // offPixelFormat (92)
        w.Write(0u);                // bOpenGL (96)
        w.Write(508000);            // szlMicrometers.cx (100)
        w.Write(286000);            // szlMicrometers.cy (104)
        w.Write(bodyBytes);
        w.Flush();
        return ms.ToArray();
    }
}

public sealed record EmfValidationReport(
    bool IsValid,
    uint Signature,
    uint Version,
    uint DeclaredBytes,
    uint ActualBytes,
    uint DeclaredRecords,
    uint ParsedRecords,
    ushort Handles,
    (int Left, int Top, int Right, int Bottom) Bounds,
    (int Left, int Top, int Right, int Bottom) Frame,
    IReadOnlyList<uint> RecordTypes,
    IReadOnlyList<string> Errors);

/// <summary>
/// Structural binary validator for MS-EMF streams used in automated tests and CLI diagnostics.
/// </summary>
public static class EmfValidator
{
    public static EmfValidationReport Validate(byte[] data)
    {
        var errors = new List<string>();
        var recordTypes = new List<uint>();

        if (data.Length < 108)
        {
            errors.Add($"EMF stream too small ({data.Length} bytes, minimum ENHMETAHEADER is 108 bytes).");
            return new EmfValidationReport(false, 0, 0, 0, (uint)data.Length, 0, 0, 0, (0, 0, 0, 0), (0, 0, 0, 0), recordTypes, errors);
        }

        using var ms = new MemoryStream(data, writable: false);
        using var r = new BinaryReader(ms);

        uint headerType = r.ReadUInt32();
        uint headerSize = r.ReadUInt32();
        var bounds = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        var frame = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        uint sig = r.ReadUInt32();
        uint ver = r.ReadUInt32();
        uint nBytes = r.ReadUInt32();
        uint nRecords = r.ReadUInt32();
        ushort nHandles = r.ReadUInt16();

        if (headerType != EmfWriter.EMR_HEADER) errors.Add($"Expected EMR_HEADER (1), got {headerType}.");
        if (headerSize < 88 || headerSize % 4 != 0) errors.Add($"Invalid header size {headerSize}.");
        if (sig != EmfWriter.EmfSignature) errors.Add($"Invalid EMF signature 0x{sig:X8}, expected 0x{EmfWriter.EmfSignature:X8}.");
        if (ver != EmfWriter.EmfVersion) errors.Add($"Invalid EMF version 0x{ver:X8}.");
        if (nBytes != data.Length) errors.Add($"Declared nBytes ({nBytes}) != actual byte length ({data.Length}).");
        if (bounds.Item3 < bounds.Item1 || bounds.Item4 < bounds.Item2) errors.Add("Invalid negative Bounds rectangle.");
        if (frame.Item3 < frame.Item1 || frame.Item4 < frame.Item2) errors.Add("Invalid negative Frame rectangle.");

        // Walk all records from byte 0
        long offset = 0;
        uint parsed = 0;
        while (offset + 8 <= data.Length)
        {
            ms.Position = offset;
            uint rType = r.ReadUInt32();
            uint rSize = r.ReadUInt32();
            if (rSize < 8 || rSize % 4 != 0 || offset + rSize > data.Length)
            {
                errors.Add($"Corrupt record #{parsed} at offset {offset}: type={rType}, size={rSize}.");
                break;
            }
            recordTypes.Add(rType);
            parsed++;
            offset += rSize;
            if (rType == EmfWriter.EMR_EOF)
                break;
        }

        if (parsed != nRecords) errors.Add($"Declared nRecords ({nRecords}) != parsed records ({parsed}).");
        if (recordTypes.Count == 0 || recordTypes[^1] != EmfWriter.EMR_EOF) errors.Add("EMF stream does not terminate with EMR_EOF (14).");
        if (offset != data.Length) errors.Add($"Trailing unparsed bytes after EMR_EOF ({data.Length - offset} bytes).");

        return new EmfValidationReport(
            errors.Count == 0, sig, ver, nBytes, (uint)data.Length,
            nRecords, parsed, nHandles, bounds, frame, recordTypes, errors);
    }
}

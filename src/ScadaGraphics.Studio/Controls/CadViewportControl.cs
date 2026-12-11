using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ScadaGraphics.Cad;
using SkiaSharp;

namespace ScadaGraphics.Studio.Controls;

public enum CadViewportToolMode
{
    BoxCrop,
    PickBlock,
    Pan
}

public sealed class CadViewportControl : Control
{
    public static readonly StyledProperty<CadViewportScene?> SceneProperty =
        AvaloniaProperty.Register<CadViewportControl, CadViewportScene?>(nameof(Scene));

    public static readonly StyledProperty<CadViewportToolMode> ToolModeProperty =
        AvaloniaProperty.Register<CadViewportControl, CadViewportToolMode>(nameof(ToolMode), CadViewportToolMode.BoxCrop);

    public static readonly StyledProperty<bool> DarkCanvasProperty =
        AvaloniaProperty.Register<CadViewportControl, bool>(nameof(DarkCanvas), true);

    public static readonly StyledProperty<CadWorldBounds?> ActiveCropBoundsProperty =
        AvaloniaProperty.Register<CadViewportControl, CadWorldBounds?>(nameof(ActiveCropBounds));

    public static readonly StyledProperty<CadCropMode> ActiveCropModeProperty =
        AvaloniaProperty.Register<CadViewportControl, CadCropMode>(nameof(ActiveCropMode), CadCropMode.WindowInside);

    public event Action<CadWorldBounds, CadCropMode>? CropSelected;
    public event Action<CadBlockInstanceBox>? BlockPicked;
    public event Action<string>? HudTextChanged;

    private WriteableBitmap? _cachedBitmap;
    private bool _sceneDirty = true;
    private int _cachedPixelW;
    private int _cachedPixelH;

    // Camera in CAD world space (Y-up)
    private double _viewCenterX;
    private double _viewCenterY;
    private double _pixelsPerWorldUnit = 1.0;
    private double _fitPixelsPerWorldUnit = 1.0;
    private bool _cameraInitialized;

    // Pointer interaction state
    private bool _isPanning;
    private Point _panLastPos;
    private bool _isDraggingCrop;
    private Point _cropDragStart;
    private Point _cropDragCurrent;
    private Point _lastPointerPos;
    private bool _hasPointer;
    private CadBlockInstanceBox? _hoveredBlock;

    // Reusable overlay brushes/pens
    private static readonly IBrush DimMaskBrush = new SolidColorBrush(Color.FromArgb(115, 6, 10, 16));
    private static readonly IBrush WindowFillBrush = new SolidColorBrush(Color.FromArgb(42, 59, 130, 246));
    private static readonly IPen WindowBorderPen = new Pen(new SolidColorBrush(Color.Parse("#60A5FA")), 1.6);
    private static readonly IBrush CrossingFillBrush = new SolidColorBrush(Color.FromArgb(42, 34, 197, 94));
    private static readonly IPen CrossingBorderPen = new Pen(new SolidColorBrush(Color.Parse("#4ADE80")), 1.6, new DashStyle([6, 4], 0));
    private static readonly IBrush ActiveCropFillBrush = new SolidColorBrush(Color.FromArgb(24, 56, 189, 248));
    private static readonly IPen ActiveCropPen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 2.0);
    private static readonly IBrush HoverBlockFillBrush = new SolidColorBrush(Color.FromArgb(48, 245, 158, 11));
    private static readonly IPen HoverBlockPen = new Pen(new SolidColorBrush(Color.Parse("#FBBF24")), 2.0);
    private static readonly IBrush HudBgBrush = new SolidColorBrush(Color.FromArgb(210, 15, 23, 42));
    private static readonly IPen HudBorderPen = new Pen(new SolidColorBrush(Color.Parse("#334155")), 1);
    private static readonly IBrush HudTextBrush = new SolidColorBrush(Color.Parse("#E2E8F0"));
    private static readonly IBrush HintAccentBrush = new SolidColorBrush(Color.Parse("#FBBF24"));
    private static readonly Typeface MonoTypeface = new("Consolas, Cascadia Mono, monospace");
    private static readonly Typeface UiTypeface = new("Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.SemiBold);

    static CadViewportControl()
    {
        AffectsRender<CadViewportControl>(
            SceneProperty, ToolModeProperty, DarkCanvasProperty, ActiveCropBoundsProperty, ActiveCropModeProperty);
    }

    public CadViewportControl()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public CadViewportScene? Scene
    {
        get => GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    public CadViewportToolMode ToolMode
    {
        get => GetValue(ToolModeProperty);
        set => SetValue(ToolModeProperty, value);
    }

    public bool DarkCanvas
    {
        get => GetValue(DarkCanvasProperty);
        set => SetValue(DarkCanvasProperty, value);
    }

    public CadWorldBounds? ActiveCropBounds
    {
        get => GetValue(ActiveCropBoundsProperty);
        set => SetValue(ActiveCropBoundsProperty, value);
    }

    public CadCropMode ActiveCropMode
    {
        get => GetValue(ActiveCropModeProperty);
        set => SetValue(ActiveCropModeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SceneProperty)
        {
            _hoveredBlock = null;
            _sceneDirty = true;
            if (Scene is not null)
            {
                if (!_cameraInitialized || change.OldValue is null ||
                    !BoundsClose(((CadViewportScene)change.OldValue).WorldBounds, Scene.WorldBounds))
                {
                    _cameraInitialized = false;
                    FitToDrawing();
                }
            }
            InvalidateVisual();
        }
        else if (change.Property == DarkCanvasProperty)
        {
            _sceneDirty = true;
            InvalidateVisual();
        }
        else if (change.Property == ToolModeProperty)
        {
            _hoveredBlock = null;
            UpdateCursor();
            InvalidateVisual();
        }
        else if (change.Property == BoundsProperty)
        {
            _sceneDirty = true;
            if (!_cameraInitialized && Scene is not null && Bounds.Width > 10 && Bounds.Height > 10)
                FitToDrawing();
            InvalidateVisual();
        }
    }

    public void FitToDrawing()
    {
        if (Scene is null || !Scene.WorldBounds.IsValid)
            return;
        FitToBounds(Scene.WorldBounds, resetFitReference: true);
    }

    public void ZoomToActiveCrop()
    {
        if (ActiveCropBounds.HasValue && ActiveCropBounds.Value.Normalized().IsValid)
            FitToBounds(ActiveCropBounds.Value.Normalized(), resetFitReference: false);
    }

    public void ZoomByStep(double factor)
    {
        if (Scene is null || Bounds.Width < 10 || Bounds.Height < 10)
            return;
        ZoomAt(new Point(Bounds.Width * 0.5, Bounds.Height * 0.5), factor);
    }

    private void FitToBounds(CadWorldBounds bounds, bool resetFitReference)
    {
        if (Bounds.Width < 10 || Bounds.Height < 10 || !bounds.IsValid)
        {
            _cameraInitialized = false;
            return;
        }

        double bw = Math.Max(1e-3, bounds.Width);
        double bh = Math.Max(1e-3, bounds.Height);
        double scale = Math.Min((Bounds.Width * 0.92) / bw, (Bounds.Height * 0.92) / bh);
        if (!double.IsFinite(scale) || scale <= 0)
            scale = 1.0;

        _viewCenterX = (bounds.MinX + bounds.MaxX) * 0.5;
        _viewCenterY = (bounds.MinY + bounds.MaxY) * 0.5;
        _pixelsPerWorldUnit = scale;
        if (resetFitReference)
            _fitPixelsPerWorldUnit = scale;
        _cameraInitialized = true;
        _sceneDirty = true;
        RaiseHudUpdate();
        InvalidateVisual();
    }

    private void UpdateCursor()
    {
        Cursor = _isPanning || ToolMode == CadViewportToolMode.Pan
            ? new Cursor(StandardCursorType.Hand)
            : new Cursor(StandardCursorType.Cross);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Scene is null || Bounds.Width < 10 || Bounds.Height < 10)
            return;

        double factor = e.Delta.Y > 0 ? 1.25 : 0.8;
        ZoomAt(e.GetPosition(this), factor);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Scene is null) return;

        Point pos = e.GetPosition(this);
        _lastPointerPos = pos;
        _hasPointer = true;

        if (e.ClickCount == 2 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            FitToDrawing();
            e.Handled = true;
            return;
        }

        PointerPointProperties props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed || props.IsMiddleButtonPressed ||
            (props.IsLeftButtonPressed && ToolMode == CadViewportToolMode.Pan))
        {
            _isPanning = true;
            _panLastPos = pos;
            e.Pointer.Capture(this);
            UpdateCursor();
            e.Handled = true;
            return;
        }

        if (props.IsLeftButtonPressed && ToolMode == CadViewportToolMode.BoxCrop)
        {
            _isDraggingCrop = true;
            _cropDragStart = pos;
            _cropDragCurrent = pos;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (props.IsLeftButtonPressed && ToolMode == CadViewportToolMode.PickBlock)
        {
            var (wx, wy) = ScreenToWorld(pos);
            CadBlockInstanceBox? hit = Scene.HitTestBlock(wx, wy);
            if (hit is not null)
            {
                _hoveredBlock = hit;
                BlockPicked?.Invoke(hit);
                InvalidateVisual();
            }
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point pos = e.GetPosition(this);
        _lastPointerPos = pos;
        _hasPointer = true;

        if (_isPanning && Scene is not null)
        {
            double dx = pos.X - _panLastPos.X;
            double dy = pos.Y - _panLastPos.Y;
            _panLastPos = pos;

            _viewCenterX -= dx / _pixelsPerWorldUnit;
            _viewCenterY += dy / _pixelsPerWorldUnit;
            _sceneDirty = true;
            RaiseHudUpdate();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isDraggingCrop)
        {
            _cropDragCurrent = pos;
            RaiseHudUpdate();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (Scene is not null && ToolMode == CadViewportToolMode.PickBlock)
        {
            var (wx, wy) = ScreenToWorld(pos);
            CadBlockInstanceBox? hit = Scene.HitTestBlock(wx, wy);
            if (!Equals(hit, _hoveredBlock))
            {
                _hoveredBlock = hit;
                InvalidateVisual();
            }
        }

        RaiseHudUpdate();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_isPanning)
        {
            _isPanning = false;
            e.Pointer.Capture(null);
            UpdateCursor();
            e.Handled = true;
            return;
        }

        if (_isDraggingCrop)
        {
            _isDraggingCrop = false;
            e.Pointer.Capture(null);

            double dx = _cropDragCurrent.X - _cropDragStart.X;
            double dy = _cropDragCurrent.Y - _cropDragStart.Y;
            if (Math.Abs(dx) >= 6 && Math.Abs(dy) >= 6 && Scene is not null)
            {
                var (w1x, w1y) = ScreenToWorld(_cropDragStart);
                var (w2x, w2y) = ScreenToWorld(_cropDragCurrent);
                var bounds = new CadWorldBounds(w1x, w1y, w2x, w2y).Normalized();
                // AutoCAD convention: Left->Right = Window (Inside), Right->Left = Crossing
                CadCropMode mode = dx >= 0 ? CadCropMode.WindowInside : CadCropMode.Crossing;
                CropSelected?.Invoke(bounds, mode);
            }

            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hasPointer = false;
        if (_hoveredBlock is not null)
        {
            _hoveredBlock = null;
            InvalidateVisual();
        }
    }

    private void ZoomAt(Point screenPt, double factor)
    {
        var (wxBefore, wyBefore) = ScreenToWorld(screenPt);

        double minScale = Math.Max(1e-9, _fitPixelsPerWorldUnit * 0.2);
        double maxScale = Math.Max(minScale * 10, _fitPixelsPerWorldUnit * 2500.0);
        double newScale = Math.Clamp(_pixelsPerWorldUnit * factor, minScale, maxScale);
        if (Math.Abs(newScale - _pixelsPerWorldUnit) < 1e-12)
            return;

        _pixelsPerWorldUnit = newScale;
        _viewCenterX = wxBefore - (screenPt.X - Bounds.Width * 0.5) / _pixelsPerWorldUnit;
        _viewCenterY = wyBefore + (screenPt.Y - Bounds.Height * 0.5) / _pixelsPerWorldUnit;
        _sceneDirty = true;
        RaiseHudUpdate();
        InvalidateVisual();
    }

    private (double Wx, double Wy) ScreenToWorld(Point pt) =>
    (
        _viewCenterX + (pt.X - Bounds.Width * 0.5) / _pixelsPerWorldUnit,
        _viewCenterY - (pt.Y - Bounds.Height * 0.5) / _pixelsPerWorldUnit
    );

    private Point WorldToScreen(double wx, double wy) => new(
        Bounds.Width * 0.5 + (wx - _viewCenterX) * _pixelsPerWorldUnit,
        Bounds.Height * 0.5 - (wy - _viewCenterY) * _pixelsPerWorldUnit);

    private Rect WorldBoundsToScreenRect(CadWorldBounds b)
    {
        Point topLeft = WorldToScreen(b.MinX, b.MaxY);
        Point bottomRight = WorldToScreen(b.MaxX, b.MinY);
        double x = Math.Min(topLeft.X, bottomRight.X);
        double y = Math.Min(topLeft.Y, bottomRight.Y);
        double w = Math.Abs(bottomRight.X - topLeft.X);
        double h = Math.Abs(bottomRight.Y - topLeft.Y);
        return new Rect(x, y, w, h);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w < 4 || h < 4)
            return;

        if (Scene is null)
        {
            context.FillRectangle(new SolidColorBrush(DarkCanvas ? Color.Parse("#0C1118") : Color.Parse("#EEF2F6")), new Rect(0, 0, w, h));
            var emptyText = new FormattedText(
                "Open or drop an AutoCAD .dwg / .dxf drawing to zoom, pan, box-crop, or click-pick blocks at full vector sharpness.",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                UiTypeface,
                12.5,
                new SolidColorBrush(Color.Parse("#64748B")));
            context.DrawText(emptyText, new Point(Math.Max(16, (w - emptyText.Width) * 0.5), (h - emptyText.Height) * 0.5));
            return;
        }

        if (!_cameraInitialized)
            FitToDrawing();

        double dpiScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        int pixelW = Math.Max(1, (int)Math.Ceiling(w * dpiScale));
        int pixelH = Math.Max(1, (int)Math.Ceiling(h * dpiScale));

        if (_sceneDirty || _cachedBitmap is null || _cachedPixelW != pixelW || _cachedPixelH != pixelH)
        {
            RenderSceneToBitmap(Scene, pixelW, pixelH, dpiScale);
            _sceneDirty = false;
        }

        if (_cachedBitmap is not null)
        {
            context.DrawImage(
                _cachedBitmap,
                new Rect(0, 0, _cachedPixelW, _cachedPixelH),
                new Rect(0, 0, w, h));
        }

        // Draw active crop box & dim exterior
        if (ActiveCropBounds.HasValue && ActiveCropBounds.Value.Normalized().IsValid)
        {
            Rect cr = WorldBoundsToScreenRect(ActiveCropBounds.Value.Normalized());
            if (cr.Width > 1 && cr.Height > 1)
            {
                // Subtle dim around active crop region
                context.FillRectangle(DimMaskBrush, new Rect(0, 0, w, Math.Max(0, cr.Top)));
                context.FillRectangle(DimMaskBrush, new Rect(0, Math.Min(h, cr.Bottom), w, Math.Max(0, h - cr.Bottom)));
                context.FillRectangle(DimMaskBrush, new Rect(0, Math.Max(0, cr.Top), Math.Max(0, cr.Left), Math.Max(0, Math.Min(h, cr.Bottom) - Math.Max(0, cr.Top))));
                context.FillRectangle(DimMaskBrush, new Rect(Math.Min(w, cr.Right), Math.Max(0, cr.Top), Math.Max(0, w - cr.Right), Math.Max(0, Math.Min(h, cr.Bottom) - Math.Max(0, cr.Top))));

                context.FillRectangle(ActiveCropFillBrush, cr);
                context.DrawRectangle(ActiveCropPen, cr);
            }
        }

        // Draw hovered AutoCAD INSERT block box in PickBlock mode
        if (ToolMode == CadViewportToolMode.PickBlock && _hoveredBlock is not null)
        {
            Rect br = WorldBoundsToScreenRect(_hoveredBlock.Bounds);
            context.FillRectangle(HoverBlockFillBrush, br);
            context.DrawRectangle(HoverBlockPen, br);

            string tag = $"BLOCK: {_hoveredBlock.BlockName} ({_hoveredBlock.PrimitiveCount:N0} items) — Click to isolate";
            var ft = new FormattedText(tag, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypeface, 11.5, HintAccentBrush);
            double lx = Math.Clamp(br.Left, 8, Math.Max(8, w - ft.Width - 18));
            double ly = br.Top > 28 ? br.Top - 24 : Math.Min(h - 28, br.Bottom + 6);
            context.DrawRectangle(HudBgBrush, HudBorderPen, new Rect(lx - 6, ly - 3, ft.Width + 12, ft.Height + 6), 4, 4);
            context.DrawText(ft, new Point(lx, ly));
        }

        // Draw active marquee drag rectangle (AutoCAD Left->Right Blue Window vs Right->Left Green Crossing)
        if (_isDraggingCrop)
        {
            double x = Math.Min(_cropDragStart.X, _cropDragCurrent.X);
            double y = Math.Min(_cropDragStart.Y, _cropDragCurrent.Y);
            double rw = Math.Abs(_cropDragCurrent.X - _cropDragStart.X);
            double rh = Math.Abs(_cropDragCurrent.Y - _cropDragStart.Y);
            bool isWindow = _cropDragCurrent.X >= _cropDragStart.X;
            var dragRect = new Rect(x, y, rw, rh);

            context.FillRectangle(isWindow ? WindowFillBrush : CrossingFillBrush, dragRect);
            context.DrawRectangle(isWindow ? WindowBorderPen : CrossingBorderPen, dragRect);

            string modeLabel = isWindow
                ? "WINDOW (Inside only — skips external pipes)"
                : "CROSSING (Includes touching lines)";
            var ft = new FormattedText(modeLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypeface, 11, HudTextBrush);
            double lx = Math.Clamp(x, 8, Math.Max(8, w - ft.Width - 16));
            double ly = y > 26 ? y - 22 : y + rh + 6;
            context.DrawRectangle(HudBgBrush, HudBorderPen, new Rect(lx - 5, ly - 2, ft.Width + 10, ft.Height + 4), 3, 3);
            context.DrawText(ft, new Point(lx, ly));
        }

        // Bottom-left compact HUD bar
        double zoomRatio = _fitPixelsPerWorldUnit > 0 ? _pixelsPerWorldUnit / _fitPixelsPerWorldUnit : 1.0;
        string modeHint = ToolMode switch
        {
            CadViewportToolMode.BoxCrop => "L→R: Inside · R→L: Crossing · Wheel: Zoom · R-Drag: Pan",
            CadViewportToolMode.PickBlock => "Pick Block (Hover & click) · Wheel: Zoom · R-Drag: Pan",
            _ => "Pan (Drag) · Wheel: Zoom · DblClick: Fit"
        };
        string coordSuffix = string.Empty;
        if (_hasPointer)
        {
            var (wx, wy) = ScreenToWorld(_lastPointerPos);
            coordSuffix = $"  |  X:{wx:0.#} Y:{wy:0.#}";
        }
        string hud = $"Zoom {zoomRatio:0.0}x{coordSuffix}  |  {modeHint}";
        var hudFt = new FormattedText(hud, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MonoTypeface, 10.5, HudTextBrush)
        {
            MaxTextWidth = Math.Max(80, w - 30),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        double hudBoxW = Math.Min(w - 16, hudFt.Width + 14);
        context.DrawRectangle(HudBgBrush, HudBorderPen, new Rect(8, h - hudFt.Height - 14, hudBoxW, hudFt.Height + 8), 4, 4);
        context.DrawText(hudFt, new Point(15, h - hudFt.Height - 10));
    }

    private void RenderSceneToBitmap(CadViewportScene scene, int pixelW, int pixelH, double dpiScale)
    {
        if (_cachedBitmap is null || _cachedPixelW != pixelW || _cachedPixelH != pixelH)
        {
            _cachedBitmap?.Dispose();
            _cachedBitmap = new WriteableBitmap(
                new PixelSize(pixelW, pixelH),
                new Vector(96 * dpiScale, 96 * dpiScale),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            _cachedPixelW = pixelW;
            _cachedPixelH = pixelH;
        }

        bool dark = DarkCanvas;
        double physScale = _pixelsPerWorldUnit * dpiScale;
        double halfW = pixelW * 0.5;
        double halfH = pixelH * 0.5;

        double visMinX = _viewCenterX - halfW / physScale;
        double visMaxX = _viewCenterX + halfW / physScale;
        double visMinY = _viewCenterY - halfH / physScale;
        double visMaxY = _viewCenterY + halfH / physScale;

        // Sub-pixel LOD threshold when zoomed far out
        double minWorldSpan = 0.55 / physScale;

        using ILockedFramebuffer fb = _cachedBitmap.Lock();
        var info = new SKImageInfo(pixelW, pixelH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using SKSurface surface = SKSurface.Create(info, fb.Address, fb.RowBytes);
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(dark ? new SKColor(12, 17, 24) : new SKColor(238, 242, 246));

        DrawAdaptiveGrid(canvas, pixelW, pixelH, physScale, halfW, halfH, visMinX, visMaxX, visMinY, visMaxY, dark);

        var colorCache = new Dictionary<string, SKColor>(StringComparer.OrdinalIgnoreCase);
        SKColor ResolveColor(string hex)
        {
            if (colorCache.TryGetValue(hex, out SKColor cached))
                return cached;
            SKColor c = ParseDisplayColor(hex, dark);
            colorCache[hex] = c;
            return c;
        }

        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeWidth = Math.Max(1.0f, (float)(1.05 * dpiScale)),
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };
        using var fillPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };
        using var path = new SKPath();

        // 1. Polylines & compound paths (frustum-culled & screen-space stroked for zero blur at any zoom!)
        foreach (CadViewportPolyline poly in scene.Polylines)
        {
            if (poly.MaxX < visMinX || poly.MinX > visMaxX || poly.MaxY < visMinY || poly.MinY > visMaxY)
                continue;

            double bw = poly.MaxX - poly.MinX;
            double bh = poly.MaxY - poly.MinY;
            if (bw < minWorldSpan && bh < minWorldSpan)
                continue;

            float[] xy = poly.PointsXY;
            if (xy.Length < 4) continue;

            if (xy.Length == 4 && !poly.IsClosed && poly.FillHex is null)
            {
                float sx0 = (float)(halfW + (xy[0] - _viewCenterX) * physScale);
                float sy0 = (float)(halfH - (xy[1] - _viewCenterY) * physScale);
                float sx1 = (float)(halfW + (xy[2] - _viewCenterX) * physScale);
                float sy1 = (float)(halfH - (xy[3] - _viewCenterY) * physScale);
                strokePaint.Color = ResolveColor(poly.StrokeHex);
                canvas.DrawLine(sx0, sy0, sx1, sy1, strokePaint);
                continue;
            }

            path.Rewind();
            float firstX = (float)(halfW + (xy[0] - _viewCenterX) * physScale);
            float firstY = (float)(halfH - (xy[1] - _viewCenterY) * physScale);
            path.MoveTo(firstX, firstY);
            for (int i = 2; i < xy.Length; i += 2)
            {
                float sx = (float)(halfW + (xy[i] - _viewCenterX) * physScale);
                float sy = (float)(halfH - (xy[i + 1] - _viewCenterY) * physScale);
                path.LineTo(sx, sy);
            }
            if (poly.IsClosed)
                path.Close();

            if (!string.IsNullOrEmpty(poly.FillHex))
            {
                SKColor fc = ResolveColor(poly.FillHex);
                fillPaint.Color = fc.WithAlpha(165);
                canvas.DrawPath(path, fillPaint);
            }

            if (!string.IsNullOrEmpty(poly.StrokeHex))
            {
                strokePaint.Color = ResolveColor(poly.StrokeHex);
                canvas.DrawPath(path, strokePaint);
            }
        }

        // 2. Circles
        foreach (CadViewportCircle circ in scene.Circles)
        {
            if (circ.Cx + circ.Radius < visMinX || circ.Cx - circ.Radius > visMaxX ||
                circ.Cy + circ.Radius < visMinY || circ.Cy - circ.Radius > visMaxY)
                continue;

            float sr = (float)(circ.Radius * physScale);
            if (sr < 0.45f) continue;

            float sx = (float)(halfW + (circ.Cx - _viewCenterX) * physScale);
            float sy = (float)(halfH - (circ.Cy - _viewCenterY) * physScale);

            if (!string.IsNullOrEmpty(circ.FillHex))
            {
                fillPaint.Color = ResolveColor(circ.FillHex).WithAlpha(165);
                canvas.DrawCircle(sx, sy, sr, fillPaint);
            }
            strokePaint.Color = ResolveColor(circ.StrokeHex);
            canvas.DrawCircle(sx, sy, sr, strokePaint);
        }

        // 3. Ellipses
        foreach (CadViewportEllipse ell in scene.Ellipses)
        {
            float maxR = Math.Max(ell.Rx, ell.Ry);
            if (ell.Cx + maxR < visMinX || ell.Cx - maxR > visMaxX ||
                ell.Cy + maxR < visMinY || ell.Cy - maxR > visMaxY)
                continue;

            float srx = (float)(ell.Rx * physScale);
            float sry = (float)(ell.Ry * physScale);
            if (srx < 0.45f && sry < 0.45f) continue;

            float sx = (float)(halfW + (ell.Cx - _viewCenterX) * physScale);
            float sy = (float)(halfH - (ell.Cy - _viewCenterY) * physScale);

            canvas.Save();
            canvas.Translate(sx, sy);
            if (Math.Abs(ell.RotationDeg) > 0.01f)
                canvas.RotateDegrees(-ell.RotationDeg);
            var oval = new SKRect(-srx, -sry, srx, sry);
            if (!string.IsNullOrEmpty(ell.FillHex))
            {
                fillPaint.Color = ResolveColor(ell.FillHex).WithAlpha(165);
                canvas.DrawOval(oval, fillPaint);
            }
            strokePaint.Color = ResolveColor(ell.StrokeHex);
            canvas.DrawOval(oval, strokePaint);
            canvas.Restore();
        }

        // 4. CAD Text labels (rendered crisply once large enough to read on screen)
        if (scene.Texts.Count > 0)
        {
            using var textFont = new SKFont(SKTypeface.Default, 12f);
            using var textPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };

            foreach (CadViewportText txt in scene.Texts)
            {
                float screenFontSize = (float)(txt.Height * physScale);
                if (screenFontSize < 4.5f)
                    continue;
                if (txt.X > visMaxX || txt.Y > visMaxY || txt.Y + txt.Height * 2 < visMinY)
                    continue;

                float sx = (float)(halfW + (txt.X - _viewCenterX) * physScale);
                float sy = (float)(halfH - (txt.Y - _viewCenterY) * physScale);
                if (sx < -pixelW || sx > pixelW * 2)
                    continue;

                textFont.Size = Math.Clamp(screenFontSize, 6f, 96f);
                textPaint.Color = ResolveColor(txt.ColorHex);

                if (Math.Abs(txt.RotationDeg) > 0.1f)
                {
                    canvas.Save();
                    canvas.Translate(sx, sy);
                    canvas.RotateDegrees(-txt.RotationDeg);
                    canvas.DrawText(txt.Text, 0, 0, textFont, textPaint);
                    canvas.Restore();
                }
                else
                {
                    canvas.DrawText(txt.Text, sx, sy, textFont, textPaint);
                }
            }
        }
    }

    private void DrawAdaptiveGrid(
        SKCanvas canvas, int pixelW, int pixelH, double physScale,
        double halfW, double halfH,
        double visMinX, double visMaxX, double visMinY, double visMaxY, bool dark)
    {
        double targetWorldStep = 48.0 / physScale;
        if (!double.IsFinite(targetWorldStep) || targetWorldStep <= 0)
            return;

        double pow10 = Math.Pow(10, Math.Floor(Math.Log10(targetWorldStep)));
        double norm = targetWorldStep / pow10;
        double step = norm < 2 ? pow10 : (norm < 5 ? pow10 * 2 : pow10 * 5);
        if (step <= 0 || !double.IsFinite(step))
            return;

        using var gridPaint = new SKPaint
        {
            Color = dark ? new SKColor(23, 32, 45) : new SKColor(218, 226, 235),
            StrokeWidth = 1f,
            IsAntialias = false
        };

        double startX = Math.Floor(visMinX / step) * step;
        int guard = 0;
        for (double x = startX; x <= visMaxX && guard++ < 200; x += step)
        {
            float sx = (float)(halfW + (x - _viewCenterX) * physScale);
            canvas.DrawLine(sx, 0, sx, pixelH, gridPaint);
        }

        double startY = Math.Floor(visMinY / step) * step;
        guard = 0;
        for (double y = startY; y <= visMaxY && guard++ < 200; y += step)
        {
            float sy = (float)(halfH - (y - _viewCenterY) * physScale);
            canvas.DrawLine(0, sy, pixelW, sy, gridPaint);
        }
    }

    private static SKColor ParseDisplayColor(string hex, bool darkCanvas)
    {
        if (!SKColor.TryParse(hex, out SKColor c))
            c = new SKColor(43, 50, 58);

        double lum = (0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue) / 255.0;
        if (darkCanvas)
        {
            // Remap dark slate / black AutoCAD lines to crisp AutoCAD white on dark background
            if (lum < 0.28)
                return new SKColor(232, 238, 245);
            return c;
        }
        else
        {
            // Remap pure white / very pale lines to dark slate on light background
            if (lum > 0.85)
                return new SKColor(43, 50, 58);
            return c;
        }
    }

    private static bool BoundsClose(CadWorldBounds a, CadWorldBounds b) =>
        Math.Abs(a.MinX - b.MinX) < 1e-3 &&
        Math.Abs(a.MinY - b.MinY) < 1e-3 &&
        Math.Abs(a.MaxX - b.MaxX) < 1e-3 &&
        Math.Abs(a.MaxY - b.MaxY) < 1e-3;

    private void RaiseHudUpdate()
    {
        if (HudTextChanged is null) return;
        double zoomRatio = _fitPixelsPerWorldUnit > 0 ? _pixelsPerWorldUnit / _fitPixelsPerWorldUnit : 1.0;
        HudTextChanged.Invoke($"Zoom: {zoomRatio:0.0}x");
    }
}

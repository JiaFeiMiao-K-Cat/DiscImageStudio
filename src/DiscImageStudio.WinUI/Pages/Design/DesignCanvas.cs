using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace DiscImageStudio.WinUI.Pages.Design;

/// <summary>WinUI port of the WPF DiscDesignCanvas: millimetre coordinates centred on the disc,
/// disc outline and content-ring guides, per-layer translate/rotate/scale, a dim mask outside
/// the content ring, data-region guides, and a selection frame with corner scale
/// handles and a rotation handle. The geometry, hit tests, zoom and pan rules are the WPF
/// control's; only the drawing is retained WinUI shapes instead of OnRender.</summary>
internal sealed class DesignCanvas : UserControl
{
    private const double ViewMarginMm = 3.0;
    private const double HandleSize = 8.0;
    private const double RotateHandleDistance = 26.0;
    private const double MinScale = 0.05;
    private const double MinZoom = 0.25;
    private const double MaxZoom = 12.0;
    private const double ZoomStep = 1.25;
    private const double WheelZoomStep = 1.15;

    private readonly DesignViewModel _design;
    private readonly Canvas _root = new();
    private readonly Ellipse _disc = new(), _hub = new(), _guideDisc = new(), _guideOuter = new(), _guideInner = new();
    private readonly Path _cross = new() { StrokeThickness = 1 };
    private readonly Canvas _layers = new();
    private readonly Path _mask = new();
    private readonly Canvas _selection = new();
    private readonly TextBlock _hint = new() { FontSize = 14 };
    private readonly Canvas _regions = new();
    private readonly Dictionary<DesignLayerViewModel, LayerVisual> _visuals = new();
    private bool _renderQueued;

    private DragMode _dragMode;
    private Point _dragStartMm;
    private double _dragStartTranslateX, _dragStartTranslateY, _dragStartScale = 1, _dragStartDistanceMm = 1;
    private double _dragStartRotationDeg, _dragStartMouseAngleDeg;
    private bool _isDragging, _isPanning;
    private Point _panOffset, _panStartOffset, _panStartMouse;
    private double _zoom = 1;

    private enum DragMode { None, Move, Scale, Rotate }

    private sealed class LayerVisual
    {
        internal readonly Image Image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
        internal readonly Polygon Outline = new() { StrokeThickness = 1, StrokeDashArray = [4, 2], IsHitTestVisible = false };
        internal readonly CompositeTransform Transform = new();
        internal LayerVisual() => Image.RenderTransform = Transform;
    }

    internal DesignCanvas(DesignViewModel design)
    {
        _design = design;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Content = _root;
        _guideDisc.StrokeThickness = _guideOuter.StrokeThickness = _guideInner.StrokeThickness = 1;
        foreach (UIElement element in new UIElement[] { _disc, _hub, _guideDisc, _guideOuter, _guideInner, _cross, _layers, _mask, _selection, _hint, _regions })
        {
            element.IsHitTestVisible = false;
            _root.Children.Add(element);
        }
        _root.Background = new SolidColorBrush(Colors.Transparent);

        SizeChanged += (_, _) =>
        {
            _root.Clip = new RectangleGeometry { Rect = new Rect(0, 0, ActualWidth, ActualHeight) };
            Invalidate();
        };
        ActualThemeChanged += (_, _) => Invalidate();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += (_, _) => { _isDragging = false; _isPanning = false; _dragMode = DragMode.None; };
        PointerWheelChanged += OnPointerWheelChanged;
        DoubleTapped += OnDoubleTapped;
    }

    /// <summary>Zoom on top of the fit-to-view scale (1 shows the whole disc).</summary>
    internal double ZoomFactor
    {
        get => _zoom;
        private set
        {
            double clamped = Math.Clamp(value, MinZoom, MaxZoom);
            if (clamped == _zoom) return;
            _zoom = clamped;
            ZoomChanged?.Invoke();
            Invalidate();
        }
    }

    internal (double Zoom, Point Offset) View
    {
        get => (_zoom, _panOffset);
        set
        {
            ZoomFactor = value.Zoom;
            _panOffset = value.Offset;
            Invalidate();
        }
    }

    internal string ZoomPercent => $"{Math.Round(_zoom * 100)}%";

    internal event Action? ZoomChanged;

    /// <summary>Rendered image elements (smoke check).</summary>
    internal int VisibleImageCount => _visuals.Values.Count(visual => visual.Image.Visibility == Visibility.Visible && visual.Image.Source is not null);

    internal bool HasSelectionFrame => _selection.Children.Count > 0;

    internal void ResetView()
    {
        _panOffset = default;
        if (_zoom != 1) ZoomFactor = 1;
        else Invalidate();
    }

    internal void ZoomIn() => ZoomAt(ZoomStep, ViewCenter);

    internal void ZoomOut() => ZoomAt(1.0 / ZoomStep, ViewCenter);

    // ---- Event wiring ----

    private void Attach()
    {
        Detach();
        _design.CanvasChanged += Invalidate;
        _design.Layers.CollectionChanged += OnLayersChanged;
        _design.PropertyChanged += OnDesignPropertyChanged;
        foreach (DesignLayerViewModel layer in _design.Layers) layer.PropertyChanged += OnLayerPropertyChanged;
        L.LanguageChanged += OnLanguageChanged;
        Invalidate();
    }

    private void Detach()
    {
        _design.CanvasChanged -= Invalidate;
        _design.Layers.CollectionChanged -= OnLayersChanged;
        _design.PropertyChanged -= OnDesignPropertyChanged;
        foreach (DesignLayerViewModel layer in _visuals.Keys.Concat(_design.Layers).Distinct())
            layer.PropertyChanged -= OnLayerPropertyChanged;
        L.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Invalidate();

    private void OnLayersChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.OldItems is not null)
            foreach (DesignLayerViewModel layer in args.OldItems) layer.PropertyChanged -= OnLayerPropertyChanged;
        if (args.NewItems is not null)
            foreach (DesignLayerViewModel layer in args.NewItems) layer.PropertyChanged += OnLayerPropertyChanged;
        if (args.Action == NotifyCollectionChangedAction.Reset)
            foreach (DesignLayerViewModel layer in _design.Layers)
            {
                layer.PropertyChanged -= OnLayerPropertyChanged;
                layer.PropertyChanged += OnLayerPropertyChanged;
            }
        Invalidate();
    }

    private void OnDesignPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DesignViewModel.DataRegions)
            or nameof(DesignViewModel.SelectedLayer) or nameof(DesignViewModel.HasLayers) or null or "")
            Invalidate();
    }

    private void OnLayerPropertyChanged(object? sender, PropertyChangedEventArgs e) => Invalidate();

    /// <summary>Coalesces repaint requests (a drag sets X then Y) into one pass per frame.</summary>
    private void Invalidate()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            _renderQueued = false;
            Render();
        });
    }

    // ---- Palette (Tokens.xaml for dark, Palette.Light.xaml for light) ----

    private bool Dark => ActualTheme != ElementTheme.Light;

    private Brush Solid(uint dark, uint light)
    {
        uint argb = Dark ? dark : light;
        return new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
    }

    private Brush BackdropBrush => Solid(0xFF0D0D0F, 0xFFE6E6EA);
    private Brush DiscBodyBrush => Solid(0xFF1C1C20, 0xFFFFFFFF);
    private Brush HubBrush => Solid(0xFF0D0D0F, 0xFFE2E2E6);
    private Brush GuideBrush => Solid(0x55A1A1AA, 0x5571717A);
    private Brush MaskBrush => Solid(0x88000000, 0x66000000);
    private Brush SelectionBrush => Solid(0xFF0078D4, 0xFF0078D4);
    private Brush DataRegionBrush => Solid(0x663385FF, 0x662569CC);
    private Brush MissingImageBrush => Solid(0xFFC42B48, 0xFFD61F4E);

    // ---- Coordinate mapping ----

    private double FitScale
    {
        get
        {
            double radiusMm = DesignViewModel.DiscRadiusMm + ViewMarginMm;
            return Math.Min(ActualWidth / (2 * radiusMm), ActualHeight / (2 * radiusMm));
        }
    }

    private double ViewScale => FitScale * _zoom;

    private Point ViewCenterBase => new(ActualWidth / 2, ActualHeight / 2);

    private Point ViewCenter => new(ViewCenterBase.X + _panOffset.X, ViewCenterBase.Y + _panOffset.Y);

    private Point ScreenFromMm(double xMm, double yMm)
    {
        Point center = ViewCenter;
        double scale = ViewScale;
        return new Point(center.X + xMm * scale, center.Y + yMm * scale);
    }

    private Point MmFromScreen(Point point)
    {
        Point center = ViewCenter;
        double scale = ViewScale;
        return new Point((point.X - center.X) / scale, (point.Y - center.Y) / scale);
    }

    private double ScreenLength(double mm) => mm * ViewScale;

    // ---- Geometry helpers (mm space) ----

    private static double SizeWidthMm(DesignLayerViewModel layer) => layer.BaseWidthMm * layer.Scale;

    private static double SizeHeightMm(DesignLayerViewModel layer) => layer.BaseHeightMm * layer.Scale;

    /// <summary>The layer's four corners in mm space, in the order NW, NE, SE, SW.</summary>
    private static Point[] LayerCorners(DesignLayerViewModel layer)
    {
        double halfWidth = SizeWidthMm(layer) / 2, halfHeight = SizeHeightMm(layer) / 2;
        double radians = layer.RotationDeg * Math.PI / 180.0;
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        (double dx, double dy)[] locals = [(-halfWidth, -halfHeight), (halfWidth, -halfHeight), (halfWidth, halfHeight), (-halfWidth, halfHeight)];
        return locals.Select(local => new Point(
            layer.TranslateXMm + local.dx * cos - local.dy * sin,
            layer.TranslateYMm + local.dx * sin + local.dy * cos)).ToArray();
    }

    private static bool PointInPolygon(Point point, Point[] polygon)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            bool crosses = (polygon[i].Y > point.Y) != (polygon[j].Y > point.Y)
                && point.X < (polygon[j].X - polygon[i].X) * (point.Y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X;
            if (crosses) inside = !inside;
        }
        return inside;
    }

    private PointCollection ScreenPoints(IEnumerable<Point> mm)
    {
        var points = new PointCollection();
        foreach (Point point in mm) points.Add(ScreenFromMm(point.X, point.Y));
        return points;
    }

    // ---- Rendering ----

    private void Render()
    {
        _root.Background = BackdropBrush;
        bool ready = ActualWidth > 0 && ActualHeight > 0;
        foreach (UIElement element in _root.Children) element.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready) return;

        double discRadius = ScreenLength(DesignViewModel.DiscRadiusMm);
        double hubRadius = ScreenLength(DesignViewModel.HubRadiusMm);
        double innerRadius = ScreenLength(_design.ContentInnerRadiusMm);
        double outerRadius = ScreenLength(Math.Min(_design.ContentOuterRadiusMm, DesignViewModel.DiscRadiusMm));
        Point center = ViewCenter;

        PlaceCircle(_disc, center, discRadius); _disc.Fill = DiscBodyBrush;
        PlaceCircle(_hub, center, hubRadius); _hub.Fill = HubBrush;
        Brush guide = GuideBrush;
        PlaceCircle(_guideDisc, center, discRadius); _guideDisc.Stroke = guide;
        PlaceCircle(_guideOuter, center, outerRadius); _guideOuter.Stroke = guide;
        PlaceCircle(_guideInner, center, innerRadius); _guideInner.Stroke = guide;
        _guideInner.Visibility = innerRadius > 0 ? Visibility.Visible : Visibility.Collapsed;
        _cross.Stroke = guide;
        _cross.Data = new GeometryGroup
        {
            Children =
            {
                new LineGeometry { StartPoint = new Point(center.X - 5, center.Y), EndPoint = new Point(center.X + 5, center.Y) },
                new LineGeometry { StartPoint = new Point(center.X, center.Y - 5), EndPoint = new Point(center.X, center.Y + 5) },
            },
        };

        RenderLayers(guide);

        _mask.Fill = MaskBrush;
        _mask.Data = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children =
            {
                new RectangleGeometry { Rect = new Rect(0, 0, ActualWidth, ActualHeight) },
                Circle(center, outerRadius),
                Circle(center, innerRadius),
            },
        };

        RenderSelection();

        _hint.Visibility = _design.HasLayers ? Visibility.Collapsed : Visibility.Visible;
        if (!_design.HasLayers)
        {
            _hint.Text = L.T("点击左侧「导入图片」开始设计");
            _hint.Foreground = guide;
            _hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(_hint, center.X - _hint.DesiredSize.Width / 2);
            Canvas.SetTop(_hint, center.Y - _hint.DesiredSize.Height / 2);
        }

        // Last, so no artwork or selection adorner can hide the guides.
        _regions.Children.Clear();
        if (_design.DataRegions is { } regions)
        {
            Brush brush = DataRegionBrush;
            foreach (DesignViewModel.DataRegionMm region in regions)
                AddAnnulus(_regions, center, region.InnerRadiusMm, region.OuterRadiusMm, brush, allowZeroInner: true);
        }
    }

    private static void PlaceCircle(Ellipse ellipse, Point center, double radius)
    {
        radius = Math.Max(0, radius);
        ellipse.Width = ellipse.Height = 2 * radius;
        Canvas.SetLeft(ellipse, center.X - radius);
        Canvas.SetTop(ellipse, center.Y - radius);
    }

    private static EllipseGeometry Circle(Point center, double radius) => new() { Center = center, RadiusX = Math.Max(0, radius), RadiusY = Math.Max(0, radius) };

    private void AddAnnulus(Canvas host, Point center, double innerMm, double outerMm, Brush brush, bool allowZeroInner)
    {
        double outer = ScreenLength(outerMm), inner = ScreenLength(innerMm);
        if (allowZeroInner ? outer <= 0 || inner < 0 : outer <= inner || inner < 0) return;
        host.Children.Add(new Path
        {
            Fill = brush,
            IsHitTestVisible = false,
            Data = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { Circle(center, outer), Circle(center, inner) } },
        });
    }

    /// <summary>Bottom-up: index 0 is the top layer, so the children are added in reverse,
    /// matching what the exporter composites and the hit test selects.</summary>
    private void RenderLayers(Brush guide)
    {
        foreach (DesignLayerViewModel gone in _visuals.Keys.Where(layer => !_design.Layers.Contains(layer)).ToList())
            _visuals.Remove(gone);
        _layers.Children.Clear();
        for (int index = _design.Layers.Count - 1; index >= 0; index--)
        {
            DesignLayerViewModel layer = _design.Layers[index];
            if (!_visuals.TryGetValue(layer, out LayerVisual? visual)) _visuals[layer] = visual = new LayerVisual();
            double widthPx = ScreenLength(SizeWidthMm(layer)), heightPx = ScreenLength(SizeHeightMm(layer));
            if (widthPx <= 0 || heightPx <= 0) continue;

            bool drawImage = layer.IsVisible && layer.HasImage && (visual.Image.Source = WpfImageBridge.ToWinUI(layer.Image)) is not null;
            if (drawImage)
            {
                Point topLeft = ScreenFromMm(layer.TranslateXMm - SizeWidthMm(layer) / 2, layer.TranslateYMm - SizeHeightMm(layer) / 2);
                visual.Image.Width = widthPx;
                visual.Image.Height = heightPx;
                Canvas.SetLeft(visual.Image, topLeft.X);
                Canvas.SetTop(visual.Image, topLeft.Y);
                visual.Transform.CenterX = widthPx / 2;
                visual.Transform.CenterY = heightPx / 2;
                visual.Transform.Rotation = layer.RotationDeg;
                visual.Image.Visibility = Visibility.Visible;
                _layers.Children.Add(visual.Image);
            }
            else
            {
                // Hidden layers stay faintly visible so they can be re-selected; a layer whose
                // file is missing keeps its rotated footprint findable in the danger colour.
                visual.Outline.Stroke = layer.IsVisible ? MissingImageBrush : guide;
                visual.Outline.Points = ScreenPoints(LayerCorners(layer));
                _layers.Children.Add(visual.Outline);
            }
        }
    }

    private void RenderSelection()
    {
        _selection.Children.Clear();
        if (_design.SelectedLayer is not { } layer) return;
        Brush selection = SelectionBrush;
        Point[] cornersMm = LayerCorners(layer);
        _selection.Children.Add(new Polygon { Stroke = selection, StrokeThickness = 1.5, Points = ScreenPoints(cornersMm) });
        foreach (Point cornerMm in cornersMm)
        {
            Point corner = ScreenFromMm(cornerMm.X, cornerMm.Y);
            var handle = new Rectangle { Width = HandleSize, Height = HandleSize, Fill = new SolidColorBrush(Colors.White), Stroke = selection, StrokeThickness = 1.5 };
            Canvas.SetLeft(handle, corner.X - HandleSize / 2);
            Canvas.SetTop(handle, corner.Y - HandleSize / 2);
            _selection.Children.Add(handle);
        }

        // Rotation handle above the (rotated) top edge midpoint.
        Point topMidMm = new((cornersMm[0].X + cornersMm[1].X) / 2, (cornersMm[0].Y + cornersMm[1].Y) / 2);
        double dx = topMidMm.X - layer.TranslateXMm, dy = topMidMm.Y - layer.TranslateYMm;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 0) { dx = 0; dy = -1; length = 1; }
        double extensionMm = RotateHandleDistance / Math.Max(0.001, ViewScale);
        Point handleTop = ScreenFromMm(topMidMm.X, topMidMm.Y);
        Point handlePoint = ScreenFromMm(topMidMm.X + dx / length * extensionMm, topMidMm.Y + dy / length * extensionMm);
        _selection.Children.Add(new Line { X1 = handleTop.X, Y1 = handleTop.Y, X2 = handlePoint.X, Y2 = handlePoint.Y, Stroke = selection, StrokeThickness = 1.5 });
        var knob = new Ellipse { Width = HandleSize, Height = HandleSize, Fill = new SolidColorBrush(Colors.White), Stroke = selection, StrokeThickness = 1.5 };
        Canvas.SetLeft(knob, handlePoint.X - HandleSize / 2);
        Canvas.SetTop(knob, handlePoint.Y - HandleSize / 2);
        _selection.Children.Add(knob);
    }

    // ---- Hit testing ----

    private static bool Near(Point a, Point b, double tolerance) => Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;

    private int? HitScaleHandle(Point mouse)
    {
        if (_design.SelectedLayer is not { } layer) return null;
        Point[] cornersMm = LayerCorners(layer);
        for (int i = 0; i < cornersMm.Length; i++)
            if (Near(mouse, ScreenFromMm(cornersMm[i].X, cornersMm[i].Y), HandleSize)) return i;
        return null;
    }

    private Point? RotateHandlePoint(DesignLayerViewModel layer)
    {
        Point[] cornersMm = LayerCorners(layer);
        double dx = (cornersMm[0].X + cornersMm[1].X) / 2 - layer.TranslateXMm;
        double dy = (cornersMm[0].Y + cornersMm[1].Y) / 2 - layer.TranslateYMm;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 0) return null;
        double extensionMm = RotateHandleDistance / Math.Max(0.001, ViewScale);
        return ScreenFromMm(layer.TranslateXMm + dx / length * (length + extensionMm), layer.TranslateYMm + dy / length * (length + extensionMm));
    }

    /// <summary>Topmost first; visible layers win over hidden ones, whose dashed outlines stay
    /// clickable so they can be re-selected.</summary>
    private DesignLayerViewModel? HitTestLayer(Point mouseMm)
    {
        DesignLayerViewModel? hidden = null;
        foreach (DesignLayerViewModel layer in _design.Layers)
        {
            if (!PointInPolygon(mouseMm, LayerCorners(layer))) continue;
            if (layer.IsVisible) return layer;
            hidden ??= layer;
        }
        return hidden;
    }

    // ---- Pointer interaction ----

    /// <summary>The wheel zooms the viewport (never the artwork) around the cursor.</summary>
    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(this);
        int delta = point.Properties.MouseWheelDelta;
        if (delta == 0) return;
        int notches = Math.Clamp(Math.Abs(delta) / 120, 1, 4);
        double factor = Math.Pow(WheelZoomStep, notches);
        ZoomAt(delta > 0 ? factor : 1.0 / factor, point.Position);
        e.Handled = true;
    }

    /// <summary>Zooms while the mm point under <paramref name="anchor"/> stays on the same pixel;
    /// at or below fit zoom the disc is centred again.</summary>
    private void ZoomAt(double factor, Point anchor)
    {
        double fit = FitScale;
        if (fit <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        Point anchorMm = MmFromScreen(anchor);
        ZoomFactor = _zoom * factor;
        _panOffset = _zoom > 1.0001
            ? ClampPan(new Point(anchor.X - ViewCenterBase.X - anchorMm.X * fit * _zoom, anchor.Y - ViewCenterBase.Y - anchorMm.Y * fit * _zoom))
            : default;
        Invalidate();
    }

    /// <summary>The disc's centre stays within the disc's on-screen radius.</summary>
    private Point ClampPan(Point pan)
    {
        double fit = FitScale;
        if (fit <= 0 || _zoom <= 1.0001) return default;
        double maxLength = fit * _zoom * DesignViewModel.DiscRadiusMm;
        double length = Math.Sqrt(pan.X * pan.X + pan.Y * pan.Y);
        return length > maxLength ? new Point(pan.X * maxLength / length, pan.Y * maxLength / length) : pan;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        Point mouse = e.GetPosition(this);
        if (_design.SelectedLayer is null && HitScaleHandle(mouse) is null && HitTestLayer(MmFromScreen(mouse)) is null)
            ResetView();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(this);
        Point mouse = point.Position;
        if (point.Properties.IsMiddleButtonPressed)
        {
            if (_zoom <= 1.0001) return;
            _isPanning = true;
            _panStartOffset = _panOffset;
            _panStartMouse = mouse;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
            CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;

        Focus(FocusState.Pointer);
        Point mouseMm = MmFromScreen(mouse);
        e.Handled = true;

        // Handles first: they only exist while something is selected.
        if (HitScaleHandle(mouse) is not null && _design.SelectedLayer is { } scaled)
        {
            _dragMode = DragMode.Scale;
            _dragStartMm = mouseMm;
            _dragStartScale = scaled.Scale;
            double dx = mouseMm.X - scaled.TranslateXMm, dy = mouseMm.Y - scaled.TranslateYMm;
            _dragStartDistanceMm = Math.Max(0.001, Math.Sqrt(dx * dx + dy * dy));
            BeginDrag(e);
            return;
        }
        if (_design.SelectedLayer is { } selected && RotateHandlePoint(selected) is { } rotatePoint && Near(mouse, rotatePoint, HandleSize + 2))
        {
            _dragMode = DragMode.Rotate;
            _dragStartRotationDeg = selected.RotationDeg;
            _dragStartMouseAngleDeg = AngleFromCenter(selected, mouseMm);
            BeginDrag(e);
            return;
        }
        if (HitTestLayer(mouseMm) is { } hit)
        {
            _design.SelectedLayer = hit;
            _dragMode = DragMode.Move;
            _dragStartMm = mouseMm;
            _dragStartTranslateX = hit.TranslateXMm;
            _dragStartTranslateY = hit.TranslateYMm;
            BeginDrag(e);
            return;
        }
        _design.SelectedLayer = null;
    }

    private void BeginDrag(PointerRoutedEventArgs e)
    {
        _isDragging = true;
        CapturePointer(e.Pointer);
    }

    private static double AngleFromCenter(DesignLayerViewModel layer, Point mouseMm)
        => Math.Atan2(mouseMm.Y - layer.TranslateYMm, mouseMm.X - layer.TranslateXMm) * 180.0 / Math.PI;

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        Point mouse = e.GetCurrentPoint(this).Position;
        if (_isPanning)
        {
            _panOffset = ClampPan(new Point(_panStartOffset.X + mouse.X - _panStartMouse.X, _panStartOffset.Y + mouse.Y - _panStartMouse.Y));
            Invalidate();
            return;
        }
        if (!_isDragging || _design.SelectedLayer is not { } layer)
        {
            ProtectedCursor = CursorAt(mouse);
            return;
        }

        Point mouseMm = MmFromScreen(mouse);
        switch (_dragMode)
        {
            case DragMode.Move:
                layer.TranslateXMm = _dragStartTranslateX + (mouseMm.X - _dragStartMm.X);
                layer.TranslateYMm = _dragStartTranslateY + (mouseMm.Y - _dragStartMm.Y);
                break;
            case DragMode.Scale:
            {
                double dx = mouseMm.X - layer.TranslateXMm, dy = mouseMm.Y - layer.TranslateYMm;
                layer.Scale = Math.Max(MinScale, _dragStartScale * Math.Sqrt(dx * dx + dy * dy) / _dragStartDistanceMm);
                break;
            }
            case DragMode.Rotate:
            {
                double delta = AngleFromCenter(layer, mouseMm) - _dragStartMouseAngleDeg;
                while (delta <= -180) delta += 360;
                while (delta > 180) delta -= 360;
                double angle = _dragStartRotationDeg + delta;
                if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                {
                    // Snap to the nearest right angle; 360 reads back as 0.
                    angle = Math.Round(angle / 90.0) * 90.0;
                    if (angle == 360) angle = 0;
                }
                layer.RotationDeg = Math.Round(angle, 1);
                break;
            }
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isPanning && e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonReleased)
        {
            _isPanning = false;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
            ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            return;
        }
        if (_isDragging)
        {
            _isDragging = false;
            _dragMode = DragMode.None;
            ReleasePointerCapture(e.Pointer);
        }
    }

    /// <summary>Diagonal resize arrows on the corner handles (following the rotation), a hand
    /// on the rotation handle, the move cross over a layer.</summary>
    private InputCursor CursorAt(Point mouse)
    {
        InputSystemCursorShape shape = InputSystemCursorShape.Arrow;
        if (HitScaleHandle(mouse) is { } corner && _design.SelectedLayer is { } scaled)
        {
            double angle = (corner % 2 == 0 ? 135 : 45) - scaled.RotationDeg;
            angle = ((angle % 180) + 180) % 180;
            shape = angle < 22.5 || angle >= 157.5 ? InputSystemCursorShape.SizeWestEast
                : angle < 67.5 ? InputSystemCursorShape.SizeNortheastSouthwest
                : angle < 112.5 ? InputSystemCursorShape.SizeNorthSouth
                : InputSystemCursorShape.SizeNorthwestSoutheast;
        }
        else if (_design.SelectedLayer is { } selected && RotateHandlePoint(selected) is { } rotate && Near(mouse, rotate, HandleSize + 2))
            shape = InputSystemCursorShape.Hand;
        else if (HitTestLayer(MmFromScreen(mouse)) is not null)
            shape = InputSystemCursorShape.SizeAll;
        return InputSystemCursor.Create(shape);
    }
}

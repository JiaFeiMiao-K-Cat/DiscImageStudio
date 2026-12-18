using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using DiscImageStudio.Controls;
using DiscImageStudio.Core.Calibration;
using DiscImageStudio.Localization;
using DiscImageStudio.ViewModels;
using DiscImageStudio.WinUI.Pages.Design;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI.Core;
using WinPoint = Windows.Foundation.Point;
using WpfBitmap = System.Windows.Media.Imaging.BitmapSource;
using WpfICommand = System.Windows.Input.ICommand;

namespace DiscImageStudio.WinUI.Pages.Calibration;

/// <summary>WinUI port of the WPF CalibrationPhotoCanvas on the same CalibrationViewModel.
/// Photo boundaries use source pixels; corrected-photo traces use disc-centred millimetres,
/// Y down. Coordinates, hit tests, gestures and the commands they raise follow the WPF
/// control line by line; only the drawing goes through XAML shapes instead of OnRender.</summary>
internal sealed class CalibrationCanvas : UserControl
{
    private const double ArcHalfAngle = Math.PI / 6;

    private readonly CalibrationViewModel _vm;
    private readonly Canvas _root = new();
    private readonly Image _photo = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private bool _renderQueued;
    private bool _attached;
    private object? _viewKey;
    private object? _modeKey;
    private int _lastArm;
    private object? _lastTracePoints;
    private WpfBitmap? _shownBitmap;

    private double _zoom = 1;
    private P _pan;
    private bool _panning;
    private P _panStart;
    private P _panBefore;
    private CalibrationPhotoBoundaryPoint? _boundaryDrag;
    private CalibrationTracePoint? _traceDrag;
    private CalibrationRingArc? _ringDrag;
    private double _ringDragRadius;
    private int? _selectedRing;
    private P _dragStart;
    private P _dragOriginal;
    private P _dragPosition;
    private bool _hasMoved;
    private (int Arm, int Index)? _selectedTrace;
    private (int Arm, int Index)? _traceContinuation;
    private (int Arm, int Index)? _traceLastExtension;
    private P? _traceHover;
    private (CalibrationPhotoBoundaryKind Boundary, int Index)? _selectedBoundary;
    private double _ringAngleDegrees;

    internal CalibrationCanvas(CalibrationViewModel vm)
    {
        _vm = vm;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Content = _root;
        _root.Children.Add(_photo);
        _root.Children.Add(_overlay);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Cross);
        SizeChanged += (_, _) =>
        {
            _root.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, ActualWidth, ActualHeight) };
            Invalidate();
        };
        ActualThemeChanged += (_, _) => Invalidate();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerExited += (_, _) => { _traceHover = null; Invalidate(); };
        PointerCaptureLost += (_, _) =>
        {
            _panning = false;
            if (Dragging) CompleteDrag(false);
        };
        PointerWheelChanged += OnPointerWheelChanged;
        KeyDown += OnKeyDown;
        _viewKey = ViewKey();
        _modeKey = ModeKey();
        _lastArm = vm.SelectedTraceArm;
        _lastTracePoints = vm.TracePoints;
        _selectionDescription = DefaultSelectionDescription();
    }

    // ---- Public surface (toolbar, footer, smoke) ----

    internal string ViewDescription { get; private set; } = "100%";

    private string _selectionDescription;

    internal string SelectionDescription => _selectionDescription;

    /// <summary>Raised when the zoom label or the selection sentence changes.</summary>
    internal event Action? DescriptionsChanged;

    internal double RingAngleDegrees
    {
        get => _ringAngleDegrees;
        set { _ringAngleDegrees = value; Invalidate(); }
    }

    /// <summary>Drawn overlay elements (smoke check).</summary>
    internal int OverlayCount => _overlay.Children.Count;

    internal bool HasPhotoBitmap => _photo.Source is not null;

    // ---- View-model inputs (the WPF control's dependency properties) ----

    private WpfBitmap? Image => _vm.IsTraceStep || _vm.PreviewRectification ? _vm.RectifiedPhoto : _vm.PhotoImage;
    private WpfBitmap? FallbackImage => _vm.TargetImage;
    private bool IsPhotoStep => _vm.IsPhotoStep;
    private bool IsRectificationPreview => _vm.PreviewRectification;
    private bool IsTargetPreview => _vm.ShowTargetPreview;
    private double CanvasRadiusMm => _vm.PhotoCanvasRadiusMm;
    private double TargetCanvasRadiusMm => _vm.CanvasOuterRadiusMm;
    private IEnumerable<CalibrationPhotoBoundaryPoint>? BoundaryPoints => _vm.PhotoBoundaryPoints;
    private IReadOnlyList<System.Windows.Point[]>? BoundaryContours => _vm.PhotoBoundaryContours;
    private IEnumerable<CalibrationTracePoint>? TracePoints => _vm.TracePoints;
    private IReadOnlyList<System.Windows.Point[]>? PredictionContours => _vm.CrossPredictionContours;
    private IReadOnlyList<int>? OutlierTracePointIndices => _vm.OutlierTracePointIndices;
    private bool IsBoundarySegmentMode => _vm.HasBoundarySegments;
    private bool IsCoarseMode => _vm.IsCoarseMode;
    private bool HasRadialArcTarget => _vm.HasRadialArcTarget;
    private bool HasWideBandTarget => _vm.HasWideBandTarget;
    private bool IsBandRayMode => _vm.IsBandRayMode;
    private double? BandRayAngleDegrees => _vm.BandRayAngleDegrees;
    private IReadOnlyList<CalibrationPoint>? ArcLengthPoints => _vm.ArcLengthPoints;
    private bool HasClockTarget => _vm.HasClockTarget;
    private IReadOnlyList<double>? ClockReadAngles => _vm.ClockReadAngles;
    private double? PreferredClockAngle => _vm.PreferredClockAngle;
    private IEnumerable<CalibrationRingArc>? RingArcs => _vm.RingArcs;
    private bool ThreePointMode => _vm.ThreePointMode;
    private int SelectedRingIndex => _vm.SelectedRingIndex;
    private IReadOnlyList<CalibrationPoint>? RingPointMarkers => _vm.RingPointMarkers;
    private double PhysicalRadiusMm => _vm.SelectedPhysicalDiscSize?.OuterRadiusMm ?? 60.0;
    private bool ShowPrediction => _vm.ShowPrediction;
    private int SelectedTraceArm => _vm.SelectedTraceArm;
    private WpfICommand? BoundaryEditedCommand => _vm.BoundaryEditedCommand;
    private WpfICommand? TraceEditedCommand => _vm.TraceEditedCommand;
    private WpfICommand? BandRayPointCommand => _vm.BandRayPointCommand;
    private WpfICommand? ArcLengthPointCommand => _vm.ArcLengthPointCommand;
    private WpfICommand? UndoArcLengthPointCommand => _vm.UndoArcLengthPointCommand;
    private WpfICommand? PreferClockAngleCommand => _vm.PreferClockAngleCommand;
    private WpfICommand? RingPointCommand => _vm.RingPointCommand;
    private WpfICommand? UndoRingPointCommand => _vm.UndoRingPointCommand;
    private WpfICommand? RingEditedCommand => _vm.RingEditedCommand;

    private bool ShowingTarget => IsTargetPreview || Image is null;
    private bool ShowingRawPhoto => !ShowingTarget && IsPhotoStep && !IsRectificationPreview;
    private bool ShowingEditablePhoto => !ShowingTarget && !IsPhotoStep && !IsRectificationPreview;
    private bool CanEditTrace => ShowingEditablePhoto && !IsCoarseMode && !HasClockTarget && !HasRadialArcTarget && !HasWideBandTarget;
    private bool CanEditRings => ShowingEditablePhoto && IsCoarseMode && !HasClockTarget && !HasRadialArcTarget && !CanMarkBandRay;
    private bool CanMarkBandRay => ShowingEditablePhoto && IsCoarseMode && HasWideBandTarget && IsBandRayMode;
    private bool ShowingClockPhoto => ShowingEditablePhoto && IsCoarseMode && HasClockTarget;
    private bool CanMarkArcLength => ShowingEditablePhoto && IsCoarseMode && HasRadialArcTarget;
    private bool Dragging => _boundaryDrag is not null || _traceDrag is not null || _ringDrag is not null;

    // ---- View-model change tracking (the WPF property-changed callbacks) ----

    private object ViewKey() => (Image, IsPhotoStep, IsRectificationPreview, IsTargetPreview, CanvasRadiusMm);

    private object ModeKey() => (IsCoarseMode, ThreePointMode, HasClockTarget, HasRadialArcTarget, HasWideBandTarget, IsBandRayMode, IsBoundarySegmentMode);

    private void Attach()
    {
        if (_attached) return;
        _attached = true;
        _vm.PropertyChanged += OnViewModelChanged;
        Sync();
        Invalidate();
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _vm.PropertyChanged -= OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess) Sync();
        else DispatcherQueue.TryEnqueue(Sync);
    }

    private void Sync()
    {
        object view = ViewKey(), mode = ModeKey();
        if (!Equals(view, _viewKey))
        {
            _viewKey = view;
            _modeKey = mode;
            OnViewportChanged(resetView: true);
        }
        else if (!Equals(mode, _modeKey))
        {
            // Ring and cross measurements share the same rectified millimetre coordinates.
            _modeKey = mode;
            OnViewportChanged(resetView: false);
        }
        if (SelectedTraceArm != _lastArm)
        {
            _lastArm = SelectedTraceArm;
            if (_selectedTrace?.Arm != SelectedTraceArm) _selectedTrace = null;
            _traceContinuation = null;
            _traceLastExtension = null;
            if (CanEditTrace) UpdateTraceDescription();
        }
        if (!ReferenceEquals(_lastTracePoints, _vm.TracePoints))
        {
            _lastTracePoints = _vm.TracePoints;
            ValidateTraceSelection();
            UpdateTraceDescription();
        }
        Invalidate();
    }

    private void OnViewportChanged(bool resetView)
    {
        CompleteDrag(false);
        _selectedTrace = null;
        _traceContinuation = null;
        _traceLastExtension = null;
        _traceHover = null;
        _selectedBoundary = null;
        _selectedRing = null;
        if (resetView) ResetView();
        SetSelection(DefaultSelectionDescription());
    }

    private void SetSelection(string text)
    {
        if (text == _selectionDescription) return;
        _selectionDescription = text;
        DescriptionsChanged?.Invoke();
    }

    private void SetView(string text)
    {
        if (text == ViewDescription) return;
        ViewDescription = text;
        DescriptionsChanged?.Invoke();
    }

    private string DefaultSelectionDescription() => IsPhotoStep
        ? L.T("滚轮缩放，右键平移；拖动控制点贴合边缘。")
        : HasRadialArcTarget ? L.T(IsCoarseMode ? "Arc.CanvasHint" : "Arc.FineHint")
        : HasClockTarget ? L.T(IsCoarseMode ? "Clock.DirectionHint" : "Clock.FineHint")
        : HasWideBandTarget ? L.T(!IsCoarseMode ? "WideBands.FineHint" : IsBandRayMode
            ? "BandEdges.RayHint" : ThreePointMode ? "BandEdges.PointHint" : "BandEdges.DragHint")
        : IsCoarseMode ? L.T(ThreePointMode ? "Xaml.CoarseRingPointStatus" : "Xaml.CoarseRingStatusHint")
        : IsBoundarySegmentMode ? L.Format("HalfDisc.CanvasHint", SelectedTraceArm + 1)
        : L.T("滚轮缩放，右键平移；点击添加点，拖动已有点修正位置。");

    // ---- View transform ----

    private (double X, double Y, double W, double H) WorldBounds
    {
        get
        {
            // Source coordinates address pixel centres, matching the rectifier's sampling convention.
            if (ShowingRawPhoto && Image is { } photo) return (-.5, -.5, photo.PixelWidth, photo.PixelHeight);
            double radius = ShowingTarget ? TargetCanvasRadiusMm : CanvasRadiusMm;
            radius = double.IsFinite(radius) && radius > 0 ? radius : 63;
            return (-radius, -radius, radius * 2, radius * 2);
        }
    }

    private static bool Contains((double X, double Y, double W, double H) r, P p)
        => p.X >= r.X && p.X <= r.X + r.W && p.Y >= r.Y && p.Y <= r.Y + r.H;

    private double ViewScale
    {
        get
        {
            var b = WorldBounds;
            return Math.Max(.0001, Math.Min(ActualWidth / b.W, ActualHeight / b.H) * .92 * _zoom);
        }
    }

    private P WorldToView(P point)
    {
        var b = WorldBounds;
        double s = ViewScale;
        return new P((point.X - b.X - b.W / 2) * s + ActualWidth / 2 + _pan.X, (point.Y - b.Y - b.H / 2) * s + ActualHeight / 2 + _pan.Y);
    }

    private P ViewToWorld(P point)
    {
        var b = WorldBounds;
        double s = ViewScale;
        return new P((point.X - ActualWidth / 2 - _pan.X) / s + b.X + b.W / 2, (point.Y - ActualHeight / 2 - _pan.Y) / s + b.Y + b.H / 2);
    }

    internal void ResetView()
    {
        _zoom = 1;
        _pan = default;
        SetView("100%");
        Invalidate();
    }

    internal void ZoomBy(double factor) => ZoomAt(factor, new P(ActualWidth / 2, ActualHeight / 2));

    private void ZoomAt(double factor, P screen)
    {
        if (!double.IsFinite(factor) || factor <= 0 || Dragging) return;
        var anchor = ViewToWorld(screen);
        _zoom = Math.Clamp(_zoom * factor, .5, 30);
        _pan += screen - WorldToView(anchor);
        SetView($"{_zoom * 100:0}%");
        Invalidate();
    }

    // ---- Editing (the WPF control's public gestures) ----

    private bool BeginDragAt(P screen)
    {
        if (Dragging) return false;
        if (ShowingRawPhoto)
        {
            var point = BoundaryPoints?.OrderBy(p => (WorldToView(new P(p.X, p.Y)) - screen).LengthSquared)
                .FirstOrDefault(p => (WorldToView(new P(p.X, p.Y)) - screen).Length <= 11);
            if (point is null) return false;
            _boundaryDrag = point;
            _selectedBoundary = (point.Boundary, point.Index);
            _dragOriginal = new P(point.X, point.Y);
            SetSelection(BoundaryDragHint(point.Boundary));
        }
        else if (CanEditTrace)
        {
            var point = TracePoints?.OrderBy(p => (WorldToView(Position(p)) - screen).LengthSquared)
                .ThenBy(p => p.Arm == SelectedTraceArm ? 0 : 1)
                .FirstOrDefault(p => (WorldToView(Position(p)) - screen).Length <= 10);
            if (point is null) return false;
            _traceDrag = point;
            _selectedTrace = (point.Arm, point.Index);
            if (_vm.SelectedTraceArm != point.Arm) _vm.SelectedTraceArm = point.Arm;
            _dragOriginal = Position(point);
            UpdateTraceDescription();
        }
        else if (CanEditRings && !ThreePointMode)
        {
            var ring = HitRing(screen);
            if (ring is null || RingEditedCommand?.CanExecute(new CalibrationRingEdit(ring.RingIndex, ring.RadiusMm)) != true) return false;
            _ringDrag = ring;
            _ringDragRadius = ring.RadiusMm;
            _selectedRing = ring.RingIndex;
            UpdateRingDescription(ring.RingIndex, ring.RadiusMm);
        }
        else return false;
        _dragStart = ViewToWorld(screen);
        _dragPosition = _dragOriginal;
        _hasMoved = false;
        Invalidate();
        return true;
    }

    private static string BoundaryDragHint(CalibrationPhotoBoundaryKind kind) => kind == CalibrationPhotoBoundaryKind.OuterEdge
        ? L.T("拖到盘片实体外缘；不要沿刻录区边界。") : L.T("拖到实体内缘；不要沿透明塑料环。");

    private void DragTo(P screen)
    {
        if (!Dragging) return;
        if (_ringDrag is { } ring)
        {
            // Keep the centre fixed and preserve the radial grab offset when the click
            // lands a few screen pixels away from the stroke or on its number badge.
            double delta = ViewToWorld(screen).Length - _dragStart.Length;
            _ringDragRadius = Math.Clamp(ring.RadiusMm + delta, 7.5, PhysicalRadiusMm);
            UpdateRingDescription(ring.RingIndex, _ringDragRadius);
            Invalidate();
            return;
        }
        _dragPosition = _dragOriginal + (ViewToWorld(screen) - _dragStart);
        var b = ShowingRawPhoto && Image is { } photo
            ? (X: 0.0, Y: 0.0, W: photo.PixelWidth - 1.0, H: photo.PixelHeight - 1.0) : WorldBounds;
        _dragPosition = new P(Math.Clamp(_dragPosition.X, b.X, b.X + b.W), Math.Clamp(_dragPosition.Y, b.Y, b.Y + b.H));
        _hasMoved |= IsBoundarySegmentMode && _traceDrag is not null
            ? (WorldToView(_dragPosition) - WorldToView(_dragOriginal)).Length > 2
            : (_dragPosition - _dragOriginal).Length > 1e-8;
        Invalidate();
    }

    private void CompleteDrag(bool commit = true)
    {
        var boundary = _boundaryDrag;
        var trace = _traceDrag;
        var ring = _ringDrag;
        var position = _dragPosition;
        bool changed = _hasMoved && commit;
        _boundaryDrag = null;
        _traceDrag = null;
        _ringDrag = null;
        _hasMoved = false;
        if (changed && boundary is not null)
            Execute(BoundaryEditedCommand, new CalibrationBoundaryEdit(boundary.Boundary, boundary.Index, position.X, position.Y));
        if (changed && trace is not null)
        {
            Execute(TraceEditedCommand, new CalibrationTraceEdit(trace.Arm, trace.Index, position.X, position.Y));
            if (IsBoundarySegmentMode)
            {
                _selectedTrace = (trace.Arm, trace.Index);
                ValidateTraceSelection();
                UpdateTraceDescription();
            }
            else SelectTraceNear(trace.Arm, position);
        }
        else if (commit && trace is not null && IsBoundarySegmentMode && IsTraceEndpoint(trace.Arm, trace.Index))
        {
            _traceContinuation = (trace.Arm, trace.Index);
            UpdateTraceDescription();
        }
        if (ring is not null)
        {
            // A click is an explicit confirmation for a guide that already lines up.
            if (commit && (!ring.IsConfirmed || ring.RadiusMm != _ringDragRadius))
                Execute(RingEditedCommand, new CalibrationRingEdit(ring.RingIndex, _ringDragRadius));
            UpdateRingDescription(ring.RingIndex, commit ? _ringDragRadius : ring.RadiusMm);
        }
        if (PointerCaptures?.Count > 0) ReleasePointerCaptures();
        Invalidate();
    }

    private bool AddTraceAt(P screen)
    {
        if (!CanEditTrace || Dragging) return false;
        var point = ViewToWorld(screen);
        if (!Contains(WorldBounds, point) || SelectedTraceArm < 0 || (!IsBoundarySegmentMode && SelectedTraceArm > 3)) return false;
        TraceInsertion insertion = FindTraceInsertion(screen);
        bool continueFixedEnd = IsBoundarySegmentMode && _traceContinuation is not null;
        var previousIds = IsBoundarySegmentMode ? (TracePoints ?? []).Select(p => p.Index).ToHashSet() : null;
        var edit = new CalibrationTraceEdit(SelectedTraceArm, -1, point.X, point.Y,
            InsertBeforeIndex: IsBoundarySegmentMode ? insertion.BeforeIndex : null);
        if (TraceEditedCommand?.CanExecute(edit) != true) return false;
        TraceEditedCommand.Execute(edit);
        if (IsBoundarySegmentMode)
        {
            var added = TracePoints?.FirstOrDefault(p => p.Arm == SelectedTraceArm && !previousIds!.Contains(p.Index));
            if (added is null) return false;
            _selectedTrace = (added.Arm, added.Index);
            _traceLastExtension = IsTraceEndpoint(added.Arm, added.Index) ? _selectedTrace : null;
            if (continueFixedEnd && IsTraceEndpoint(added.Arm, added.Index)) _traceContinuation = _selectedTrace;
            UpdateTraceDescription();
        }
        else SelectTraceNear(SelectedTraceArm, point);
        Invalidate();
        return true;
    }

    private readonly record struct TraceInsertion(int? BeforeIndex, CalibrationTracePoint? Previous, CalibrationTracePoint? Next);

    private TraceInsertion FindTraceInsertion(P screen)
    {
        if (!IsBoundarySegmentMode) return default;
        var points = (TracePoints ?? []).Where(p => p.Arm == SelectedTraceArm).ToArray();
        if (points.Length == 0) return default;
        ValidateTraceSelection();
        if (_traceContinuation == (SelectedTraceArm, points[0].Index)) return new(points[0].Index, null, points[0]);
        if (_traceContinuation == (SelectedTraceArm, points[^1].Index)) return new(null, points[^1], null);
        if (points.Length == 1) return new(null, points[0], null);
        // Insertion is a deliberate click near a displayed edge, measured in screen
        // pixels so zooming cannot silently change the gesture into a global reorder.
        double closest = 7 * 7;
        int insertion = -1;
        for (int i = 1; i < points.Length; i++)
        {
            P a = WorldToView(Position(points[i - 1])), b = WorldToView(Position(points[i]));
            P edge = b - a;
            double t = P.Dot(screen - a, edge) / Math.Max(1e-20, edge.LengthSquared);
            // Leave endpoint handles to their normal select/drag action.
            if (t <= 0 || t >= 1 || (screen - a).Length <= 10 || (screen - b).Length <= 10) continue;
            double distance = (screen - (a + edge * t)).LengthSquared;
            if (distance <= closest) { closest = distance; insertion = i; }
        }
        if (insertion >= 0) return new(points[insertion].Index, points[insertion - 1], points[insertion]);
        P first = WorldToView(Position(points[0])), last = WorldToView(Position(points[^1]));
        P fromFirst = screen - first, fromLast = screen - last;
        static double Alignment(P outward, P next) => P.Dot(outward, next) / Math.Max(1e-20, outward.Length * next.Length);
        double firstAlignment = Alignment(first - WorldToView(Position(points[1])), fromFirst);
        double lastAlignment = Alignment(last - WorldToView(Position(points[^2])), fromLast);
        // A nearby parallel side of a U is not normally the intended continuation.
        // Prefer extending the existing direction, but allow starting the other side
        // of a tip when both choices turn sharply.
        bool bothTurn = firstAlignment < .2 && lastAlignment < .2;
        double firstCost = fromFirst.Length / (bothTurn ? 1 : Math.Max(.15, firstAlignment));
        double lastCost = fromLast.Length / (bothTurn ? 1 : Math.Max(.15, lastAlignment));
        // Keep tracing the current side until the other end is a clearly better choice.
        if (Math.Abs(firstCost - lastCost) <= Math.Max(1, .15 * Math.Min(firstCost, lastCost)))
        {
            if (_traceLastExtension == (SelectedTraceArm, points[0].Index)) return new(points[0].Index, null, points[0]);
            if (_traceLastExtension == (SelectedTraceArm, points[^1].Index)) return new(null, points[^1], null);
        }
        return firstCost < lastCost ? new(points[0].Index, null, points[0]) : new(null, points[^1], null);
    }

    private bool IsTraceEndpoint(int arm, int index)
    {
        var points = (TracePoints ?? []).Where(p => p.Arm == arm).ToArray();
        return points.Length > 0 && (points[0].Index == index || points[^1].Index == index);
    }

    private void ValidateTraceSelection()
    {
        if (_selectedTrace is { } selected && !(TracePoints ?? []).Any(p => p.Arm == selected.Arm && p.Index == selected.Index))
            _selectedTrace = null;
        if (_traceContinuation is { } endpoint && (endpoint.Arm != SelectedTraceArm || !IsTraceEndpoint(endpoint.Arm, endpoint.Index)))
            _traceContinuation = null;
        if (_traceLastExtension is { } last && (last.Arm != SelectedTraceArm || !IsTraceEndpoint(last.Arm, last.Index)))
            _traceLastExtension = null;
    }

    private void ClearTraceContinuation()
    {
        _traceContinuation = null;
        UpdateTraceDescription();
        Invalidate();
    }

    internal void RemoveSelectedTracePoint()
    {
        if (!CanEditTrace || Dragging || _selectedTrace is not { } selected) return;
        var point = TracePoints?.FirstOrDefault(p => p.Arm == selected.Arm && p.Index == selected.Index);
        if (point is null) return;
        var edit = new CalibrationTraceEdit(point.Arm, point.Index, point.XMm, point.YMm, true);
        if (TraceEditedCommand?.CanExecute(edit) != true) return;
        TraceEditedCommand.Execute(edit);
        _selectedTrace = null;
        ValidateTraceSelection();
        SetSelection(L.T("已删除此点；点击照片继续描当前曲线。"));
        Invalidate();
    }

    internal void RemoveSelectedRing()
    {
        if (!CanEditRings || ThreePointMode || Dragging || _selectedRing is not { } index) return;
        var edit = new CalibrationRingEdit(index, null);
        if (RingEditedCommand?.CanExecute(edit) != true) return;
        RingEditedCommand.Execute(edit);
        _selectedRing = null;
        SetSelection(L.T(HasWideBandTarget ? "BandEdges.DragHint" : "Xaml.CoarseRingStatusHint"));
        Invalidate();
    }

    private bool AddRingPointAt(P screen)
    {
        if ((!CanMarkBandRay && !(CanEditRings && ThreePointMode)) || Dragging || SelectedRingIndex < 0) return false;
        var world = ViewToWorld(screen);
        double radius = world.Length;
        if (!double.IsFinite(radius) || radius < 7.5 || radius > PhysicalRadiusMm) return false;
        var point = new CalibrationPoint(world.X, world.Y);
        var command = CanMarkBandRay ? BandRayPointCommand : RingPointCommand;
        if (command?.CanExecute(point) != true) return false;
        command.Execute(point);
        return true;
    }

    /// <summary>Mark an end or an intermediate point on the selected short arc.</summary>
    private bool AddArcLengthPointAt(P screen)
    {
        if (!CanMarkArcLength || Dragging) return false;
        var world = ViewToWorld(screen);
        double radius = world.Length;
        if (!double.IsFinite(radius) || radius < 7.5 || radius > PhysicalRadiusMm) return false;
        var point = new CalibrationPoint(world.X, world.Y);
        if (ArcLengthPointCommand?.CanExecute(point) != true) return false;
        ArcLengthPointCommand.Execute(point);
        return true;
    }

    private double RingAngle => RingAngleDegrees * Math.PI / 180;

    private P OnRing(double radius, double angle) => WorldToView(new P(radius * Math.Cos(angle), radius * Math.Sin(angle)));

    private P RingBadge(CalibrationRingArc arc, double radius) => OnRing(radius, RingAngle + (arc.RingIndex % 2 == 0 ? .22 : -.22));

    private CalibrationRingArc? HitRing(P screen)
    {
        if (RingArcs is not { } arcs) return null;
        var badge = arcs.MinBy(arc => (RingBadge(arc, arc.RadiusMm) - screen).LengthSquared);
        if (badge is not null && (RingBadge(badge, badge.RadiusMm) - screen).Length <= 8) return badge;
        P world = ViewToWorld(screen);
        double angle = Math.Atan2(world.Y, world.X);
        if (Math.Abs(Math.IEEERemainder(angle - RingAngle, Math.PI)) > ArcHalfAngle) return null;
        var closest = arcs.MinBy(arc => (OnRing(arc.RadiusMm, angle) - screen).LengthSquared);
        return closest is not null && (OnRing(closest.RadiusMm, angle) - screen).Length <= 8 ? closest : null;
    }

    private void UpdateRingDescription(int index, double radius) =>
        SetSelection(HasWideBandTarget
            ? L.Format("BandEdges.Selected", CalibrationRingArc.WideEdgeLabel(index), radius)
            : L.Format("Xaml.CoarseRingSelected", index + 1, radius));

    private void SelectTraceNear(int arm, P position)
    {
        var point = TracePoints?.Where(p => p.Arm == arm).MinBy(p => (Position(p) - position).LengthSquared);
        _selectedTrace = point is null || (Position(point) - position).Length > 1e-6 ? null : (point.Arm, point.Index);
        UpdateTraceDescription();
    }

    private void UpdateTraceDescription() => SetSelection(
        IsBoundarySegmentMode ? L.Format(_traceContinuation is not null ? "HalfDisc.EndpointFixed" : "HalfDisc.CanvasHint", SelectedTraceArm + 1)
            : _selectedTrace is { } point ? L.F($"已选曲线上的点 {point.Index + 1} · 直接拖动修正，Delete 删除")
            : L.T("点击照片上同一条可见曲线，由内向外连续描点。"));

    private P BoundaryDisplayPosition(CalibrationPhotoBoundaryPoint point)
        => _boundaryDrag?.Boundary == point.Boundary && _boundaryDrag.Index == point.Index ? _dragPosition : new(point.X, point.Y);

    private P TraceDisplayPosition(CalibrationTracePoint point)
        => _traceDrag?.Arm == point.Arm && _traceDrag.Index == point.Index ? _dragPosition : Position(point);

    private static P Position(CalibrationTracePoint point) => new(point.XMm, point.YMm);

    private static void Execute(WpfICommand? command, object edit) { if (command?.CanExecute(edit) == true) command.Execute(edit); }

    // ---- Pointer and keyboard ----

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        var point = e.GetCurrentPoint(this);
        var position = new P(point.Position.X, point.Position.Y);
        PointerUpdateKind kind = point.Properties.PointerUpdateKind;
        bool space = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Space).HasFlag(CoreVirtualKeyStates.Down);
        if (kind is PointerUpdateKind.RightButtonPressed or PointerUpdateKind.MiddleButtonPressed
            || kind == PointerUpdateKind.LeftButtonPressed && space)
        {
            _panning = true;
            _panStart = position;
            _panBefore = _pan;
            CapturePointer(e.Pointer);
            e.Handled = true;
        }
        else if (kind == PointerUpdateKind.LeftButtonPressed)
        {
            if (CanMarkArcLength) AddArcLengthPointAt(position);
            else if (ShowingClockPhoto)
            {
                P world = ViewToWorld(position);
                double radius = world.Length;
                if (radius >= 7.5 && radius <= PhysicalRadiusMm)
                    Execute(PreferClockAngleCommand, (double?)((Math.Atan2(world.Y, world.X) * 180 / Math.PI + 360) % 360));
            }
            else if (CanMarkBandRay || CanEditRings && ThreePointMode) AddRingPointAt(position);
            else if (BeginDragAt(position)) CapturePointer(e.Pointer);
            else AddTraceAt(position);
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var raw = e.GetCurrentPoint(this).Position;
        var position = new P(raw.X, raw.Y);
        _traceHover = position;
        if (_panning) { _pan = _panBefore + (position - _panStart); Invalidate(); }
        else if (Dragging) DragTo(position);
        else if (IsBoundarySegmentMode && CanEditTrace) Invalidate();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_panning) { _panning = false; ReleasePointerCaptures(); }
        else if (Dragging) CompleteDrag();
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        int delta = point.Properties.MouseWheelDelta;
        if (delta == 0) return;
        ZoomAt(delta > 0 ? 1.2 : 1 / 1.2, new P(point.Position.X, point.Position.Y));
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        VirtualKey key = e.Key;
        if (CanMarkArcLength && key is VirtualKey.Back or VirtualKey.Delete)
        {
            if (UndoArcLengthPointCommand?.CanExecute(null) == true) UndoArcLengthPointCommand.Execute(null);
            e.Handled = true;
        }
        else if (CanEditRings && ThreePointMode && key is VirtualKey.Back or VirtualKey.Delete)
        {
            if (UndoRingPointCommand?.CanExecute(null) == true) UndoRingPointCommand.Execute(null);
            e.Handled = true;
        }
        else if (key == VirtualKey.Delete)
        {
            if (CanEditRings) RemoveSelectedRing(); else RemoveSelectedTracePoint();
            e.Handled = true;
        }
        if (key == VirtualKey.Escape) { CompleteDrag(false); ClearTraceContinuation(); e.Handled = true; }
    }

    // ---- Drawing ----

    /// <summary>Coalesces repaint requests into one pass per frame.</summary>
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

    private bool Dark => ActualTheme != ElementTheme.Light;

    private Brush Solid(uint dark, uint light)
    {
        uint argb = Dark ? dark : light;
        return new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
    }

    // Tokens.xaml (dark) and Palette.Light.xaml (light).
    private Brush PhotoBackdrop => Solid(0xFF13151A, 0xFFD9DADE);
    private Brush Caption => Solid(0xDC13151A, 0xE6FFFFFF);
    private Brush Edge => Solid(0xFF74C0FF, 0xFF0B66D0);
    private Brush HubOutline => Solid(0xFFF5A524, 0xFFB45309);
    private Brush Trace => Solid(0xFF22D3EE, 0xFF0891B2);
    private Brush Prediction => Solid(0xFFFFA94D, 0xFFC2410C);
    private Brush Outlier => Solid(0xFFC42B48, 0xFFD61F4E);
    private Brush Handle => Solid(0xFFD4D4D8, 0xFF3F3F46);
    private Brush Outline => Solid(0xFF000000, 0xFF000000);

    private static readonly double[] Dot = [1, 2];
    private static readonly double[] Dash = [2, 2];

    private void Render()
    {
        _overlay.Children.Clear();
        _root.Background = PhotoBackdrop;
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var bitmap = ShowingTarget ? FallbackImage : Image;
        var bounds = WorldBounds;
        P topLeft = WorldToView(new P(bounds.X, bounds.Y)), bottomRight = WorldToView(new P(bounds.X + bounds.W, bounds.Y + bounds.H));
        if (!ReferenceEquals(bitmap, _shownBitmap))
        {
            _shownBitmap = bitmap;
            _photo.Source = WpfImageBridge.ToWinUI(bitmap);
        }
        if (bitmap is not null && _photo.Source is not null)
        {
            _photo.Visibility = Visibility.Visible;
            Canvas.SetLeft(_photo, topLeft.X);
            Canvas.SetTop(_photo, topLeft.Y);
            _photo.Width = Math.Max(0, bottomRight.X - topLeft.X);
            _photo.Height = Math.Max(0, bottomRight.Y - topLeft.Y);
        }
        else
        {
            _photo.Visibility = Visibility.Collapsed;
            DrawPlaceholder(bounds);
        }

        if (ShowingRawPhoto) DrawBoundaries();
        else if (CanMarkArcLength) DrawArcLengthPoints();
        else if (CanMarkBandRay) DrawBandRay();
        else if (ShowingClockPhoto)
        {
            // Show contributing areas on the rim, leaving the measured marks unobstructed.
            double radius = PhysicalRadiusMm + .7;
            foreach (double angle in ClockReadAngles ?? [])
                DrawRingSegment(radius, (angle - 22.5) * Math.PI / 180, Math.PI / 4, Trace, 3);
            if (PreferredClockAngle is { } preferred)
                AddEllipse(Handle, Outline, 1, OnRing(radius, preferred * Math.PI / 180), 3.5);
        }
        else if (CanEditRings && ThreePointMode) DrawMeasuredPoints();
        else if (CanEditRings) DrawRings();
        else if (CanEditTrace) DrawTraces();

        if (ShowingTarget && bitmap is null)
            DrawCaption(L.T("CalibrationArt.Empty"));
        else if (ShowingTarget && HasClockTarget)
            DrawCaption(L.T("Clock.PreviewCaption"));
        else if (ShowingTarget)
            DrawCaption(Image is null ? L.T("标靶预览 · 导入照片后开始矫正") : L.T("刻录图案预览 · 关闭预览后继续照片标定"));
        else if (IsRectificationPreview) DrawCaption(L.T("Xaml.RectifiedCalibrationCaption"));
    }

    private void DrawTraces()
    {
        if (ShowPrediction && PredictionContours is { } predictions)
            for (int i = 0; i < predictions.Count; i++)
                DrawPath(predictions[i].Select(p => new P(p.X, p.Y)).ToArray(), Prediction, 1.8, null, false);
        var traceBrush = Trace;
        foreach (int arm in (TracePoints ?? []).Select(point => point.Arm).Distinct())
        {
            // The VM orders samples along the curve. Index is a stable editing identity,
            // so sorting by it would reconnect inserted samples in the wrong order.
            var points = TracePoints?.Where(p => p.Arm == arm).ToArray() ?? [];
            DrawPath(points.Select(TraceDisplayPosition).ToArray(), traceBrush, IsBoundarySegmentMode && arm == SelectedTraceArm ? 2 : 1.2, Dot, false);
            if (IsBoundarySegmentMode && points.Length > 0)
                AddText(L.Format("HalfDisc.SegmentBadge", arm + 1), WorldToView(TraceDisplayPosition(points[0])) + new P(8, 8), traceBrush, 11);
            foreach (var point in points)
            {
                bool selected = _selectedTrace == (point.Arm, point.Index);
                bool outlier = OutlierTracePointIndices?.Contains(point.Index) == true;
                Brush pointBrush = outlier ? Outlier : traceBrush;
                var screen = WorldToView(TraceDisplayPosition(point));
                AddEllipse(pointBrush, Outline, 1.4, screen, selected ? 6 : 4);
                if (IsBoundarySegmentMode && arm == SelectedTraceArm
                    && (point.Index == points[0].Index || point.Index == points[^1].Index))
                {
                    bool fixedEnd = _traceContinuation == (point.Arm, point.Index);
                    AddEllipse(null, fixedEnd ? Prediction : traceBrush, fixedEnd ? 2.3 : 1.3, screen, fixedEnd ? 10 : 7.5);
                    if (fixedEnd) AddText(L.T("HalfDisc.ContinueBadge"), screen + new P(10, 7), Prediction, 11);
                }
                if (selected) AddText(L.F($"点 {point.Index + 1}"), screen + new P(9, -16), pointBrush, 12);
            }
        }
        DrawTraceInsertionPreview();
    }

    private void DrawTraceInsertionPreview()
    {
        if (!IsBoundarySegmentMode || Dragging || _panning || _traceHover is not { } screen) return;
        P world = ViewToWorld(screen);
        double radius = world.Length;
        if (!Contains(WorldBounds, world) || radius < 7.5 || radius > PhysicalRadiusMm
            || (TracePoints ?? []).Any(p => (WorldToView(Position(p)) - screen).Length <= 10)) return;
        var edit = FindTraceInsertion(screen);
        if (edit.Previous is { } previous) AddLine(Trace, 1.6, Dash, WorldToView(Position(previous)), screen);
        if (edit.Next is { } next) AddLine(Trace, 1.6, Dash, screen, WorldToView(Position(next)));
        AddEllipse(null, Trace, 1.5, screen, 4.5);
    }

    private void DrawMeasuredPoints()
    {
        if (RingPointMarkers is not { Count: > 0 } points) return;
        var ring = RingArcs?.FirstOrDefault(r => r.RingIndex == SelectedRingIndex);
        if (ring is { IsConfirmed: true, Points.Count: 3 } && ring.Points.SequenceEqual(points))
        {
            // Leave the unsampled side clear. Removing the largest gap also handles
            // three marks on an arc straddling the -π / π boundary.
            var angles = points.Select(p => Math.Atan2(p.Y, p.X)).Order().ToArray();
            double start = angles[0], sweep = angles[^1] - start, largestGap = 2 * Math.PI - sweep;
            for (int i = 1; i < angles.Length; i++)
            {
                double gap = angles[i] - angles[i - 1];
                if (gap <= largestGap) continue;
                largestGap = gap;
                start = angles[i];
                sweep = 2 * Math.PI - gap;
            }
            const double pad = Math.PI / 36;
            DrawRingSegment(ring.RadiusMm, start - pad, sweep + 2 * pad, Trace, 1.6);
        }
        DrawNumberedMarks(points);
    }

    private void DrawArcLengthPoints()
    {
        if (ArcLengthPoints is not { Count: > 0 } points) return;
        if (CalibrationArcLengthMark.TrySpan(points, out double signedDegrees))
        {
            double first = Math.Atan2(points[0].Y, points[0].X);
            double last = Math.Atan2(points[2].Y, points[2].X);
            double start = signedDegrees >= 0 ? first : last;
            double sweep = Math.Abs(signedDegrees) * Math.PI / 180;
            double radius = points.Average(p => double.Hypot(p.X, p.Y));
            DrawRingSegment(radius, start, sweep, Trace, 1.6);
        }
        DrawNumberedMarks(points);
    }

    private void DrawNumberedMarks(IReadOnlyList<CalibrationPoint> points)
    {
        for (int i = 0; i < points.Count; i++)
        {
            var position = WorldToView(new P(points[i].X, points[i].Y));
            AddEllipse(HubOutline, Outline, 1, position, 3.5);
            TextBlock label = MakeText((i + 1).ToString(CultureInfo.CurrentCulture), 11, Handle);
            P at = position + new P(5, -label.DesiredSize.Height);
            AddRect(Caption, null, at.X - 2, at.Y, label.DesiredSize.Width + 4, label.DesiredSize.Height, 2);
            Place(label, at);
        }
    }

    private void DrawRingSegment(double radius, double start, double sweep, Brush brush, double thickness, double[]? dash = null)
    {
        double pixels = (OnRing(radius, 0) - WorldToView(default)).Length;
        P a = OnRing(radius, start), b = OnRing(radius, start + sweep);
        var figure = new PathFigure { StartPoint = a.ToPoint(), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = b.ToPoint(),
            Size = new Windows.Foundation.Size(pixels, pixels),
            IsLargeArc = sweep > Math.PI,
            SweepDirection = SweepDirection.Clockwise,
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        _overlay.Children.Add(Stroke(new Path { Data = geometry }, brush, thickness, dash));
    }

    private void DrawRings()
    {
        if (RingArcs is null) return;
        foreach (var arc in RingArcs)
        {
            double r = _ringDrag?.RingIndex == arc.RingIndex ? _ringDragRadius : arc.RadiusMm;
            bool selected = _selectedRing == arc.RingIndex;
            Brush brush = selected ? HubOutline : arc.IsConfirmed ? Trace : Edge;
            double thickness = selected ? 2.2 : 1.4;
            double[]? dash = arc.IsConfirmed ? null : Dash;
            DrawRingSegment(r, RingAngle - ArcHalfAngle, 2 * ArcHalfAngle, brush, thickness, dash);
            DrawRingSegment(r, RingAngle + Math.PI - ArcHalfAngle, 2 * ArcHalfAngle, brush, thickness, dash);
            P badge = RingBadge(arc, r);
            TextBlock label = MakeText(HasWideBandTarget ? arc.ShortEdgeLabel
                : (arc.RingIndex + 1).ToString(CultureInfo.CurrentCulture), 10, brush);
            double w = label.DesiredSize.Width, h = label.DesiredSize.Height;
            if (HasWideBandTarget)
                AddRect(Caption, brush, badge.X - w / 2 - 3, badge.Y - h / 2 - 1, w + 6, h + 2, 3);
            else AddEllipse(Caption, brush, 1, badge, 7.5);
            Place(label, badge - new P(w / 2, h / 2));
        }
    }

    private void DrawBandRay()
    {
        if (BandRayAngleDegrees is not double degrees || RingArcs is null) return;
        double angle = degrees * Math.PI / 180;
        AddLine(Edge, 1, Dash, OnRing(7.5, angle), OnRing(PhysicalRadiusMm, angle));
        var normal = new P(-Math.Sin(angle), Math.Cos(angle));
        foreach (var edge in RingArcs)
        {
            if (edge.Points is not { Count: 1 } points) continue;
            var mark = WorldToView(new P(points[0].X, points[0].Y));
            AddEllipse(Handle, Outline, 1, mark, 3.5);
            TextBlock label = MakeText(edge.ShortEdgeLabel, 10, Trace);
            double w = label.DesiredSize.Width, h = label.DesiredSize.Height;
            // Put inner and outer labels on opposite sides of the guide even when it is vertical.
            double offset = 5 + (Math.Abs(normal.X) * w + Math.Abs(normal.Y) * h) / 2;
            var at = mark + normal * (edge.RingIndex < 3 ? -offset : offset) - new P(w / 2, h / 2);
            AddRect(Caption, null, at.X - 2, at.Y, w + 4, h, 2);
            Place(label, at);
        }
    }

    private void DrawBoundaries()
    {
        foreach (var kind in new[] { CalibrationPhotoBoundaryKind.OuterEdge, CalibrationPhotoBoundaryKind.CenterHole })
        {
            Brush brush = kind == CalibrationPhotoBoundaryKind.OuterEdge ? Edge : HubOutline;
            var points = BoundaryPoints?.Where(p => p.Boundary == kind).OrderBy(p => p.Index).ToArray() ?? [];
            var outline = BoundaryContours?.ElementAtOrDefault((int)kind);
            if (_boundaryDrag?.Boundary == kind || outline is not { Length: > 2 })
                DrawPath(points.Select(BoundaryDisplayPosition).ToArray(), brush, 1.3, Dash, true);
            else DrawPath(outline.Select(p => new P(p.X, p.Y)).ToArray(), brush, 1.6, null, true);
            foreach (var point in points)
            {
                bool selected = _selectedBoundary == (point.Boundary, point.Index);
                AddEllipse(brush, Outline, 1.2, WorldToView(BoundaryDisplayPosition(point)), selected ? 6 : 4.5);
            }
        }
    }

    private void DrawPlaceholder((double X, double Y, double W, double H) bounds)
    {
        var center = WorldToView(default);
        double radius = Math.Min(bounds.W, bounds.H) * .44;
        foreach (double r in new[] { radius, radius / 8 })
        {
            double viewRadius = (WorldToView(new P(r, 0)) - center).Length;
            AddEllipse(null, Handle, 1.5, center, viewRadius);
        }
    }

    private void DrawPath(IReadOnlyList<P> points, Brush brush, double thickness, double[]? dash, bool closed)
    {
        if (points.Count < 2) return;
        var geometry = new PathGeometry();
        PathFigure? figure = null;
        PolyLineSegment? segment = null;
        foreach (var point in points)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) { figure = null; continue; }
            var screen = WorldToView(point).ToPoint();
            if (figure is null)
            {
                figure = new PathFigure { StartPoint = screen, IsClosed = closed, IsFilled = false };
                segment = new PolyLineSegment();
                figure.Segments.Add(segment);
                geometry.Figures.Add(figure);
            }
            else segment!.Points.Add(screen);
        }
        _overlay.Children.Add(Stroke(new Path { Data = geometry }, brush, thickness, dash));
    }

    private void DrawCaption(string text)
    {
        TextBlock label = MakeText(text, 11, Handle);
        double w = label.DesiredSize.Width, h = label.DesiredSize.Height;
        // A compact caption stays in the lower-left margin instead of covering the top disc edge.
        double top = Math.Max(4, ActualHeight - h - 12);
        AddRect(Caption, null, 8, top, w + 12, h + 6, 4);
        Place(label, new P(14, top + 3));
    }

    private static Shape Stroke(Shape shape, Brush brush, double thickness, double[]? dash)
    {
        shape.Stroke = brush;
        shape.StrokeThickness = thickness;
        if (dash is not null)
        {
            var collection = new DoubleCollection();
            foreach (double d in dash) collection.Add(d);
            shape.StrokeDashArray = collection;
        }
        return shape;
    }

    private void AddLine(Brush brush, double thickness, double[]? dash, P a, P b)
        => _overlay.Children.Add(Stroke(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y }, brush, thickness, dash));

    private void AddEllipse(Brush? fill, Brush? stroke, double thickness, P center, double radius)
    {
        var ellipse = new Ellipse { Width = radius * 2, Height = radius * 2, Fill = fill, Stroke = stroke, StrokeThickness = stroke is null ? 0 : thickness };
        Canvas.SetLeft(ellipse, center.X - radius);
        Canvas.SetTop(ellipse, center.Y - radius);
        _overlay.Children.Add(ellipse);
    }

    private void AddRect(Brush? fill, Brush? stroke, double x, double y, double w, double h, double radius)
    {
        var rect = new Rectangle { Width = Math.Max(0, w), Height = Math.Max(0, h), RadiusX = radius, RadiusY = radius, Fill = fill, Stroke = stroke, StrokeThickness = stroke is null ? 0 : 1 };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        _overlay.Children.Add(rect);
    }

    private static TextBlock MakeText(string text, double size, Brush brush)
    {
        var block = new TextBlock { Text = text, FontSize = size, Foreground = brush };
        block.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return block;
    }

    private void Place(TextBlock block, P at)
    {
        Canvas.SetLeft(block, at.X);
        Canvas.SetTop(block, at.Y);
        _overlay.Children.Add(block);
    }

    private void AddText(string text, P at, Brush brush, double size) => Place(MakeText(text, size, brush), at);

    /// <summary>The WPF Point/Vector arithmetic the original control relies on.</summary>
    private readonly record struct P(double X, double Y)
    {
        public double LengthSquared => X * X + Y * Y;
        public double Length => Math.Sqrt(LengthSquared);
        public static P operator +(P a, P b) => new(a.X + b.X, a.Y + b.Y);
        public static P operator -(P a, P b) => new(a.X - b.X, a.Y - b.Y);
        public static P operator *(P a, double k) => new(a.X * k, a.Y * k);
        public static double Dot(P a, P b) => a.X * b.X + a.Y * b.Y;
        public WinPoint ToPoint() => new(X, Y);
    }
}

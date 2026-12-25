// VisualizerWindow.cs — Aurora Visualizer v6 ★ STUDIO PRO EDITION ★
// Режимы: SpectrumBars · SpectrumRings · Aurora · LiquidWave
//         RibbonWaves · CircleEQ · DancerSpectrum · MagmaFlow
// Управление: двойной клик / F11 fullscreen · M смена режима · Esc закрыть · перетаскивание мышью
#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace AuroraPlayer
{
    public interface IVisualizerDataProvider
    {
        float[]? GetFftData();
        bool IsPlaying { get; }
        string CurrentTrackTitle { get; }
        string CurrentArtist { get; }
    }

    public enum VisualizerMode
    {
        SpectrumBars,
        SpectrumRings,
        Aurora,
        LiquidWave,
        RibbonWaves,
        CircleEQ,
        DancerSpectrum,
        MagmaFlow,
    }

    public class VisualizerWindow : Window
    {
        private const double DefaultWindowWidth = 760;
        private const double DefaultWindowHeight = 430;

        // ── Win32 для истинного fullscreen поверх панели задач ────────────────────
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out WINPOINT lpPoint);
        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint esFlags);

        [StructLayout(LayoutKind.Sequential)] private struct WINPOINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

        private static readonly IntPtr HWND_TOP = IntPtr.Zero;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const uint ES_CONTINUOUS = 0x80000000;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;

        private readonly IVisualizerDataProvider _provider;
        private Grid _sceneHost = null!;
        private VisualizerMode _mode = VisualizerMode.SpectrumBars;
        private bool _fullscreen;
        private double _prevLeft, _prevTop, _prevWidth = DefaultWindowWidth, _prevHeight = DefaultWindowHeight;

        public event Action<VisualizerMode>? ModeChanged;
        public VisualizerMode CurrentMode
        {
            get => _mode;
            set { _mode = value; ApplyModeVisibility(); _modeLabel.Text = ModeName(_mode); }
        }

        // ── Фабрики кистей ────────────────────────────────────────────────────────
        private static LinearGradientBrush MakeLgb2(Point start, Point end) => new(
            new GradientStopCollection
            {
                new GradientStop(Colors.Transparent, 0.0),
                new GradientStop(Colors.Transparent, 1.0),
            }, start, end);

        private static LinearGradientBrush MakeLgb3(Point start, Point end, double midOffset = 0.5) => new(
            new GradientStopCollection
            {
                new GradientStop(Colors.Transparent, 0.0),
                new GradientStop(Colors.Transparent, midOffset),
                new GradientStop(Colors.Transparent, 1.0),
            }, start, end);

        private static LinearGradientBrush MakeLgb4(Point start, Point end) => new(
            new GradientStopCollection
            {
                new GradientStop(Colors.Transparent, 0.0),
                new GradientStop(Colors.Transparent, 0.33),
                new GradientStop(Colors.Transparent, 0.66),
                new GradientStop(Colors.Transparent, 1.0),
            }, start, end);

        private static RadialGradientBrush MakeRgb2(double outerOffset = 0.90) => new(
            new GradientStopCollection
            {
                new GradientStop(Colors.Transparent, 0.0),
                new GradientStop(Colors.Transparent, outerOffset),
            });

        private static RadialGradientBrush MakeRgb3(double midOffset = 0.45, double outerOffset = 0.90) => new(
            new GradientStopCollection
            {
                new GradientStop(Colors.Transparent, 0.0),
                new GradientStop(Colors.Transparent, midOffset),
                new GradientStop(Colors.Transparent, outerOffset),
            });

        // ── Слои сцен ─────────────────────────────────────────────────────────────
        private readonly Canvas _ambientLayer = new() { IsHitTestVisible = false };
        private readonly Canvas _barsLayer = new() { IsHitTestVisible = false };
        private readonly Canvas _ringsLayer = new() { IsHitTestVisible = false };
        private readonly Canvas _auroraLayer = new() { IsHitTestVisible = false };
        private readonly Canvas _liquidLayer = new() { IsHitTestVisible = false };
        private readonly Canvas _ribbonLayer = new() { IsHitTestVisible = false };
        private readonly Canvas _circleLayer = new() { IsHitTestVisible = false };
        private readonly Canvas _dancerLayer = new() { IsHitTestVisible = false };
        private readonly Canvas _magmaLayer = new() { IsHitTestVisible = false };

        // ── Аудио-анализ и анимация ───────────────────────────────────────────────
        private double _time;
        private readonly float[] _smoothFft = new float[512];
        private readonly float[] _peakFft = new float[512];
        private float _bassEnergy, _midEnergy, _highEnergy;
        private float _bassAvg, _beatPulse;
        private readonly Random _rng = new();

        // ── Тонкая звёздная пыль (без больших овалов) ────────────────────────────
        private const int AmbientMoteCount = 48;
        private const int AmbientPaletteCount = 8;
        private readonly Ellipse[] _motes = new Ellipse[AmbientMoteCount];
        private readonly double[] _moteX = new double[AmbientMoteCount];
        private readonly double[] _moteY = new double[AmbientMoteCount];
        private readonly double[] _moteVx = new double[AmbientMoteCount];
        private readonly double[] _moteVy = new double[AmbientMoteCount];
        private readonly double[] _moteSize = new double[AmbientMoteCount];
        private readonly double[] _motePhase = new double[AmbientMoteCount];
        private readonly SolidColorBrush[] _motePalettes = new SolidColorBrush[AmbientPaletteCount];

        // ── 1. SpectrumBars (центрированный зеркальный анализатор) ───────────────
        private const int BarCount = 72;
        private readonly double[] _barH = new double[BarCount];
        private readonly double[] _peakH = new double[BarCount];
        private readonly double[] _peakVel = new double[BarCount];
        private readonly double[] _peakHold = new double[BarCount];
        private readonly BarsScene _barsScene = new(BarCount);
        private WindowState _prevState = WindowState.Normal;

        // ── 2. SpectrumRings ──

        private const int RingCount = 26;
        private readonly Ellipse[] _rings = new Ellipse[RingCount];
        private readonly Ellipse[] _ringGlows = new Ellipse[RingCount];
        private readonly SolidColorBrush[] _scbRings = new SolidColorBrush[RingCount];
        private readonly SolidColorBrush[] _scbRingGlows = new SolidColorBrush[RingCount];
        private readonly RotateTransform[] _ringRotates = new RotateTransform[RingCount];
        private readonly Ellipse _ringCoreOrb = new();
        private readonly RadialGradientBrush _rgbRingCore = MakeRgb3(0.40, 0.88);

        // ── 3. Aurora ─────────────────────────────────────────────────────────────
        private const int AuroraLayerCount = 9;
        private const int AuroraPointCount = 110;
        private readonly Polygon[] _auroraCurtains = new Polygon[AuroraLayerCount];
        private readonly Polyline[] _auroraGlowLines = new Polyline[AuroraLayerCount];
        private readonly Polyline[] _auroraCoreLines = new Polyline[AuroraLayerCount];
        private readonly LinearGradientBrush[] _lgbAuroraCurtain = new LinearGradientBrush[AuroraLayerCount];
        private readonly SolidColorBrush[] _scbAuroraGlow = new SolidColorBrush[AuroraLayerCount];
        private readonly SolidColorBrush[] _scbAuroraCore = new SolidColorBrush[AuroraLayerCount];
        private readonly PointCollection[] _auroraCurtainPts = new PointCollection[AuroraLayerCount];
        private readonly PointCollection[] _auroraLinePts = new PointCollection[AuroraLayerCount];
        private bool _auroraBuilt;

        // ── 4. LiquidWave ─────────────────────────────────────────────────────────
        private const int LiquidWaveCount = 9;
        private const int LiquidWavePts = 130;
        private readonly Polygon[] _liquidFills = new Polygon[LiquidWaveCount];
        private readonly Polyline[] _liquidGlows = new Polyline[LiquidWaveCount];
        private readonly Polyline[] _liquidLines = new Polyline[LiquidWaveCount];
        private readonly LinearGradientBrush[] _lgbLiquidFill = new LinearGradientBrush[LiquidWaveCount];
        private readonly LinearGradientBrush[] _lgbLiquidGlow = new LinearGradientBrush[LiquidWaveCount];
        private readonly LinearGradientBrush[] _lgbLiquid = new LinearGradientBrush[LiquidWaveCount];
        private readonly PointCollection[] _liquidFillPts = new PointCollection[LiquidWaveCount];
        private readonly PointCollection[] _liquidPoints = new PointCollection[LiquidWaveCount];

        // ── 5. RibbonWaves ────────────────────────────────────────────────────────
        private const int RibbonCount = 12;
        private const int RibbonPts = 136;
        private readonly Polygon[] _ribbonBands = new Polygon[RibbonCount];
        private readonly Polyline[] _ribbonGlows = new Polyline[RibbonCount];
        private readonly Polyline[] _ribbonLines = new Polyline[RibbonCount];
        private readonly LinearGradientBrush[] _lgbRibbonBand = new LinearGradientBrush[RibbonCount];
        private readonly LinearGradientBrush[] _lgbRibbonGlow = new LinearGradientBrush[RibbonCount];
        private readonly LinearGradientBrush[] _lgbRibbon = new LinearGradientBrush[RibbonCount];
        private readonly PointCollection[] _ribbonBandPts = new PointCollection[RibbonCount];
        private readonly PointCollection[] _ribbonPoints = new PointCollection[RibbonCount];

        // ── 6. CircleEQ ───────────────────────────────────────────────────────────
        private const int CircleBarCount = 144;
        private const int CircleRingLines = 4;
        private readonly Line[] _circBarGlows = new Line[CircleBarCount];
        private readonly Line[] _circBars = new Line[CircleBarCount];
        private readonly SolidColorBrush[] _scbCircBarGlows = new SolidColorBrush[CircleBarCount];
        private readonly SolidColorBrush[] _scbCircBars = new SolidColorBrush[CircleBarCount];
        private readonly Polygon _circCoronaFill = new();
        private readonly Polyline _circCoronaLine = new();
        private readonly PointCollection _circCoronaPts = new(CircleBarCount + 1);
        private readonly RadialGradientBrush _rgbCircCorona = MakeRgb3(0.58, 0.92);
        private readonly SolidColorBrush _scbCircCoronaLine = new();
        private readonly Ellipse[] _circRings = new Ellipse[CircleRingLines];
        private readonly Ellipse[] _circRingGlows = new Ellipse[CircleRingLines];
        private readonly SolidColorBrush[] _scbCircRings = new SolidColorBrush[CircleRingLines];
        private readonly SolidColorBrush[] _scbCircRingGlows = new SolidColorBrush[CircleRingLines];
        private readonly Ellipse _circCenter = new();
        private readonly RadialGradientBrush _rgbCircCenter = MakeRgb3(0.40, 0.88);
        private readonly double[] _circBarH = new double[CircleBarCount];

        // ── 7. DancerSpectrum ─────────────────────────────────────────────────────
        private bool _dancerBuilt;
        private bool _dancerJointsInitialized;

        private const int DancerBarCount = 44;
        private readonly Rectangle[] _dBarsL = new Rectangle[DancerBarCount];
        private readonly Rectangle[] _dMirrorsL = new Rectangle[DancerBarCount];
        private readonly LinearGradientBrush[] _lgbDBarsL = new LinearGradientBrush[DancerBarCount];
        private readonly LinearGradientBrush[] _lgbDMirrorsL = new LinearGradientBrush[DancerBarCount];
        private readonly double[] _dBarRawL = new double[DancerBarCount];
        private readonly double[] _dBarHL = new double[DancerBarCount];
        private readonly Polygon _dAreaL = new();
        private readonly PointCollection _dAreaPtsL = new(DancerBarCount + 2);
        private readonly LinearGradientBrush _lgbDAreaL = MakeLgb2(new Point(0, 0), new Point(0, 1));

        private readonly Rectangle[] _dBarsR = new Rectangle[DancerBarCount];
        private readonly Rectangle[] _dMirrorsR = new Rectangle[DancerBarCount];
        private readonly LinearGradientBrush[] _lgbDBarsR = new LinearGradientBrush[DancerBarCount];
        private readonly LinearGradientBrush[] _lgbDMirrorsR = new LinearGradientBrush[DancerBarCount];
        private readonly double[] _dBarRawR = new double[DancerBarCount];
        private readonly double[] _dBarHR = new double[DancerBarCount];
        private readonly Polygon _dAreaR = new();
        private readonly PointCollection _dAreaPtsR = new(DancerBarCount + 2);
        private readonly LinearGradientBrush _lgbDAreaR = MakeLgb2(new Point(0, 0), new Point(0, 1));

        private readonly Line _dancerStageHorizon = new();
        private readonly LinearGradientBrush _lgbStageHorizon = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);

        private readonly Polygon[] _dancerBeams = new Polygon[4];
        private readonly LinearGradientBrush[] _lgbBeams = new LinearGradientBrush[4];
        private readonly PointCollection[] _beamPts = new PointCollection[4];

        // 3-слойное неоновое свечение танцора без BlurEffect
        private readonly Path _dancerOuterGlow = new();
        private readonly Path _dancerInnerGlow = new();
        private readonly Path _dancerBody = new();
        private readonly Ellipse _dancerHeadG = new();
        private readonly Ellipse _dancerHead = new();
        private readonly Line _dancerVisor = new();

        private readonly PathGeometry _dancerGeo = new();
        private readonly PathFigure _figSpine = new();
        private readonly BezierSegment _segSpine = new();
        private readonly PathFigure[] _figLimbs = new PathFigure[12];
        private readonly QuadraticBezierSegment[] _segLimbs = new QuadraticBezierSegment[12];

        private readonly List<DancerParticle> _dParticles = new(90);
        private readonly SolidColorBrush[] _dParticleBrushes = new SolidColorBrush[8];

        private readonly Polyline _dancerGroundWaveGlow = new();
        private readonly Polyline _dancerGroundWave = new();
        private readonly PointCollection _groundWavePoints = new(64);

        private const int DancerAuraCount = 3;
        private readonly Ellipse[] _dancerAuras = new Ellipse[DancerAuraCount];
        private readonly SolidColorBrush[] _scbDancerAuras = new SolidColorBrush[DancerAuraCount];

        private readonly SolidColorBrush _scbDancerHead = new();
        private readonly SolidColorBrush _scbDancerVisor = new();
        private readonly RadialGradientBrush _rgbDancerHeadG = MakeRgb2(0.86);

        private readonly LinearGradientBrush _lgbDancerOuterGlow = MakeLgb2(new Point(0, 0), new Point(0, 1));
        private readonly LinearGradientBrush _lgbDancerInnerGlow = MakeLgb2(new Point(0, 0), new Point(0, 1));
        private readonly LinearGradientBrush _lgbDancerBody = MakeLgb2(new Point(0, 0), new Point(0, 1));
        private readonly LinearGradientBrush _lgbGroundWave = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);
        private readonly LinearGradientBrush _lgbGroundWaveGlow = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);

        // ── 8. MagmaFlow ──────────────────────────────────────────────────────────
        private const int MagmaLineCount = 11;
        private const int MagmaPts = 140;
        private readonly Polygon[] _magmaFills = new Polygon[MagmaLineCount];
        private readonly Polyline[] _magmaGlows = new Polyline[MagmaLineCount];
        private readonly Polyline[] _magmaLines = new Polyline[MagmaLineCount];
        private readonly LinearGradientBrush[] _lgbMagmaFill = new LinearGradientBrush[MagmaLineCount];
        private readonly LinearGradientBrush[] _lgbMagmaGlow = new LinearGradientBrush[MagmaLineCount];
        private readonly LinearGradientBrush[] _lgbMagma = new LinearGradientBrush[MagmaLineCount];
        private readonly PointCollection[] _magmaFillPts = new PointCollection[MagmaLineCount];
        private readonly PointCollection[] _magmaPoints = new PointCollection[MagmaLineCount];

        // ── Позы танцора ──────────────────────────────────────────────────────────
        private readonly double[] _jointX = new double[13];
        private readonly double[] _jointY = new double[13];
        private readonly double[] _jointX2 = new double[13];
        private readonly double[] _jointY2 = new double[13];
        private double _posePhase;

        // ── UI ────────────────────────────────────────────────────────────────────
        private TextBlock _trackLabel = null!;
        private TextBlock _artistLabel = null!;
        private TextBlock _modeLabel = null!;
        private Border _controlBar = null!;
        private UIElement[] _hudElements = Array.Empty<UIElement>();
        private DispatcherTimer _hideBarTimer = null!;
        private bool _barVisible = true;
        private int _lastCursorX = int.MinValue;
        private int _lastCursorY = int.MinValue;
        private string _lastTrackText = string.Empty;
        private string _lastArtistText = string.Empty;

        private static readonly DoubleAnimation FadeOutAnimation = CreateFadeOutAnimation();

        private static DoubleAnimation CreateFadeOutAnimation()
        {
            var anim = new DoubleAnimation(0, TimeSpan.FromSeconds(0.9));
            anim.Freeze();
            return anim;
        }

        private static SolidColorBrush CreateFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // ── Фон: ровный вертикальный студийный градиент (0 овалов, 0 угловых пятен)
        private Rectangle _bgRect = null!;
        private readonly LinearGradientBrush _bgBrush = new(
            new GradientStopCollection
            {
                new GradientStop(Color.FromRgb(0x03, 0x04, 0x0B), 0.00),
                new GradientStop(Color.FromRgb(0x07, 0x09, 0x16), 0.56),
                new GradientStop(Color.FromRgb(0x02, 0x02, 0x07), 1.00),
            },
            new Point(0.5, 0.0), new Point(0.5, 1.0));

        // ── Drag-to-move ──────────────────────────────────────────────────────────
        private bool _dragging;
        private Point _dragOriginDip;
        private double _dragOriginLeft, _dragOriginTop;

        public VisualizerWindow(IVisualizerDataProvider provider)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            Title = "Aurora Visualizer";
            Width = DefaultWindowWidth;
            Height = DefaultWindowHeight;
            MinWidth = 400;
            MinHeight = 260;
            Background = Brushes.Black;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            ResizeMode = ResizeMode.CanResize;

            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(5),
                GlassFrameThickness = new Thickness(0),
                UseAeroCaptionButtons = false,
            });

            BuildUI();
            BuildAmbientMotes();
            BuildBars();
            BuildRings();
            BuildLiquidWave();
            BuildRibbonWaves();
            BuildCircleEQ();
            BuildMagmaFlow();
            ApplyModeVisibility();

            KeyDown += OnKeyDown;
            PreviewMouseLeftButtonDown += OnDragStart;
            PreviewMouseMove += OnDragMove;
            PreviewMouseLeftButtonUp += OnDragEnd;
            LostMouseCapture += OnDragLostCapture;
            MouseDoubleClick += OnWindowDoubleClick;

            _hideBarTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _hideBarTimer.Tick += OnHideBarTimerTick;

            MouseMove += OnWindowMouseMove;
            Closing += OnWindowClosing;
            IsVisibleChanged += OnWindowIsVisibleChanged;
        }

        private void OnWindowDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && !IsChildOfControlBar(e.OriginalSource as DependencyObject))
                ToggleFullscreen();
        }

        private void OnHideBarTimerTick(object? sender, EventArgs e)
        {
            if (_controlBar.IsMouseOver) return;
            _hideBarTimer.Stop();
            HideControlBar();
            if (_fullscreen && IsVisible)
                Cursor = Cursors.None;
        }

        private void OnWindowMouseMove(object sender, MouseEventArgs e)
        {
            if (GetCursorPos(out WINPOINT pt))
            {
                if (pt.X == _lastCursorX && pt.Y == _lastCursorY)
                    return;
                _lastCursorX = pt.X;
                _lastCursorY = pt.Y;
            }

            if (_fullscreen)
                Cursor = null;

            ShowControlBar();
            _hideBarTimer.Stop();
            _hideBarTimer.Start();
        }

        private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            FrameTimer.Stop();
            _hideBarTimer.Stop();
            _hideBarTimer.Tick -= OnHideBarTimerTick;

            KeyDown -= OnKeyDown;
            PreviewMouseLeftButtonDown -= OnDragStart;
            PreviewMouseMove -= OnDragMove;
            PreviewMouseLeftButtonUp -= OnDragEnd;
            LostMouseCapture -= OnDragLostCapture;
            MouseDoubleClick -= OnWindowDoubleClick;
            MouseMove -= OnWindowMouseMove;
            IsVisibleChanged -= OnWindowIsVisibleChanged;
            Closing -= OnWindowClosing;

            _dParticles.Clear();
            SetThreadExecutionState(ES_CONTINUOUS);
            Cursor = null;
        }

        private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if ((bool)e.NewValue)
            {
                _lastRenderTime = DateTime.MinValue;
                _lastRenderingTime = TimeSpan.Zero;
                _frameAccumulatorMs = 0.0;
                _lastCursorX = int.MinValue;
                _lastCursorY = int.MinValue;
                FrameTimer.Stop();
                FrameTimer.Start();

                if (_fullscreen)
                    SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);

                ShowControlBar();
                _hideBarTimer.Stop();
                _hideBarTimer.Start();
            }
            else
            {
                FrameTimer.Stop();
                _frameAccumulatorMs = 0.0;
                _hideBarTimer.Stop();
                SetThreadExecutionState(ES_CONTINUOUS);
                Cursor = null;
            }
        }

        // ─── Drag-to-move ─────────────────────────────────────────────────────────
        private void OnDragStart(object sender, MouseButtonEventArgs e)
        {
            if (_fullscreen || e.ChangedButton != MouseButton.Left) return;
            if (IsChildOfControlBar(e.OriginalSource as DependencyObject)) return;
            if (e.ClickCount == 2) return;
            if (PresentationSource.FromVisual(this) is not PresentationSource src || src.CompositionTarget == null)
                return;

            _dragging = true;
            _dragOriginDip = src.CompositionTarget.TransformFromDevice.Transform(PointToScreen(e.GetPosition(this)));
            _dragOriginLeft = Left;
            _dragOriginTop = Top;
            CaptureMouse();
        }

        private void OnDragMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || _fullscreen || e.LeftButton != MouseButtonState.Pressed) return;
            if (PresentationSource.FromVisual(this) is not PresentationSource src || src.CompositionTarget == null)
                return;

            Point curDip = src.CompositionTarget.TransformFromDevice.Transform(PointToScreen(e.GetPosition(this)));
            Left = _dragOriginLeft + (curDip.X - _dragOriginDip.X);
            Top = _dragOriginTop + (curDip.Y - _dragOriginDip.Y);
        }

        private void OnDragEnd(object sender, MouseButtonEventArgs e) => EndDrag();
        private void OnDragLostCapture(object sender, MouseEventArgs e) => EndDrag();

        private void EndDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            if (IsMouseCaptured)
                ReleaseMouseCapture();
        }

        private bool IsChildOfControlBar(DependencyObject? el)
        {
            while (el != null)
            {
                if (ReferenceEquals(el, _controlBar)) return true;
                el = el is Visual
                    ? VisualTreeHelper.GetParent(el)
                    : LogicalTreeHelper.GetParent(el);
            }
            return false;
        }

        // ─── Построение UI ────────────────────────────────────────────────────────
        private void BuildUI()
        {
            var root = new Grid();
            _bgRect = new Rectangle
            {
                Fill = _bgBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
            };
            root.Children.Add(_bgRect);

            _sceneHost = new Grid { ClipToBounds = true, IsHitTestVisible = false };
            _sceneHost.Children.Add(_ambientLayer);
            _sceneHost.Children.Add(_barsLayer);
            _sceneHost.Children.Add(_ringsLayer);
            _sceneHost.Children.Add(_auroraLayer);
            _sceneHost.Children.Add(_liquidLayer);
            _sceneHost.Children.Add(_ribbonLayer);
            _sceneHost.Children.Add(_circleLayer);
            _sceneHost.Children.Add(_dancerLayer);
            _sceneHost.Children.Add(_magmaLayer);
            root.Children.Add(_sceneHost);

            _controlBar = BuildControlBar();
            root.Children.Add(_controlBar);

            var trackPanel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(22, 16, 0, 0),
                IsHitTestVisible = false,
            };
            _artistLabel = new TextBlock
            {
                FontFamily = new FontFamily("Syne, Segoe UI"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = CreateFrozenBrush(Color.FromArgb(0x80, 0x9E, 0xB8, 0xFF)),
            };
            _trackLabel = new TextBlock
            {
                FontFamily = new FontFamily("Syne, Segoe UI"),
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = CreateFrozenBrush(Color.FromArgb(0xE2, 0xFF, 0xFF, 0xFF)),
            };
            trackPanel.Children.Add(_artistLabel);
            trackPanel.Children.Add(_trackLabel);
            root.Children.Add(trackPanel);

            _modeLabel = new TextBlock
            {
                FontFamily = new FontFamily("Syne, Segoe UI"),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = CreateFrozenBrush(Color.FromArgb(0x68, 0x9E, 0xB8, 0xFF)),
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 22, 0),
                Text = ModeName(_mode),
                IsHitTestVisible = false,
            };
            root.Children.Add(_modeLabel);

            _hudElements = new UIElement[] { _controlBar, _artistLabel, _trackLabel, _modeLabel };
            Content = root;
        }

        private Border BuildControlBar()
        {
            var bg = new LinearGradientBrush(
                Color.FromArgb(0xCC, 0x02, 0x03, 0x09),
                Color.FromArgb(0x00, 0x02, 0x03, 0x09),
                new Point(0, 1), new Point(0, 0));
            bg.Freeze();

            var bar = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = bg,
                Padding = new Thickness(16, 10, 16, 14),
            };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(MakeCtrlBtn("◈ РЕЖИМ", CycleMode));
            panel.Children.Add(MakeCtrlBtn("⛶ FULLSCREEN  F11", ToggleFullscreen));
            panel.Children.Add(MakeCtrlBtn("✕ ЗАКРЫТЬ", CloseOrHideVisualizer));

            var hint = new TextBlock
            {
                Text = "Двойной клик / F11 — полный экран  ·  M — режим  ·  Esc — закрыть",
                FontFamily = new FontFamily("Syne, Segoe UI"),
                FontSize = 10,
                Foreground = CreateFrozenBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var dock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(panel, Dock.Right);
            dock.Children.Add(panel);
            dock.Children.Add(hint);
            bar.Child = dock;
            return bar;
        }

        private static Button MakeCtrlBtn(string text, Action action)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(4, 0, 4, 0),
                Background = CreateFrozenBrush(Color.FromArgb(0x30, 0x5E, 0x7A, 0xFF)),
                Foreground = CreateFrozenBrush(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF)),
                BorderBrush = CreateFrozenBrush(Color.FromArgb(0x55, 0x72, 0x8C, 0xFF)),
                BorderThickness = new Thickness(1),
                FontFamily = new FontFamily("Syne, Segoe UI"),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand,
            };
            btn.Click += (_, _) => action();
            return btn;
        }

        private void CloseOrHideVisualizer()
        {
            if (_fullscreen)
                ToggleFullscreen();
            Hide();
        }

        private void ShowControlBar()
        {
            if (_barVisible) return;
            _barVisible = true;
            _controlBar.IsHitTestVisible = true;
            foreach (var el in _hudElements)
            {
                el.BeginAnimation(OpacityProperty, null);
                el.Opacity = 1;
            }
        }

        private void HideControlBar()
        {
            if (!_barVisible) return;
            _barVisible = false;
            _controlBar.IsHitTestVisible = false;
            foreach (var el in _hudElements)
                el.BeginAnimation(OpacityProperty, FadeOutAnimation);
        }

        // ─── Построение визуальных объектов ──────────────────────────────────────
        private void BuildAmbientMotes()
        {
            for (int p = 0; p < AmbientPaletteCount; p++)
                _motePalettes[p] = new SolidColorBrush();

            for (int i = 0; i < AmbientMoteCount; i++)
            {
                _moteX[i] = _rng.NextDouble();
                _moteY[i] = _rng.NextDouble();
                _moteVx[i] = (_rng.NextDouble() - 0.5) * 0.015;
                _moteVy[i] = -0.008 - _rng.NextDouble() * 0.024;
                _moteSize[i] = 1.4 + _rng.NextDouble() * 2.4;
                _motePhase[i] = _rng.NextDouble() * Math.PI * 2.0;

                var el = new Ellipse
                {
                    Fill = _motePalettes[i % AmbientPaletteCount],
                    Opacity = 0.25,
                };
                _ambientLayer.Children.Add(el);
                _motes[i] = el;
            }
        }

        private void BuildBars() => _barsLayer.Children.Add(_barsScene);

        private void BuildRings()
        {
            _ringCoreOrb.Fill = _rgbRingCore;
            _ringsLayer.Children.Add(_ringCoreOrb);

            for (int i = 0; i < RingCount; i++)
            {
                var rt = new RotateTransform();
                _ringRotates[i] = rt;

                _scbRingGlows[i] = new SolidColorBrush();
                var glow = new Ellipse
                {
                    StrokeThickness = 10,
                    Fill = Brushes.Transparent,
                    Opacity = 0.14,
                    Stroke = _scbRingGlows[i],
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = rt,
                };
                _ringsLayer.Children.Add(glow);
                _ringGlows[i] = glow;

                _scbRings[i] = new SolidColorBrush();
                var el = new Ellipse
                {
                    StrokeThickness = 1.4,
                    Fill = Brushes.Transparent,
                    Stroke = _scbRings[i],
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = rt,
                };
                _ringsLayer.Children.Add(el);
                _rings[i] = el;
            }
        }

        private void EnsureAurora()
        {
            if (_auroraBuilt) return;
            _auroraBuilt = true;
            for (int i = 0; i < AuroraLayerCount; i++)
            {
                _auroraCurtainPts[i] = new PointCollection(AuroraPointCount * 2);
                _auroraLinePts[i] = new PointCollection(AuroraPointCount);

                _lgbAuroraCurtain[i] = MakeLgb3(new Point(0, 0), new Point(0, 1), 0.65);
                var curtain = new Polygon { Fill = _lgbAuroraCurtain[i] };
                _auroraLayer.Children.Add(curtain);
                _auroraCurtains[i] = curtain;

                _scbAuroraGlow[i] = new SolidColorBrush();
                var glowLine = new Polyline
                {
                    StrokeLineJoin = PenLineJoin.Round,
                    Stroke = _scbAuroraGlow[i],
                    StrokeThickness = 8.0,
                };
                _auroraLayer.Children.Add(glowLine);
                _auroraGlowLines[i] = glowLine;

                _scbAuroraCore[i] = new SolidColorBrush();
                var coreLine = new Polyline
                {
                    StrokeLineJoin = PenLineJoin.Round,
                    Stroke = _scbAuroraCore[i],
                    StrokeThickness = 1.8,
                };
                _auroraLayer.Children.Add(coreLine);
                _auroraCoreLines[i] = coreLine;
            }
        }

        private void BuildLiquidWave()
        {
            for (int li = 0; li < LiquidWaveCount; li++)
            {
                _liquidFillPts[li] = new PointCollection(LiquidWavePts + 2);
                _liquidPoints[li] = new PointCollection(LiquidWavePts);

                _lgbLiquidFill[li] = MakeLgb3(new Point(0, 0), new Point(0, 1), 0.45);
                var fillPoly = new Polygon { Fill = _lgbLiquidFill[li] };
                _liquidLayer.Children.Add(fillPoly);
                _liquidFills[li] = fillPoly;

                _lgbLiquidGlow[li] = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);
                var glowPl = new Polyline { StrokeLineJoin = PenLineJoin.Round, Stroke = _lgbLiquidGlow[li] };
                _liquidLayer.Children.Add(glowPl);
                _liquidGlows[li] = glowPl;

                _lgbLiquid[li] = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);
                var pl = new Polyline { StrokeLineJoin = PenLineJoin.Round, Stroke = _lgbLiquid[li] };
                _liquidLayer.Children.Add(pl);
                _liquidLines[li] = pl;
            }
        }

        private void BuildRibbonWaves()
        {
            for (int li = 0; li < RibbonCount; li++)
            {
                _ribbonBandPts[li] = new PointCollection(RibbonPts * 2);
                _ribbonPoints[li] = new PointCollection(RibbonPts);

                _lgbRibbonBand[li] = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);
                var band = new Polygon { Fill = _lgbRibbonBand[li] };
                _ribbonLayer.Children.Add(band);
                _ribbonBands[li] = band;

                _lgbRibbonGlow[li] = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);
                var glow = new Polyline { StrokeLineJoin = PenLineJoin.Round, Stroke = _lgbRibbonGlow[li] };
                _ribbonLayer.Children.Add(glow);
                _ribbonGlows[li] = glow;

                _lgbRibbon[li] = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);
                var pl = new Polyline { StrokeLineJoin = PenLineJoin.Round, Stroke = _lgbRibbon[li] };
                _ribbonLayer.Children.Add(pl);
                _ribbonLines[li] = pl;
            }
        }

        private void BuildCircleEQ()
        {
            _circCoronaFill.Fill = _rgbCircCorona;
            _circleLayer.Children.Add(_circCoronaFill);

            _circCoronaLine.Stroke = _scbCircCoronaLine;
            _circCoronaLine.StrokeThickness = 1.6;
            _circCoronaLine.StrokeLineJoin = PenLineJoin.Round;
            _circleLayer.Children.Add(_circCoronaLine);

            for (int i = 0; i < CircleBarCount; i++)
            {
                _scbCircBarGlows[i] = new SolidColorBrush();
                var glow = new Line
                {
                    StrokeThickness = 6.0,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Stroke = _scbCircBarGlows[i]
                };
                _circleLayer.Children.Add(glow);
                _circBarGlows[i] = glow;

                _scbCircBars[i] = new SolidColorBrush();
                var ln = new Line
                {
                    StrokeThickness = 2.0,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Stroke = _scbCircBars[i]
                };
                _circleLayer.Children.Add(ln);
                _circBars[i] = ln;
            }

            for (int i = 0; i < CircleRingLines; i++)
            {
                _scbCircRingGlows[i] = new SolidColorBrush();
                var glow = new Ellipse
                {
                    Fill = Brushes.Transparent,
                    StrokeThickness = 7,
                    Opacity = 0.16,
                    Stroke = _scbCircRingGlows[i]
                };
                _circleLayer.Children.Add(glow);
                _circRingGlows[i] = glow;

                _scbCircRings[i] = new SolidColorBrush();
                var ring = new Ellipse
                {
                    Fill = Brushes.Transparent,
                    StrokeThickness = 1.1,
                    Stroke = _scbCircRings[i]
                };
                _circleLayer.Children.Add(ring);
                _circRings[i] = ring;
            }

            _circCenter.Fill = _rgbCircCenter;
            _circleLayer.Children.Add(_circCenter);
        }

        private void BuildDancerSpectrum()
        {
            _dancerBuilt = true;

            for (int b = 0; b < _dancerBeams.Length; b++)
            {
                _beamPts[b] = new PointCollection(3);
                _lgbBeams[b] = MakeLgb2(new Point(0, 1), new Point(0, 0));
                var beam = new Polygon { Fill = _lgbBeams[b] };
                _dancerLayer.Children.Add(beam);
                _dancerBeams[b] = beam;
            }

            _dAreaL.Fill = _lgbDAreaL;
            _dancerLayer.Children.Add(_dAreaL);
            _dAreaR.Fill = _lgbDAreaR;
            _dancerLayer.Children.Add(_dAreaR);

            for (int i = 0; i < DancerBarCount; i++)
            {
                _lgbDBarsL[i] = MakeLgb2(new Point(0, 1), new Point(0, 0));
                var bL = new Rectangle { RadiusX = 2, RadiusY = 2, Fill = _lgbDBarsL[i] };
                _dancerLayer.Children.Add(bL);
                _dBarsL[i] = bL;

                _lgbDMirrorsL[i] = MakeLgb2(new Point(0, 0), new Point(0, 1));
                var mL = new Rectangle { RadiusX = 2, RadiusY = 2, Fill = _lgbDMirrorsL[i] };
                _dancerLayer.Children.Add(mL);
                _dMirrorsL[i] = mL;

                _lgbDBarsR[i] = MakeLgb2(new Point(0, 1), new Point(0, 0));
                var bR = new Rectangle { RadiusX = 2, RadiusY = 2, Fill = _lgbDBarsR[i] };
                _dancerLayer.Children.Add(bR);
                _dBarsR[i] = bR;

                _lgbDMirrorsR[i] = MakeLgb2(new Point(0, 0), new Point(0, 1));
                var mR = new Rectangle { RadiusX = 2, RadiusY = 2, Fill = _lgbDMirrorsR[i] };
                _dancerLayer.Children.Add(mR);
                _dMirrorsR[i] = mR;
            }

            _dancerStageHorizon.StrokeThickness = 1.2;
            _dancerStageHorizon.Stroke = _lgbStageHorizon;
            _dancerLayer.Children.Add(_dancerStageHorizon);

            for (int i = 0; i < DancerAuraCount; i++)
            {
                _scbDancerAuras[i] = new SolidColorBrush();
                var aura = new Ellipse
                {
                    Fill = Brushes.Transparent,
                    StrokeThickness = 1.1,
                    Stroke = _scbDancerAuras[i],
                };
                _dancerLayer.Children.Add(aura);
                _dancerAuras[i] = aura;
            }

            _dancerGroundWaveGlow.StrokeLineJoin = PenLineJoin.Round;
            _dancerGroundWaveGlow.StrokeThickness = 9.0;
            _dancerGroundWaveGlow.Stroke = _lgbGroundWaveGlow;
            _dancerLayer.Children.Add(_dancerGroundWaveGlow);

            _dancerGroundWave.StrokeLineJoin = PenLineJoin.Round;
            _dancerGroundWave.StrokeThickness = 2.2;
            _dancerGroundWave.Stroke = _lgbGroundWave;
            _dancerLayer.Children.Add(_dancerGroundWave);

            // Кэшируем геометрию скелета
            _figSpine.Segments.Add(_segSpine);
            _dancerGeo.Figures.Add(_figSpine);
            for (int k = 0; k < _figLimbs.Length; k++)
            {
                _segLimbs[k] = new QuadraticBezierSegment();
                _figLimbs[k] = new PathFigure();
                _figLimbs[k].Segments.Add(_segLimbs[k]);
                _dancerGeo.Figures.Add(_figLimbs[k]);
            }

            _dancerOuterGlow.Data = _dancerGeo;
            _dancerOuterGlow.StrokeLineJoin = PenLineJoin.Round;
            _dancerOuterGlow.StrokeStartLineCap = PenLineCap.Round;
            _dancerOuterGlow.StrokeEndLineCap = PenLineCap.Round;
            _dancerOuterGlow.StrokeThickness = 16;
            _dancerOuterGlow.Stroke = _lgbDancerOuterGlow;
            _dancerLayer.Children.Add(_dancerOuterGlow);

            _dancerInnerGlow.Data = _dancerGeo;
            _dancerInnerGlow.StrokeLineJoin = PenLineJoin.Round;
            _dancerInnerGlow.StrokeStartLineCap = PenLineCap.Round;
            _dancerInnerGlow.StrokeEndLineCap = PenLineCap.Round;
            _dancerInnerGlow.StrokeThickness = 8;
            _dancerInnerGlow.Stroke = _lgbDancerInnerGlow;
            _dancerLayer.Children.Add(_dancerInnerGlow);

            _dancerBody.Data = _dancerGeo;
            _dancerBody.StrokeLineJoin = PenLineJoin.Round;
            _dancerBody.StrokeStartLineCap = PenLineCap.Round;
            _dancerBody.StrokeEndLineCap = PenLineCap.Round;
            _dancerBody.StrokeThickness = 3.2;
            _dancerBody.Fill = Brushes.Transparent;
            _dancerBody.Stroke = _lgbDancerBody;
            _dancerLayer.Children.Add(_dancerBody);

            _dancerHeadG.Fill = _rgbDancerHeadG;
            _dancerLayer.Children.Add(_dancerHeadG);

            _dancerHead.Fill = Brushes.Transparent;
            _dancerHead.StrokeThickness = 2.6;
            _dancerHead.Stroke = _scbDancerHead;
            _dancerLayer.Children.Add(_dancerHead);

            _dancerVisor.StrokeThickness = 2.0;
            _dancerVisor.StrokeStartLineCap = PenLineCap.Round;
            _dancerVisor.StrokeEndLineCap = PenLineCap.Round;
            _dancerVisor.Stroke = _scbDancerVisor;
            _dancerLayer.Children.Add(_dancerVisor);

            for (int i = 0; i < _dParticleBrushes.Length; i++)
                _dParticleBrushes[i] = new SolidColorBrush();

            _dancerJointsInitialized = false;
        }

        private void BuildMagmaFlow()
        {
            for (int i = 0; i < MagmaLineCount; i++)
            {
                _magmaFillPts[i] = new PointCollection(MagmaPts + 2);
                _magmaPoints[i] = new PointCollection(MagmaPts);

                _lgbMagmaFill[i] = MakeLgb3(new Point(0, 0), new Point(0, 1), 0.25);
                var fill = new Polygon { Fill = _lgbMagmaFill[i] };
                _magmaLayer.Children.Add(fill);
                _magmaFills[i] = fill;

                _lgbMagmaGlow[i] = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);
                var glow = new Polyline
                {
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Stroke = _lgbMagmaGlow[i],
                };
                _magmaLayer.Children.Add(glow);
                _magmaGlows[i] = glow;

                _lgbMagma[i] = MakeLgb3(new Point(0, 0), new Point(1, 0), 0.5);
                var pl = new Polyline
                {
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Stroke = _lgbMagma[i],
                };
                _magmaLayer.Children.Add(pl);
                _magmaLines[i] = pl;
            }
        }

        // ─── Режим ───────────────────────────────────────────────────────────────
        private void CycleMode()
        {
            _mode = (VisualizerMode)(((int)_mode + 1) % Enum.GetValues<VisualizerMode>().Length);
            _modeLabel.Text = ModeName(_mode);
            ApplyModeVisibility();
            ModeChanged?.Invoke(_mode);
        }

        private static string ModeName(VisualizerMode m) => m switch
        {
            VisualizerMode.SpectrumBars => "PRO SPECTRUM",
            VisualizerMode.SpectrumRings => "ORBITAL RINGS",
            VisualizerMode.Aurora => "AURORA BOREALIS",
            VisualizerMode.LiquidWave => "LIQUID SILK",
            VisualizerMode.RibbonWaves => "3D RIBBONS",
            VisualizerMode.CircleEQ => "SOLAR CORONA",
            VisualizerMode.DancerSpectrum => "✦ CYBER STAGE ✦",
            VisualizerMode.MagmaFlow => "🔥 MAGMA FLOW",
            _ => "",
        };

        private void ApplyModeVisibility()
        {
            static Visibility V(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

            _barsLayer.Visibility = V(_mode == VisualizerMode.SpectrumBars);
            _ringsLayer.Visibility = V(_mode == VisualizerMode.SpectrumRings);
            _auroraLayer.Visibility = V(_mode == VisualizerMode.Aurora);
            _liquidLayer.Visibility = V(_mode == VisualizerMode.LiquidWave);
            _ribbonLayer.Visibility = V(_mode == VisualizerMode.RibbonWaves);
            _circleLayer.Visibility = V(_mode == VisualizerMode.CircleEQ);
            _dancerLayer.Visibility = V(_mode == VisualizerMode.DancerSpectrum);
            _magmaLayer.Visibility = V(_mode == VisualizerMode.MagmaFlow);

            if (_mode != VisualizerMode.DancerSpectrum && _dancerBuilt)
            {
                foreach (var p in _dParticles)
                {
                    if (p.El != null) _dancerLayer.Children.Remove(p.El);
                }
                _dParticles.Clear();
                _dancerJointsInitialized = false;
            }
        }

        // ─── Fullscreen ───────────────────────────────────────────────────────────
        private void ToggleFullscreen()
        {
            if (!_fullscreen)
            {
                _prevState = WindowState;
                if (WindowState == WindowState.Normal)
                {
                    _prevLeft = Left;
                    _prevTop = Top;
                    _prevWidth = double.IsFinite(Width) && Width > 0 ? Width : ActualWidth;
                    _prevHeight = double.IsFinite(Height) && Height > 0 ? Height : ActualHeight;
                }
                else
                {
                    _prevLeft = RestoreBounds.Left;
                    _prevTop = RestoreBounds.Top;
                    _prevWidth = RestoreBounds.Width;
                    _prevHeight = RestoreBounds.Height;
                }

                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(monitor, ref mi))
                    return;

                var src = PresentationSource.FromVisual(this);
                double dpi = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                if (dpi <= 0) dpi = 1.0;

                double mLeft = mi.rcMonitor.Left / dpi;
                double mTop = mi.rcMonitor.Top / dpi;
                double mWidth = (mi.rcMonitor.Right - mi.rcMonitor.Left) / dpi;
                double mHeight = (mi.rcMonitor.Bottom - mi.rcMonitor.Top) / dpi;

                WindowState = WindowState.Normal;
                ResizeMode = ResizeMode.NoResize;
                Topmost = true;
                Left = mLeft; Top = mTop; Width = mWidth; Height = mHeight;

                SetWindowPos(hwnd, HWND_TOP,
                    mi.rcMonitor.Left, mi.rcMonitor.Top,
                    mi.rcMonitor.Right - mi.rcMonitor.Left,
                    mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                    SWP_SHOWWINDOW);

                _fullscreen = true;
                SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
                _hideBarTimer.Stop();
                HideControlBar();
                Cursor = Cursors.None;
                _lastCursorX = int.MinValue;
                _lastCursorY = int.MinValue;
            }
            else
            {
                WindowState = WindowState.Normal;
                Topmost = false;
                ResizeMode = ResizeMode.CanResize;
                if (double.IsFinite(_prevLeft)) Left = _prevLeft;
                if (double.IsFinite(_prevTop)) Top = _prevTop;
                Width = double.IsFinite(_prevWidth) && _prevWidth >= MinWidth ? _prevWidth : DefaultWindowWidth;
                Height = double.IsFinite(_prevHeight) && _prevHeight >= MinHeight ? _prevHeight : DefaultWindowHeight;

                WindowState = _prevState;
                _fullscreen = false;
                SetThreadExecutionState(ES_CONTINUOUS);
                Cursor = null;
                ShowControlBar();
                _hideBarTimer.Stop();
                _hideBarTimer.Start();
                _lastCursorX = int.MinValue;
                _lastCursorY = int.MinValue;
            }
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape: CloseOrHideVisualizer(); break;
                case Key.F11: ToggleFullscreen(); break;
                case Key.M: CycleMode(); break;
            }
        }

        private DateTime _lastRenderTime = DateTime.MinValue;
        private TimeSpan _lastRenderingTime = TimeSpan.Zero;
        private double _frameAccumulatorMs;
        private const double BaseFrameMs = 1000.0 / 60.0;
        private const double PlayingFrameMs = 1000.0 / 34.0;
        private const double WindowedFrameMs = 1000.0 / 34.0;
        private const double IdleFrameMs = 1000.0 / 15.0;

        private DispatcherTimer? _frameTimer;
        private DispatcherTimer FrameTimer
        {
            get
            {
                if (_frameTimer == null)
                {
                    _frameTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
                    _frameTimer.Tick += OnRender;
                }
                return _frameTimer;
            }
        }

        private double GetTargetFrameMs()
        {
            if (!_provider.IsPlaying) return IdleFrameMs;
            return _fullscreen ? PlayingFrameMs : WindowedFrameMs;
        }

        // ─── Главный цикл рендеринга ──────────────────────────────────────────────
        private void OnRender(object? sender, EventArgs e)
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            double targetFrameMs = GetTargetFrameMs();

            double elapsedMs;
            if (e is RenderingEventArgs re)
            {
                if (_lastRenderingTime == TimeSpan.Zero)
                {
                    elapsedMs = targetFrameMs;
                }
                else
                {
                    elapsedMs = (re.RenderingTime - _lastRenderingTime).TotalMilliseconds;
                    if (elapsedMs <= 0) return;
                }
                _lastRenderingTime = re.RenderingTime;
            }
            else
            {
                var now = DateTime.UtcNow;
                elapsedMs = _lastRenderTime == DateTime.MinValue
                    ? targetFrameMs
                    : (now - _lastRenderTime).TotalMilliseconds;
                _lastRenderTime = now;
            }

            _frameAccumulatorMs = Math.Min(_frameAccumulatorMs + elapsedMs, targetFrameMs * 4.0);
            if (_frameAccumulatorMs < targetFrameMs - 1.0) return;

            double frameMs = _frameAccumulatorMs;
            _frameAccumulatorMs = _frameAccumulatorMs >= targetFrameMs ? _frameAccumulatorMs % targetFrameMs : 0.0;

            double dt = Math.Min(frameMs / 1000.0, 0.1);
            _time += dt;

            double W = _sceneHost.ActualWidth;
            double H = _sceneHost.ActualHeight;
            if (W < 1 || H < 1) return;

            string title = _provider.CurrentTrackTitle;
            if (!string.Equals(title, _lastTrackText, StringComparison.Ordinal))
            {
                _lastTrackText = title;
                _trackLabel.Text = title;
            }

            string artist = (_provider.CurrentArtist ?? string.Empty).ToUpperInvariant();
            if (!string.Equals(artist, _lastArtistText, StringComparison.Ordinal))
            {
                _lastArtistText = artist;
                _artistLabel.Text = artist;
            }

            UpdateFft(dt);
            UpdateBackground();
            RenderAmbientMotes(W, H, dt);

            switch (_mode)
            {
                case VisualizerMode.SpectrumBars: RenderBars(W, H, dt); break;
                case VisualizerMode.SpectrumRings: RenderSpectrumRings(W, H); break;
                case VisualizerMode.Aurora: RenderAurora(W, H); break;
                case VisualizerMode.LiquidWave: RenderLiquidWave(W, H); break;
                case VisualizerMode.RibbonWaves: RenderRibbonWaves(W, H); break;
                case VisualizerMode.CircleEQ: RenderCircleEQ(W, H); break;
                case VisualizerMode.DancerSpectrum: RenderDancerSpectrum(W, H, dt); break;
                case VisualizerMode.MagmaFlow: RenderMagmaFlow(W, H); break;
            }
        }

        // ─── FFT + музыкальный сэмплинг ──────────────────────────────────────────
        private void UpdateFft(double dt)
        {
            var raw = _provider.GetFftData();
            bool active = _provider.IsPlaying && raw != null;
            int len = Math.Min(_smoothFft.Length, raw?.Length ?? 0);

            float frameScale = (float)Math.Clamp((dt * 1000.0) / BaseFrameMs, 0.25, 4.0);
            float riseKeep = MathF.Pow(0.20f, frameScale);
            float fallKeep = MathF.Pow(0.84f, frameScale);
            float peakKeep = MathF.Pow(0.980f, frameScale);

            for (int i = 0; i < _smoothFft.Length; i++)
            {
                float v = active && i < len && float.IsFinite(raw![i]) ? Math.Max(0f, raw[i]) : 0f;
                _smoothFft[i] = v > _smoothFft[i]
                    ? _smoothFft[i] * riseKeep + v * (1f - riseKeep)
                    : _smoothFft[i] * fallKeep + v * (1f - fallKeep);
                _peakFft[i] = Math.Max(_peakFft[i] * peakKeep, _smoothFft[i]);
            }

            _bassEnergy = BandEnergy(0, 6);
            _midEnergy = BandEnergy(6, 55);
            _highEnergy = BandEnergy(55, 180);

            _bassAvg += (_bassEnergy - _bassAvg) * (1f - MathF.Pow(0.93f, frameScale));
            float beatDelta = Math.Max(0f, _bassEnergy - _bassAvg * 1.12f);
            float targetBeat = Math.Clamp(beatDelta * 45f, 0f, 1f);
            _beatPulse = targetBeat > _beatPulse
                ? _beatPulse * 0.20f + targetBeat * 0.80f
                : _beatPulse * MathF.Pow(0.88f, frameScale);
        }

        private const int WaveKnots = 11;
        private readonly double[] _wave = new double[WaveKnots];
        private double _waveTime = -1;

        // Огибающая спектра по редким опорным точкам + сплайн Catmull-Rom: без изломов
        private double SampleWave(double x)
        {
            if (_waveTime != _time)
            {
                _waveTime = _time;
                for (int k = 0; k < WaveKnots; k++)
                {
                    double sum = 0;
                    for (int j = -3; j <= 3; j++)
                        sum += SampleFft((double)k / (WaveKnots - 1) + j * 0.022) * (4 - Math.Abs(j));
                    _wave[k] = sum / 16.0;
                }
            }

            double pos = Math.Clamp(x, 0.0, 1.0) * (WaveKnots - 1);
            int i = Math.Min((int)pos, WaveKnots - 2);
            double u = pos - i;
            double p0 = _wave[i == 0 ? 1 : i - 1], p1 = _wave[i], p2 = _wave[i + 1];
            double p3 = _wave[i + 2 < WaveKnots ? i + 2 : WaveKnots - 2];

            return 0.5 * (2 * p1 + (p2 - p0) * u
                + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u
                + (3 * p1 - p0 - 3 * p2 + p3) * u * u * u);
        }

        private float BandEnergy(int from, int to)
        {
            float s = 0;
            int e = Math.Min(to, _smoothFft.Length);
            for (int i = from; i < e; i++) s += _smoothFft[i];
            return s / Math.Max(1, e - from);
        }

        /// <summary>
        /// Сбалансированная музыкальная шкала (Bark-подобная кривая + мягкая компрессия),
        /// чтобы бас, вокал и ВЧ заполняли всю ширину равномерно без «пустого» правого края.
        /// </summary>
        private double SampleFft(double normFreq, double maxBin = 185.0)
        {
            double t = Math.Clamp(normFreq, 0.0, 1.0);
            double pos = t * 14.0 + Math.Pow(t, 2.25) * (maxBin - 14.0);
            int i0 = Math.Clamp((int)pos, 0, _smoothFft.Length - 2);
            double frac = pos - i0;
            double rawVal = _smoothFft[i0] * (1.0 - frac) + _smoothFft[i0 + 1] * frac;

            // Психоакустическая коррекция ВЧ + мягкий компрессор против одиночных «иголок»
            double weighted = rawVal * (1.0 + t * 2.8);
            return Math.Pow(Math.Max(0.0, weighted * 10.0), 0.72) * 0.14;
        }

        // ─── Фон (строго вертикальный — гарантированно без овала и треугольников) ─
        private void UpdateBackground()
        {
            float b = Math.Clamp(_bassEnergy * 35f + _beatPulse * 0.45f, 0f, 1f);
            float m = Math.Clamp(_midEnergy * 24f, 0f, 1f);

            if (_mode == VisualizerMode.MagmaFlow)
            {
                _bgBrush.GradientStops[0].Color = Color.FromRgb(0x04, 0x01, 0x01);
                _bgBrush.GradientStops[1].Color = Color.FromRgb(ClampByte(0x16 + b * 0x1A), ClampByte(0x03 + b * 0x06), 0x02);
                _bgBrush.GradientStops[2].Color = Color.FromRgb(0x03, 0x00, 0x00);
            }
            else if (_mode == VisualizerMode.Aurora)
            {
                _bgBrush.GradientStops[0].Color = Color.FromRgb(0x02, 0x04, 0x0A);
                _bgBrush.GradientStops[1].Color = Color.FromRgb(ClampByte(0x04 + b * 0x06), ClampByte(0x0B + m * 0x0F), ClampByte(0x14 + b * 0x10));
                _bgBrush.GradientStops[2].Color = Color.FromRgb(0x02, 0x03, 0x08);
            }
            else
            {
                _bgBrush.GradientStops[0].Color = Color.FromRgb(0x03, 0x04, 0x0B);
                _bgBrush.GradientStops[1].Color = Color.FromRgb(ClampByte(0x07 + b * 0x0C), ClampByte(0x09 + m * 0x08), ClampByte(0x16 + b * 0x16));
                _bgBrush.GradientStops[2].Color = Color.FromRgb(0x02, 0x02, 0x07);
            }
        }

        // ─── Тонкая звёздная пыль ────────────────────────────────────────────────
        private void RenderAmbientMotes(double W, double H, double dt)
        {
            bool magma = _mode == VisualizerMode.MagmaFlow;
            bool aurora = _mode == VisualizerMode.Aurora;
            double speedBoost = 1.0 + _bassEnergy * 16.0 + _beatPulse * 2.0;

            for (int p = 0; p < AmbientPaletteCount; p++)
            {
                double t = (double)p / AmbientPaletteCount;
                Color c = magma
                    ? HsvToColor(0.03 + t * 0.08, 0.90, 1.0)
                    : aurora
                        ? HsvToColor((0.44 + t * 0.25) % 1.0, 0.65, 1.0)
                        : HsvToColor((0.55 + t * 0.35 + _time * 0.02) % 1.0, 0.55, 1.0);
                _motePalettes[p].Color = c;
            }

            for (int i = 0; i < AmbientMoteCount; i++)
            {
                double vy = magma ? _moteVy[i] * 2.4 : _moteVy[i];
                _moteX[i] += _moteVx[i] * dt * speedBoost + Math.Sin(_time * 0.7 + _motePhase[i]) * dt * 0.004;
                _moteY[i] += vy * dt * speedBoost;

                if (_moteY[i] < -0.02)
                {
                    _moteY[i] = 1.02;
                    _moteX[i] = _rng.NextDouble();
                }
                if (_moteX[i] < -0.02) _moteX[i] += 1.04;
                if (_moteX[i] > 1.02) _moteX[i] -= 1.04;

                double pulse = 0.55 + 0.45 * Math.Sin(_time * 2.4 + _motePhase[i]);
                double sz = _moteSize[i];
                var el = _motes[i];
                el.Width = sz;
                el.Height = sz;
                el.Opacity = Math.Clamp((0.12 + _midEnergy * 1.2 + _beatPulse * 0.25) * pulse, 0.08, 0.48);
                Canvas.SetLeft(el, _moteX[i] * W - sz * 0.5);
                Canvas.SetTop(el, _moteY[i] * H - sz * 0.5);
            }
        }

        // ─── 1. PRO SPECTRUM (центрированный зеркальный анализатор) ─────────────
        private void RenderBars(double W, double H, double dt)
        {
            _barsScene.Resize(W, H);
            double max = _barsScene.BarSpan;
            double attack = 1.0 - Math.Exp(-dt / 0.022);
            double release = 1.0 - Math.Exp(-dt / 0.16);

            for (int i = 0; i < BarCount; i++)
            {
                double mag = SampleFft((double)i / (BarCount - 1));
                // мягкое насыщение вместо жёсткого обрезания пиков
                double target = max * 0.82 * Math.Tanh(mag * 4.8);
                _barH[i] += (target - _barH[i]) * (target > _barH[i] ? attack : release);

                if (_barH[i] >= _peakH[i])
                {
                    _peakH[i] = _barH[i];
                    _peakVel[i] = 0;
                    _peakHold[i] = 0.35;
                }
                else if (_peakHold[i] > 0) _peakHold[i] -= dt;
                else
                {
                    _peakVel[i] += max * 1.6 * dt;
                    _peakH[i] = Math.Max(_barH[i], _peakH[i] - _peakVel[i] * dt);
                }
            }
            _barsScene.Update(_barH, _peakH);
        }

        private void RenderSpectrumRings(double W, double H)
        {
            double cx = W * 0.5, cy = H * 0.5;
            double maxR = Math.Min(W, H) * 0.44;

            double coreR = maxR * (0.22 + _beatPulse * 0.14 + _bassEnergy * 0.18);
            _ringCoreOrb.Width = coreR * 2.0;
            _ringCoreOrb.Height = coreR * 2.0;
            Canvas.SetLeft(_ringCoreOrb, cx - coreR);
            Canvas.SetTop(_ringCoreOrb, cy - coreR);
            Color coreC = HsvToColor((0.58 + _time * 0.03) % 1.0, 0.72, 1.0);
            _rgbRingCore.GradientStops[0].Color = Color.FromArgb(ClampByte(165 + _beatPulse * 85), 255, 255, 255);
            _rgbRingCore.GradientStops[1].Color = Color.FromArgb(ClampByte(95 + _beatPulse * 85), coreC.R, coreC.G, coreC.B);
            _rgbRingCore.GradientStops[2].Color = Color.FromArgb(0, coreC.R, coreC.G, coreC.B);

            for (int i = 0; i < RingCount; i++)
            {
                double t = (double)i / (RingCount - 1);
                double mag = SampleFft(t, 175.0);

                double baseR = maxR * (0.14 + t * 0.80);
                double r = Math.Max(4.0, baseR
                    + mag * maxR * 0.18
                    + Math.Sin(_time * 1.4 - t * Math.PI * 2.0) * (_bassEnergy * maxR * 0.06 + _beatPulse * maxR * 0.03));

                double tilt = 0.84 + 0.16 * Math.Cos(_time * 0.65 + i * 0.28);
                double rx = r;
                double ry = Math.Max(3.0, r * tilt);

                _ringRotates[i].Angle = Math.Sin(_time * 0.35 + i * 0.2) * 18.0 + (i % 2 == 0 ? _time * 6.0 : -_time * 5.0);

                double hue = (0.52 + t * 0.38 + _time * 0.03) % 1.0;
                var col = HsvToColor(hue, 0.80, Math.Clamp(0.65 + mag * 1.4, 0.45, 1.0));
                byte al = ClampByte(45 + (1.0 - t * 0.35) * 120 + mag * 110);

                var glow = _ringGlows[i];
                double gw = rx * 2.0 + 16.0;
                double gh = ry * 2.0 + 16.0;
                glow.Width = gw; glow.Height = gh;
                Canvas.SetLeft(glow, cx - gw * 0.5);
                Canvas.SetTop(glow, cy - gh * 0.5);
                _scbRingGlows[i].Color = Color.FromArgb((byte)(al / 4), col.R, col.G, col.B);
                glow.StrokeThickness = 9.0 + mag * 12.0;

                var el = _rings[i];
                el.Width = rx * 2.0; el.Height = ry * 2.0;
                Canvas.SetLeft(el, cx - rx); Canvas.SetTop(el, cy - ry);
                _scbRings[i].Color = Color.FromArgb(al, col.R, col.G, col.B);
                el.StrokeThickness = 1.1 + mag * 3.6;
            }
        }

        // ─── 3. AURORA BOREALIS ──────────────────────────────────────────────────
        private void RenderAurora(double W, double H)
        {
            EnsureAurora();

            double bassBoost = 1.0 + _bassEnergy * 4.2 + _beatPulse * 0.55;
            double midBoost = 1.0 + _midEnergy * 3.2;

            for (int li = 0; li < AuroraLayerCount; li++)
            {
                double layerT = (double)li / (AuroraLayerCount - 1);
                double baseY = H * (0.36 + layerT * 0.40);
                double curtainH = H * (0.24 + (1.0 - layerT) * 0.20) * (0.88 + _bassEnergy * 1.2);
                double hue = (0.38 + layerT * 0.32 + Math.Sin(_time * 0.15 + li) * 0.04 + _time * 0.012) % 1.0;
                double amp = H * (0.030 + layerT * 0.050) * bassBoost;
                double freq = 1.4 + layerT * 1.9;
                double phase = _time * (0.28 + layerT * 0.30) + li * 1.15;

                var linePts = _auroraLinePts[li];
                var curtPts = _auroraCurtainPts[li];
                linePts.Clear();
                curtPts.Clear();

                for (int xi = 0; xi < AuroraPointCount; xi++)
                {
                    double t = (double)xi / (AuroraPointCount - 1);
                    double x = t * W;
                    double env = Math.Sin(t * Math.PI);
                    double fft = SampleWave(t) * H * 0.18 * midBoost;

                    double yBot = baseY
                        + Math.Sin(t * Math.PI * freq + phase) * amp
                        + Math.Sin(t * Math.PI * freq * 2.05 - phase * 1.3) * amp * 0.38
                        - fft * env;

                    linePts.Add(new Point(x, yBot));
                    curtPts.Add(new Point(x, yBot));
                }

                for (int xi = AuroraPointCount - 1; xi >= 0; xi--)
                {
                    double t = (double)xi / (AuroraPointCount - 1);
                    double rayMod = 0.72 + 0.28 * Math.Sin(t * Math.PI * 11.0 + _time * 1.1 + li * 1.7);
                    double edgeFade = 0.35 + 0.65 * Math.Sin(t * Math.PI);
                    double yTop = linePts[xi].Y - curtainH * rayMod * edgeFade;
                    curtPts.Add(new Point(linePts[xi].X, yTop));
                }

                Color colCore = HsvToColor(hue, 0.78, 1.0);
                Color colTop = HsvToColor((hue + 0.14) % 1.0, 0.85, 0.9);
                byte coreAlpha = ClampByte(75 + layerT * 90 + _bassEnergy * 80);
                byte curtAlpha = ClampByte(40 + (1.0 - layerT * 0.35) * 60 + _beatPulse * 35);

                var curtBrush = _lgbAuroraCurtain[li];
                curtBrush.GradientStops[0].Color = Color.FromArgb(0, colTop.R, colTop.G, colTop.B);
                curtBrush.GradientStops[1].Color = Color.FromArgb((byte)(curtAlpha / 2), colTop.R, colTop.G, colTop.B);
                curtBrush.GradientStops[2].Color = Color.FromArgb(curtAlpha, colCore.R, colCore.G, colCore.B);
                _auroraCurtains[li].Points = curtPts;

                _auroraGlowLines[li].Points = linePts;
                _scbAuroraGlow[li].Color = Color.FromArgb((byte)(coreAlpha / 3), colCore.R, colCore.G, colCore.B);
                _auroraGlowLines[li].StrokeThickness = 8.0 + layerT * 6.0 + _bassEnergy * 6.0;

                _auroraCoreLines[li].Points = linePts;
                _scbAuroraCore[li].Color = Color.FromArgb(coreAlpha,
                    ClampByte(colCore.R + 40), ClampByte(colCore.G + 40), ClampByte(colCore.B + 40));
                _auroraCoreLines[li].StrokeThickness = 1.6 + layerT * 1.4;
            }
        }

        // ─── 4. LIQUID SILK ───────────────────────────────────────────────────────
        private void RenderLiquidWave(double W, double H)
        {
            for (int li = 0; li < LiquidWaveCount; li++)
            {
                double layerT = (double)li / (LiquidWaveCount - 1);
                double baseY = H * (0.30 + layerT * 0.44);
                double hue = (0.50 + layerT * 0.38 + _time * 0.025) % 1.0;
                double amp = H * (0.038 + layerT * 0.068) * (1.0 + _bassEnergy * 3.8 + _beatPulse * 0.45);
                double freq = 1.2 + layerT * 1.9;
                double phase = _time * (0.45 + layerT * 0.48) + li * 1.15;
                double fftAmp = H * 0.19 * (1.0 + _midEnergy * 2.8);

                var pts = _liquidPoints[li];
                var fillPts = _liquidFillPts[li];
                pts.Clear();
                fillPts.Clear();

                for (int xi = 0; xi < LiquidWavePts; xi++)
                {
                    double t = (double)xi / (LiquidWavePts - 1);
                    double x = t * W;
                    double env = Math.Sin(t * Math.PI);
                    double fft = SampleWave(Math.Abs(t * 2.0 - 1.0));

                    double y = baseY
                        + Math.Sin(t * Math.PI * freq + phase) * amp
                        + Math.Sin(t * Math.PI * freq * 2.15 - phase * 1.35) * amp * 0.35
                        - fft * fftAmp * env;

                    var pt = new Point(x, y);
                    pts.Add(pt);
                    fillPts.Add(pt);
                }

                fillPts.Add(new Point(W, H + 4));
                fillPts.Add(new Point(0, H + 4));

                Color col1 = HsvToColor(hue, 0.84, 1.0);
                Color col2 = HsvToColor((hue + 0.14) % 1.0, 0.80, 0.95);
                byte lineAlpha = ClampByte(95 + layerT * 125 + _beatPulse * 35);
                byte fillAlpha = ClampByte(30 + layerT * 42 + _bassEnergy * 32);

                var lgbFill = _lgbLiquidFill[li];
                lgbFill.GradientStops[0].Color = Color.FromArgb(fillAlpha, col1.R, col1.G, col1.B);
                lgbFill.GradientStops[1].Color = Color.FromArgb((byte)(fillAlpha * 0.45), col2.R, col2.G, col2.B);
                lgbFill.GradientStops[2].Color = Color.FromArgb(0, col2.R, col2.G, col2.B);
                _liquidFills[li].Points = fillPts;

                var lgbGlow = _lgbLiquidGlow[li];
                lgbGlow.GradientStops[0].Color = Color.FromArgb(14, col1.R, col1.G, col1.B);
                lgbGlow.GradientStops[1].Color = Color.FromArgb((byte)(lineAlpha * 0.35), col2.R, col2.G, col2.B);
                lgbGlow.GradientStops[2].Color = Color.FromArgb(14, col1.R, col1.G, col1.B);
                _liquidGlows[li].Points = pts;
                _liquidGlows[li].StrokeThickness = 7.0 + layerT * 7.0 + _bassEnergy * 5.0;

                var lgbLine = _lgbLiquid[li];
                lgbLine.GradientStops[0].Color = Color.FromArgb((byte)(lineAlpha * 0.50), col1.R, col1.G, col1.B);
                lgbLine.GradientStops[1].Color = Color.FromArgb(lineAlpha,
                    ClampByte(col2.R + 45), ClampByte(col2.G + 45), ClampByte(col2.B + 45));
                lgbLine.GradientStops[2].Color = Color.FromArgb((byte)(lineAlpha * 0.50), col1.R, col1.G, col1.B);
                _liquidLines[li].Points = pts;
                _liquidLines[li].StrokeThickness = 1.5 + layerT * 1.8;
            }
        }

        // ─── 5. 3D RIBBONS ────────────────────────────────────────────────────────
        private void RenderRibbonWaves(double W, double H)
        {
            for (int li = 0; li < RibbonCount; li++)
            {
                double layerT = (double)li / (RibbonCount - 1);
                double baseY = H * (0.20 + layerT * 0.60);
                double baseHue = (0.50 + layerT * 0.38 + _time * 0.022) % 1.0;
                double amp = H * (0.034 + layerT * 0.062) * (1.0 + _bassEnergy * 3.8 + _beatPulse * 0.45);
                double freq = 1.15 + layerT * 2.0;
                double phase = _time * (0.34 + layerT * 0.40) + li * 0.85;
                double fftAmp = H * 0.17 * (1.0 + _midEnergy * 2.8);
                double ribbonMaxThick = H * (0.026 + layerT * 0.028) * (1.0 + _bassEnergy * 1.8);

                var topPts = _ribbonPoints[li];
                var bandPts = _ribbonBandPts[li];
                topPts.Clear();
                bandPts.Clear();

                for (int xi = 0; xi < RibbonPts; xi++)
                {
                    double t = (double)xi / (RibbonPts - 1);
                    double x = t * W;
                    double env = Math.Sin(t * Math.PI);
                    double fft = SampleWave(t * 0.85 + 0.05);

                    double centerY = baseY
                        + Math.Sin(t * Math.PI * freq + phase) * amp
                        + Math.Sin(t * Math.PI * freq * 2.05 - phase * 1.35) * amp * 0.34
                        + Math.Sin(t * Math.PI * freq * 0.55 + phase * 0.65) * amp * 0.20
                        - fft * fftAmp * env;

                    double twist = 0.22 + 0.78 * Math.Abs(Math.Sin(t * Math.PI * (1.2 + layerT * 0.8) + phase * 0.75));
                    double halfThick = ribbonMaxThick * twist * (0.45 + 0.55 * env);

                    topPts.Add(new Point(x, centerY - halfThick));
                    bandPts.Add(new Point(x, centerY - halfThick));
                }

                for (int xi = RibbonPts - 1; xi >= 0; xi--)
                {
                    double t = (double)xi / (RibbonPts - 1);
                    double env = Math.Sin(t * Math.PI);
                    double twist = 0.22 + 0.78 * Math.Abs(Math.Sin(t * Math.PI * (1.2 + layerT * 0.8) + phase * 0.75));
                    double halfThick = ribbonMaxThick * twist * (0.45 + 0.55 * env);
                    bandPts.Add(new Point(topPts[xi].X, topPts[xi].Y + halfThick * 2.0));
                }

                Color colL = HsvToColor(baseHue, 0.86, 1.0);
                Color colM = HsvToColor((baseHue + 0.12) % 1.0, 0.80, 1.0);
                Color colR = HsvToColor((baseHue + 0.24) % 1.0, 0.86, 0.95);

                byte bandAlpha = ClampByte(32 + layerT * 58 + _beatPulse * 35);
                byte edgeAlpha = ClampByte(75 + layerT * 135 + _beatPulse * 45);

                var lgbBand = _lgbRibbonBand[li];
                lgbBand.GradientStops[0].Color = Color.FromArgb((byte)(bandAlpha * 0.30), colL.R, colL.G, colL.B);
                lgbBand.GradientStops[1].Color = Color.FromArgb(bandAlpha, colM.R, colM.G, colM.B);
                lgbBand.GradientStops[2].Color = Color.FromArgb((byte)(bandAlpha * 0.30), colR.R, colR.G, colR.B);
                _ribbonBands[li].Points = bandPts;

                var lgbGlow = _lgbRibbonGlow[li];
                lgbGlow.GradientStops[0].Color = Color.FromArgb(14, colL.R, colL.G, colL.B);
                lgbGlow.GradientStops[1].Color = Color.FromArgb((byte)(edgeAlpha * 0.35), colM.R, colM.G, colM.B);
                lgbGlow.GradientStops[2].Color = Color.FromArgb(14, colR.R, colR.G, colR.B);
                _ribbonGlows[li].Points = topPts;
                _ribbonGlows[li].StrokeThickness = 6.5 + layerT * 6.0 + _bassEnergy * 4.5;

                var lgbCore = _lgbRibbon[li];
                lgbCore.GradientStops[0].Color = Color.FromArgb((byte)(edgeAlpha * 0.45), colL.R, colL.G, colL.B);
                lgbCore.GradientStops[1].Color = Color.FromArgb(edgeAlpha,
                    ClampByte(colM.R + 40), ClampByte(colM.G + 40), ClampByte(colM.B + 40));
                lgbCore.GradientStops[2].Color = Color.FromArgb((byte)(edgeAlpha * 0.45), colR.R, colR.G, colR.B);
                _ribbonLines[li].Points = topPts;
                _ribbonLines[li].StrokeThickness = 1.3 + layerT * 1.6;
            }
        }

        // ─── 6. SOLAR CORONA (CircleEQ) ───────────────────────────────────────────
        private void RenderCircleEQ(double W, double H)
        {
            double cx = W * 0.5;
            double cy = H * 0.5;
            double minDim = Math.Min(W, H);
            double baseR = minDim * (0.24 + _beatPulse * 0.022);
            double maxBarL = minDim * 0.22;
            double rotOffset = _time * 0.14;

            _circCoronaPts.Clear();

            for (int i = 0; i < CircleBarCount; i++)
            {
                double t = (double)i / CircleBarCount;
                double angle = t * Math.PI * 2.0 - Math.PI * 0.5 + rotOffset;

                double foldT = 1.0 - Math.Abs(2.0 * t - 1.0);
                double mag = SampleFft(foldT, 180.0);

                double targetH = Math.Clamp(mag * maxBarL * 2.8, 2.0, maxBarL);
                _circBarH[i] = _circBarH[i] < targetH
                    ? _circBarH[i] * 0.20 + targetH * 0.80
                    : _circBarH[i] * 0.84 + targetH * 0.16;
                double barLen = Math.Max(2.0, _circBarH[i]);

                double cosA = Math.Cos(angle);
                double sinA = Math.Sin(angle);
                double innerR = baseR;
                double outerR = baseR + barLen;

                double x1 = cx + cosA * innerR;
                double y1 = cy + sinA * innerR;
                double x2 = cx + cosA * outerR;
                double y2 = cy + sinA * outerR;

                _circCoronaPts.Add(new Point(x2, y2));

                double hue = (0.50 + foldT * 0.40 + _time * 0.03) % 1.0;
                double energy = Math.Clamp(barLen / maxBarL, 0.0, 1.0);
                var col = HsvToColor(hue, 0.82, Math.Clamp(0.65 + energy * 0.45, 0.45, 1.0));
                byte al = ClampByte(110 + energy * 145);

                var glow = _circBarGlows[i];
                glow.X1 = x1; glow.Y1 = y1; glow.X2 = x2; glow.Y2 = y2;
                _scbCircBarGlows[i].Color = Color.FromArgb((byte)(al / 4), col.R, col.G, col.B);
                glow.StrokeThickness = 5.5 + energy * 4.5;

                var ln = _circBars[i];
                ln.X1 = x1; ln.Y1 = y1; ln.X2 = x2; ln.Y2 = y2;
                _scbCircBars[i].Color = Color.FromArgb(al, col.R, col.G, col.B);
                ln.StrokeThickness = 1.6 + energy * 2.2;
            }

            if (_circCoronaPts.Count > 0)
                _circCoronaPts.Add(_circCoronaPts[0]);

            Color coronaCol = HsvToColor((0.56 + _time * 0.03) % 1.0, 0.80, 1.0);
            _circCoronaFill.Points = _circCoronaPts;
            _rgbCircCorona.GradientStops[0].Color = Color.FromArgb(0, coronaCol.R, coronaCol.G, coronaCol.B);
            _rgbCircCorona.GradientStops[1].Color = Color.FromArgb(ClampByte(16 + _beatPulse * 30), coronaCol.R, coronaCol.G, coronaCol.B);
            _rgbCircCorona.GradientStops[2].Color = Color.FromArgb(ClampByte(40 + _beatPulse * 50), coronaCol.R, coronaCol.G, coronaCol.B);

            _circCoronaLine.Points = _circCoronaPts;
            _scbCircCoronaLine.Color = Color.FromArgb(ClampByte(95 + _beatPulse * 115),
                ClampByte(coronaCol.R + 40), ClampByte(coronaCol.G + 40), ClampByte(coronaCol.B + 40));

            double[] ringR = { baseR * 0.68, baseR * 0.99, baseR + maxBarL * 0.48, baseR + maxBarL * 0.92 };
            for (int ri = 0; ri < CircleRingLines; ri++)
            {
                double r = Math.Max(4.0, ringR[ri] + Math.Sin(_time * 1.6 + ri * 1.1) * _bassEnergy * baseR * 0.05);
                double hue = (0.52 + ri * 0.14 + _time * 0.03) % 1.0;
                var col = HsvToColor(hue, 0.80, 0.95);
                byte al = ClampByte(55 + ri * 28 + _beatPulse * 90);

                var glow = _circRingGlows[ri];
                glow.Width = r * 2.0 + 14.0; glow.Height = r * 2.0 + 14.0;
                Canvas.SetLeft(glow, cx - r - 7.0); Canvas.SetTop(glow, cy - r - 7.0);
                _scbCircRingGlows[ri].Color = Color.FromArgb((byte)(al / 3), col.R, col.G, col.B);
                glow.StrokeThickness = 8.0 + _bassEnergy * 8.0;

                var ring = _circRings[ri];
                ring.Width = r * 2.0; ring.Height = r * 2.0;
                Canvas.SetLeft(ring, cx - r); Canvas.SetTop(ring, cy - r);
                _scbCircRings[ri].Color = Color.FromArgb(al, col.R, col.G, col.B);
                ring.StrokeThickness = 1.0 + _beatPulse * 1.6;
            }

            double cr = baseR * (0.50 + _beatPulse * 0.20 + _bassEnergy * 0.12);
            _circCenter.Width = cr * 2.0; _circCenter.Height = cr * 2.0;
            Canvas.SetLeft(_circCenter, cx - cr); Canvas.SetTop(_circCenter, cy - cr);
            Color cCol = HsvToColor((0.58 + _time * 0.04) % 1.0, 0.72, 1.0);
            _rgbCircCenter.GradientStops[0].Color = Color.FromArgb(ClampByte(175 + _beatPulse * 75), 255, 255, 255);
            _rgbCircCenter.GradientStops[1].Color = Color.FromArgb(ClampByte(105 + _bassEnergy * 95), cCol.R, cCol.G, cCol.B);
            _rgbCircCenter.GradientStops[2].Color = Color.FromArgb(0, cCol.R, cCol.G, cCol.B);
        }

        // ─── 7. CYBER STAGE (DancerSpectrum) ──────────────────────────────────────
        private void RenderDancerSpectrum(double W, double H, double dt)
        {
            if (!_dancerBuilt) BuildDancerSpectrum();

            double cx = W * 0.5;
            double cy = H * 0.70;
            double edgePad = Math.Max(14.0, W * 0.02);
            double specW = Math.Max(40.0, W * 0.28 - edgePad);
            double dancerCx = cx;
            double stageFloor = H - 6.0;
            double maxUpH = H * 0.46;
            double maxRefH = H * 0.16;
            double hueShift = (_time * 0.022) % 1.0;

            // ─── СПЕКТР СЛЕВА И СПРАВА (центрирован по горизонту сцены с отражением) ──
            double gap = 1.6;
            double barW = Math.Max(1.8, (specW - gap * (DancerBarCount - 1)) / DancerBarCount);

            for (int i = 0; i < DancerBarCount; i++)
            {
                double t = (double)i / (DancerBarCount - 1);
                _dBarRawL[i] = Math.Clamp(SampleFft(0.85 - t * 0.85, 160.0) * maxUpH * 4.0, 2.0, maxUpH);
                _dBarRawR[i] = Math.Clamp(SampleFft(t * 0.85, 160.0) * maxUpH * 4.0, 2.0, maxUpH);
            }

            // Левый фланг (высокие -> бас ближе к танцору)
            _dAreaPtsL.Clear();
            _dAreaPtsL.Add(new Point(edgePad, stageFloor));
            for (int i = 0; i < DancerBarCount; i++)
            {
                double target = _dBarRawL[Math.Max(0, i - 1)] * 0.2 + _dBarRawL[i] * 0.6 + _dBarRawL[Math.Min(DancerBarCount - 1, i + 1)] * 0.2;
                _dBarHL[i] = _dBarHL[i] < target ? _dBarHL[i] * 0.20 + target * 0.80 : _dBarHL[i] * 0.84 + target * 0.16;
                double bh = Math.Max(2.0, _dBarHL[i]);
                double t = (double)i / (DancerBarCount - 1);
                double x = edgePad + i * (barW + gap);
                double energy = Math.Clamp(bh / maxUpH, 0.0, 1.0);

                double barHue = (0.50 + t * 0.18 + hueShift) % 1.0;
                Color cBot = HsvToColor(barHue, 0.88, 0.30);
                Color cTop = HsvToColor((barHue + 0.06) % 1.0, 0.80, 1.0);
                _lgbDBarsL[i].GradientStops[0].Color = cBot;
                _lgbDBarsL[i].GradientStops[1].Color = cTop;

                var bar = _dBarsL[i];
                bar.Width = barW; bar.Height = bh;
                Canvas.SetLeft(bar, x); Canvas.SetTop(bar, stageFloor - bh);
                bar.Opacity = Math.Clamp(0.62 + energy * 0.38, 0.5, 1.0);

                double mh = Math.Min(bh * 0.38, maxRefH);
                var mir = _dMirrorsL[i];
                mir.Width = barW; mir.Height = Math.Max(2.0, mh);
                Canvas.SetLeft(mir, x); Canvas.SetTop(mir, stageFloor + 2.0);
                _lgbDMirrorsL[i].GradientStops[0].Color = Color.FromArgb(ClampByte(60 + energy * 55), cTop.R, cTop.G, cTop.B);
                _lgbDMirrorsL[i].GradientStops[1].Color = Color.FromArgb(0, cBot.R, cBot.G, cBot.B);

                _dAreaPtsL.Add(new Point(x + barW * 0.5, stageFloor - bh));
            }
            _dAreaPtsL.Add(new Point(edgePad + specW, stageFloor));
            _dAreaL.Points = _dAreaPtsL;
            Color cLA = HsvToColor((0.56 + hueShift) % 1.0, 0.85, 1.0);
            _lgbDAreaL.GradientStops[0].Color = Color.FromArgb(ClampByte(28 + _bassEnergy * 55), cLA.R, cLA.G, cLA.B);
            _lgbDAreaL.GradientStops[1].Color = Color.FromArgb(0, cLA.R, cLA.G, cLA.B);

            // Правый фланг (бас от танцора -> высокие к правому краю)
            double offsetX = W - edgePad - specW;
            _dAreaPtsR.Clear();
            _dAreaPtsR.Add(new Point(offsetX, stageFloor));
            for (int i = 0; i < DancerBarCount; i++)
            {
                double target = _dBarRawR[Math.Max(0, i - 1)] * 0.2 + _dBarRawR[i] * 0.6 + _dBarRawR[Math.Min(DancerBarCount - 1, i + 1)] * 0.2;
                _dBarHR[i] = _dBarHR[i] < target ? _dBarHR[i] * 0.20 + target * 0.80 : _dBarHR[i] * 0.84 + target * 0.16;
                double bh = Math.Max(2.0, _dBarHR[i]);
                double t = (double)i / (DancerBarCount - 1);
                double x = offsetX + i * (barW + gap);
                double energy = Math.Clamp(bh / maxUpH, 0.0, 1.0);

                double barHue = (0.68 + t * 0.20 + hueShift) % 1.0;
                Color cBot = HsvToColor(barHue, 0.88, 0.30);
                Color cTop = HsvToColor((barHue + 0.06) % 1.0, 0.80, 1.0);
                _lgbDBarsR[i].GradientStops[0].Color = cBot;
                _lgbDBarsR[i].GradientStops[1].Color = cTop;

                var bar = _dBarsR[i];
                bar.Width = barW; bar.Height = bh;
                Canvas.SetLeft(bar, x); Canvas.SetTop(bar, stageFloor - bh);
                bar.Opacity = Math.Clamp(0.62 + energy * 0.38, 0.5, 1.0);

                double mh = Math.Min(bh * 0.38, maxRefH);
                var mir = _dMirrorsR[i];
                mir.Width = barW; mir.Height = Math.Max(2.0, mh);
                Canvas.SetLeft(mir, x); Canvas.SetTop(mir, stageFloor + 2.0);
                _lgbDMirrorsR[i].GradientStops[0].Color = Color.FromArgb(ClampByte(60 + energy * 55), cTop.R, cTop.G, cTop.B);
                _lgbDMirrorsR[i].GradientStops[1].Color = Color.FromArgb(0, cBot.R, cBot.G, cBot.B);

                _dAreaPtsR.Add(new Point(x + barW * 0.5, stageFloor - bh));
            }
            _dAreaPtsR.Add(new Point(W - edgePad, stageFloor));
            _dAreaR.Points = _dAreaPtsR;
            Color cRA = HsvToColor((0.76 + hueShift) % 1.0, 0.85, 1.0);
            _lgbDAreaR.GradientStops[0].Color = Color.FromArgb(ClampByte(28 + _midEnergy * 65), cRA.R, cRA.G, cRA.B);
            _lgbDAreaR.GradientStops[1].Color = Color.FromArgb(0, cRA.R, cRA.G, cRA.B);

            // Горизонтальная линия сцены
            _dancerStageHorizon.X1 = edgePad * 0.5; _dancerStageHorizon.Y1 = stageFloor + 0.5;
            _dancerStageHorizon.X2 = W - edgePad * 0.5; _dancerStageHorizon.Y2 = stageFloor + 0.5;
            _lgbStageHorizon.GradientStops[0].Color = Color.FromArgb(0, cLA.R, cLA.G, cLA.B);
            _lgbStageHorizon.GradientStops[1].Color = Color.FromArgb(ClampByte(120 + _beatPulse * 110), 210, 225, 255);
            _lgbStageHorizon.GradientStops[2].Color = Color.FromArgb(0, cRA.R, cRA.G, cRA.B);

            // Объёмные концертные лучи позади танцора (вместо радиальных спиц)
            double dancerHue = (0.55 + _time * 0.04) % 1.0;
            for (int b = 0; b < _dancerBeams.Length; b++)
            {
                double bt = (b - 1.5) / 1.5;
                double swayAng = bt * 0.52 + Math.Sin(_time * 0.9 + b * 1.1) * 0.16;
                double topX = dancerCx + Math.Sin(swayAng) * W * 0.34;
                double spread = W * (0.045 + _beatPulse * 0.025);

                var pts = _beamPts[b];
                pts.Clear();
                pts.Add(new Point(dancerCx + bt * 12.0, stageFloor + 8.0));
                pts.Add(new Point(topX - spread, 0));
                pts.Add(new Point(topX + spread, 0));
                _dancerBeams[b].Points = pts;

                Color bc = HsvToColor((dancerHue + b * 0.08) % 1.0, 0.80, 1.0);
                byte ba = ClampByte(18 + _bassEnergy * 45 + _beatPulse * 28);
                _lgbBeams[b].GradientStops[0].Color = Color.FromArgb(ba, bc.R, bc.G, bc.B);
                _lgbBeams[b].GradientStops[1].Color = Color.FromArgb(0, bc.R, bc.G, bc.B);
            }

            // ─── КИНЕМАТИКА И СИЛУЭТ ТАНЦОРА ────────────────────────────────────
            double bodyScale = Math.Min(W * 0.34, H * 0.45);
            double headR = bodyScale * 0.092;
            double torsoLen = bodyScale * 0.28;
            double armLen = bodyScale * 0.26;
            double legLen = bodyScale * 0.33;

            _posePhase += dt * (2.6 + _bassEnergy * 24.0 + _midEnergy * 10.0 + _beatPulse * 2.4);

            double sway = Math.Sin(_posePhase * 0.72) * 0.20;
            double grooveBounce = Math.Abs(Math.Sin(_posePhase * 1.44)) * bodyScale * (0.032 + _beatPulse * 0.042);
            double neckX = dancerCx + sway * bodyScale * 0.14;
            double neckY = cy - bodyScale * 0.08 - grooveBounce;

            _jointX[0] = neckX;
            _jointY[0] = neckY;

            double hipX = dancerCx - sway * bodyScale * 0.10;
            double hipY = neckY + torsoLen;

            double shoulderTilt = Math.Sin(_posePhase * 0.9) * bodyScale * 0.030;
            double shoulderSpread = bodyScale * 0.155 + Math.Sin(_posePhase * 0.7) * bodyScale * 0.02;
            _jointX[1] = _jointX[0] - shoulderSpread;
            _jointY[1] = _jointY[0] + bodyScale * 0.035 + shoulderTilt;
            _jointX[2] = _jointX[0] + shoulderSpread;
            _jointY[2] = _jointY[0] + bodyScale * 0.035 - shoulderTilt;

            double armPhase = _posePhase * 1.05;
            double arm1Ang = Math.Sin(armPhase) * 0.95 + Math.Sin(armPhase * 1.7) * 0.30 - 0.55;
            double arm2Ang = Math.Sin(armPhase + Math.PI) * 0.95 + 0.55;

            _jointX[3] = _jointX[1] + Math.Cos(Math.PI + arm1Ang) * armLen * 0.48;
            _jointY[3] = _jointY[1] + Math.Sin(Math.PI + arm1Ang) * armLen * 0.48;
            _jointX[5] = _jointX[3] + Math.Cos(Math.PI + arm1Ang - 0.65 + Math.Sin(_posePhase * 1.35) * 0.55) * armLen * 0.52;
            _jointY[5] = _jointY[3] + Math.Sin(Math.PI + arm1Ang - 0.65 + Math.Sin(_posePhase * 1.35) * 0.55) * armLen * 0.52;

            _jointX[4] = _jointX[2] + Math.Cos(arm2Ang) * armLen * 0.48;
            _jointY[4] = _jointY[2] + Math.Sin(arm2Ang) * armLen * 0.48;
            _jointX[6] = _jointX[4] + Math.Cos(arm2Ang + 0.65 + Math.Sin(_posePhase * 1.45) * 0.55) * armLen * 0.52;
            _jointY[6] = _jointY[4] + Math.Sin(arm2Ang + 0.65 + Math.Sin(_posePhase * 1.45) * 0.55) * armLen * 0.52;

            double legPhase = _posePhase * 1.15;
            double hipTilt = -shoulderTilt * 0.6;
            _jointX[7] = hipX - bodyScale * 0.080;
            _jointY[7] = hipY - bodyScale * 0.015 + hipTilt;
            _jointX[8] = hipX + bodyScale * 0.080;
            _jointY[8] = hipY - bodyScale * 0.015 - hipTilt;

            double legAng1 = Math.Sin(legPhase) * 0.45 + 0.14;
            double legAng2 = Math.Sin(legPhase + Math.PI) * 0.45 - 0.14;
            _jointX[9] = _jointX[7] - Math.Sin(legAng1) * legLen * 0.50;
            _jointY[9] = _jointY[7] + Math.Cos(legAng1) * legLen * 0.50;
            _jointX[10] = _jointX[8] - Math.Sin(legAng2) * legLen * 0.50;
            _jointY[10] = _jointY[8] + Math.Cos(legAng2) * legLen * 0.50;

            _jointX[11] = _jointX[9] - Math.Sin(legAng1 * 0.4) * legLen * 0.52;
            _jointY[11] = _jointY[9] + Math.Cos(legAng1 * 0.4) * legLen * 0.52;
            _jointX[12] = _jointX[10] - Math.Sin(legAng2 * 0.4) * legLen * 0.52;
            _jointY[12] = _jointY[10] + Math.Cos(legAng2 * 0.4) * legLen * 0.52;

            if (!_dancerJointsInitialized)
            {
                _dancerJointsInitialized = true;
                for (int j = 0; j < 13; j++)
                {
                    _jointX2[j] = _jointX[j];
                    _jointY2[j] = _jointY[j];
                }
            }
            else
            {
                double lerp = Math.Clamp(dt * 18.0, 0.15, 0.55);
                for (int j = 0; j < 13; j++)
                {
                    _jointX2[j] = _jointX2[j] * (1.0 - lerp) + _jointX[j] * lerp;
                    _jointY2[j] = _jointY2[j] * (1.0 - lerp) + _jointY[j] * lerp;
                }
            }

            var dancerCol = HsvToColor(dancerHue, 0.82, 1.0);
            var dancerCol2 = HsvToColor((dancerHue + 0.18) % 1.0, 0.88, 1.0);
            byte dancerAlpha = ClampByte(210 + _beatPulse * 45);

            double waistX = (_jointX2[0] + hipX) * 0.5 + sway * bodyScale * 0.04;
            double waistY = (_jointY2[0] + hipY) * 0.54;
            double pelvisX = (_jointX2[7] + _jointX2[8]) * 0.5;
            double pelvisY = Math.Max(_jointY2[7], _jointY2[8]) + bodyScale * 0.032;

            _figSpine.StartPoint = new Point(_jointX2[0], _jointY2[0]);
            _segSpine.Point1 = new Point(waistX + sway * bodyScale * 0.06, _jointY2[0] + torsoLen * 0.34);
            _segSpine.Point2 = new Point(waistX - sway * bodyScale * 0.06, _jointY2[0] + torsoLen * 0.68);
            _segSpine.Point3 = new Point(pelvisX, pelvisY);

            _figLimbs[0].StartPoint = new Point(_jointX2[1], _jointY2[1]);
            _segLimbs[0].Point1 = new Point(_jointX2[0], _jointY2[0] - bodyScale * 0.02);
            _segLimbs[0].Point2 = new Point(_jointX2[2], _jointY2[2]);

            SetCurvedLimb(1, 1, 3, -3.5);
            SetCurvedLimb(2, 3, 5, 3.5);
            SetCurvedLimb(3, 2, 4, 3.5);
            SetCurvedLimb(4, 4, 6, -3.5);

            _figLimbs[5].StartPoint = new Point(_jointX2[1], _jointY2[1]);
            _segLimbs[5].Point1 = new Point(waistX - bodyScale * 0.055, waistY);
            _segLimbs[5].Point2 = new Point(_jointX2[7], _jointY2[7]);

            _figLimbs[6].StartPoint = new Point(_jointX2[2], _jointY2[2]);
            _segLimbs[6].Point1 = new Point(waistX + bodyScale * 0.055, waistY);
            _segLimbs[6].Point2 = new Point(_jointX2[8], _jointY2[8]);

            _figLimbs[7].StartPoint = new Point(_jointX2[7], _jointY2[7]);
            _segLimbs[7].Point1 = new Point(pelvisX, pelvisY + bodyScale * 0.015);
            _segLimbs[7].Point2 = new Point(_jointX2[8], _jointY2[8]);

            SetCurvedLimb(8, 7, 9, -4.0);
            SetCurvedLimb(9, 9, 11, 3.0);
            SetCurvedLimb(10, 8, 10, 4.0);
            SetCurvedLimb(11, 10, 12, -3.0);

            _lgbDancerOuterGlow.GradientStops[0].Color = Color.FromArgb(ClampByte(30 + _beatPulse * 35), dancerCol.R, dancerCol.G, dancerCol.B);
            _lgbDancerOuterGlow.GradientStops[1].Color = Color.FromArgb(ClampByte(30 + _beatPulse * 35), dancerCol2.R, dancerCol2.G, dancerCol2.B);
            _dancerOuterGlow.StrokeThickness = 15.0 + _beatPulse * 8.0;

            _lgbDancerInnerGlow.GradientStops[0].Color = Color.FromArgb(ClampByte(75 + _beatPulse * 60), dancerCol.R, dancerCol.G, dancerCol.B);
            _lgbDancerInnerGlow.GradientStops[1].Color = Color.FromArgb(ClampByte(75 + _beatPulse * 60), dancerCol2.R, dancerCol2.G, dancerCol2.B);
            _dancerInnerGlow.StrokeThickness = 7.5 + _beatPulse * 4.0;

            _lgbDancerBody.GradientStops[0].Color = Color.FromArgb(dancerAlpha,
                ClampByte(dancerCol.R + 55), ClampByte(dancerCol.G + 55), ClampByte(dancerCol.B + 55));
            _lgbDancerBody.GradientStops[1].Color = Color.FromArgb(dancerAlpha,
                ClampByte(dancerCol2.R + 55), ClampByte(dancerCol2.G + 55), ClampByte(dancerCol2.B + 55));
            _dancerBody.StrokeThickness = 3.0 + _beatPulse * 1.4;

            double hx = _jointX2[0] + Math.Sin(_posePhase * 0.6) * headR * 0.25;
            double hy = _jointY2[0] - headR * 1.25;

            _dancerHeadG.Width = headR * 3.8; _dancerHeadG.Height = headR * 3.8;
            Canvas.SetLeft(_dancerHeadG, hx - headR * 1.9); Canvas.SetTop(_dancerHeadG, hy - headR * 1.9);
            _rgbDancerHeadG.GradientStops[0].Color = Color.FromArgb(ClampByte(100 + _beatPulse * 85), dancerCol.R, dancerCol.G, dancerCol.B);
            _rgbDancerHeadG.GradientStops[1].Color = Color.FromArgb(0, dancerCol.R, dancerCol.G, dancerCol.B);

            _dancerHead.Width = headR * 1.85; _dancerHead.Height = headR * 2.10;
            Canvas.SetLeft(_dancerHead, hx - headR * 0.925); Canvas.SetTop(_dancerHead, hy - headR * 1.05);
            _scbDancerHead.Color = Color.FromArgb(dancerAlpha,
                ClampByte(dancerCol.R + 55), ClampByte(dancerCol.G + 55), ClampByte(dancerCol.B + 55));
            _dancerHead.StrokeThickness = 2.6 + _beatPulse * 1.2;

            // Светящийся кибер-визор на шлеме танцора
            double visorOffset = Math.Sin(_posePhase * 0.6) * headR * 0.22;
            _dancerVisor.X1 = hx - headR * 0.58 + visorOffset;
            _dancerVisor.Y1 = hy - headR * 0.12;
            _dancerVisor.X2 = hx + headR * 0.58 + visorOffset;
            _dancerVisor.Y2 = hy - headR * 0.12;
            Color visorC = HsvToColor((dancerHue + 0.45) % 1.0, 0.75, 1.0);
            _scbDancerVisor.Color = Color.FromArgb(ClampByte(200 + _beatPulse * 55), visorC.R, visorC.G, visorC.B);

            for (int ai = 0; ai < DancerAuraCount; ai++)
            {
                double af = (double)ai / DancerAuraCount;
                double ar = Math.Max(6.0, bodyScale * (0.28 + af * 0.22)
                            + Math.Sin(_time * 2.2 + ai * 1.3) * (_bassEnergy * bodyScale * 0.06 + _beatPulse * bodyScale * 0.03));
                double aHue = (dancerHue + af * 0.28 + _time * 0.03) % 1.0;
                var aCol = HsvToColor(aHue, 0.80, 0.95);
                byte aAl = ClampByte(24 + (1.0 - af) * 55 + _beatPulse * 55);

                var aura = _dancerAuras[ai];
                aura.Width = ar * 2.0; aura.Height = ar * 2.0;
                Canvas.SetLeft(aura, dancerCx - ar); Canvas.SetTop(aura, cy - ar);
                _scbDancerAuras[ai].Color = Color.FromArgb(aAl, aCol.R, aCol.G, aCol.B);
                aura.StrokeThickness = 1.0 + _beatPulse * 1.6;
            }

            // Волна сцены под ногами танцора
            double groundY = Math.Min(Math.Max(_jointY2[11], _jointY2[12]) + 10.0, stageFloor + 26.0);
            double waveW = W * 0.34;
            double waveX0 = dancerCx - waveW * 0.5;
            double waveAmp = bodyScale * (0.025 + _bassEnergy * 0.08 + _beatPulse * 0.035);
            const int wPts = 64;

            _groundWavePoints.Clear();
            for (int xi = 0; xi < wPts; xi++)
            {
                double t = (double)xi / (wPts - 1);
                double gx = waveX0 + t * waveW;
                double env = Math.Sin(t * Math.PI);
                double gy = groundY
                    + Math.Sin(t * Math.PI * 5.0 + _posePhase * 2.0) * waveAmp * env
                    + Math.Sin(t * Math.PI * 9.0 - _posePhase * 3.1) * waveAmp * 0.4 * env;
                _groundWavePoints.Add(new Point(gx, gy));
            }

            _dancerGroundWaveGlow.Points = _groundWavePoints;
            _dancerGroundWave.Points = _groundWavePoints;
            Color gwCol = HsvToColor((dancerHue + 0.45) % 1.0, 0.85, 1.0);
            byte gwAl = ClampByte(115 + _beatPulse * 130);
            _lgbGroundWaveGlow.GradientStops[0].Color = Color.FromArgb(0, gwCol.R, gwCol.G, gwCol.B);
            _lgbGroundWaveGlow.GradientStops[1].Color = Color.FromArgb((byte)(gwAl / 3), gwCol.R, gwCol.G, gwCol.B);
            _lgbGroundWaveGlow.GradientStops[2].Color = Color.FromArgb(0, gwCol.R, gwCol.G, gwCol.B);

            _lgbGroundWave.GradientStops[0].Color = Color.FromArgb(0, gwCol.R, gwCol.G, gwCol.B);
            _lgbGroundWave.GradientStops[1].Color = Color.FromArgb(gwAl,
                ClampByte(gwCol.R + 40), ClampByte(gwCol.G + 40), ClampByte(gwCol.B + 40));
            _lgbGroundWave.GradientStops[2].Color = Color.FromArgb(0, gwCol.R, gwCol.G, gwCol.B);

            // Чёткие мелкие искры от рук/ног
            for (int p = 0; p < _dParticleBrushes.Length; p++)
                _dParticleBrushes[p].Color = HsvToColor((dancerHue + (double)p / _dParticleBrushes.Length * 0.4) % 1.0, 0.80, 1.0);

            if (_provider.IsPlaying && _dParticles.Count < 80)
            {
                int[] emitters = { 5, 6, 11, 12 };
                foreach (int ej in emitters)
                {
                    if (_rng.NextDouble() < 0.16 + _beatPulse * 0.40)
                    {
                        _dParticles.Add(new DancerParticle
                        {
                            X = _jointX2[ej],
                            Y = _jointY2[ej],
                            Vx = (_rng.NextDouble() - 0.5) * 110.0,
                            Vy = (_rng.NextDouble() - 0.5) * 110.0 - 25.0,
                            Life = 1.0,
                            Decay = 0.95 + _rng.NextDouble() * 0.9,
                            Size = 2.0 + _beatPulse * 2.5 + _rng.NextDouble() * 2.0,
                            BrushIndex = _rng.Next(_dParticleBrushes.Length),
                        });
                    }
                }
            }

            for (int pi = _dParticles.Count - 1; pi >= 0; pi--)
            {
                var p = _dParticles[pi];
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Vx *= Math.Pow(0.28, dt);
                p.Vy *= Math.Pow(0.28, dt);
                p.Life -= p.Decay * dt;

                if (p.Life <= 0)
                {
                    if (p.El != null) _dancerLayer.Children.Remove(p.El);
                    _dParticles.RemoveAt(pi);
                    continue;
                }

                double sz = Math.Max(1.0, p.Size * p.Life);
                if (p.El == null)
                {
                    p.El = new Ellipse { Fill = _dParticleBrushes[p.BrushIndex] };
                    _dancerLayer.Children.Add(p.El);
                }

                p.El.Width = sz;
                p.El.Height = sz;
                p.El.Opacity = Math.Clamp(p.Life * 0.9, 0.0, 1.0);
                Canvas.SetLeft(p.El, p.X - sz * 0.5);
                Canvas.SetTop(p.El, p.Y - sz * 0.5);
            }
        }

        private void SetCurvedLimb(int idx, int jointA, int jointB, double curveBend)
        {
            double x1 = _jointX2[jointA], y1 = _jointY2[jointA];
            double x2 = _jointX2[jointB], y2 = _jointY2[jointB];
            _figLimbs[idx].StartPoint = new Point(x1, y1);
            _segLimbs[idx].Point1 = new Point((x1 + x2) * 0.5 + curveBend, (y1 + y2) * 0.5 + curveBend * 0.4);
            _segLimbs[idx].Point2 = new Point(x2, y2);
        }

        // ─── 8. MAGMA FLOW ────────────────────────────────────────────────────────
        private void RenderMagmaFlow(double W, double H)
        {
            double bassBoost = 1.0 + _bassEnergy * 4.2 + _beatPulse * 0.55;
            double midBoost = 1.0 + _midEnergy * 2.8;

            for (int li = 0; li < MagmaLineCount; li++)
            {
                double layerT = (double)li / (MagmaLineCount - 1);
                double baseY = H * (0.46 + layerT * 0.46);
                double hue = Math.Clamp(0.095 - layerT * 0.085, 0.0, 0.12);
                double sat = 0.88 + layerT * 0.10;
                double bri = Math.Clamp(1.0 - layerT * 0.35 + _beatPulse * 0.25, 0.35, 1.0);
                byte alpha = ClampByte(85 + layerT * 135 + _beatPulse * 35);

                double amp = H * (0.022 + layerT * 0.048) * bassBoost;
                double freq = 2.2 - layerT * 0.85;
                double phase = _time * (0.24 + layerT * 0.26) + li * 0.72;
                double fftPush = H * 0.16 * midBoost;

                var pts = _magmaPoints[li];
                var fillPts = _magmaFillPts[li];
                pts.Clear();
                fillPts.Clear();

                for (int xi = 0; xi < MagmaPts; xi++)
                {
                    double t = (double)xi / (MagmaPts - 1);
                    double x = t * W;
                    double env = Math.Sin(t * Math.PI);
                    double fft = SampleWave(t * 0.75);

                    double y = baseY
                        + Math.Sin(t * Math.PI * freq + phase) * amp
                        + Math.Sin(t * Math.PI * freq * 1.85 - phase * 1.25) * amp * 0.42
                        + Math.Sin(t * Math.PI * freq * 3.2 + phase * 1.8) * amp * 0.18
                        - fft * fftPush * env;

                    var pt = new Point(x, y);
                    pts.Add(pt);
                    fillPts.Add(pt);
                }

                fillPts.Add(new Point(W, H + 4));
                fillPts.Add(new Point(0, H + 4));

                Color hot = HsvToColor(Math.Min(0.13, hue + 0.045), 0.78, Math.Min(1.0, bri + 0.2));
                Color mid = HsvToColor(hue, sat, bri);
                Color crust = Color.FromRgb(ClampByte(18 + (1.0 - layerT) * 28), 3, 2);

                var lgbFill = _lgbMagmaFill[li];
                lgbFill.GradientStops[0].Color = Color.FromArgb(ClampByte(150 + _beatPulse * 60), mid.R, mid.G, mid.B);
                lgbFill.GradientStops[1].Color = Color.FromArgb(215, crust.R, crust.G, crust.B);
                lgbFill.GradientStops[2].Color = Color.FromArgb(240, 8, 1, 1);
                _magmaFills[li].Points = fillPts;

                var lgbGlow = _lgbMagmaGlow[li];
                lgbGlow.GradientStops[0].Color = Color.FromArgb((byte)(alpha * 0.22), mid.R, mid.G, mid.B);
                lgbGlow.GradientStops[1].Color = Color.FromArgb((byte)(alpha * 0.45), hot.R, hot.G, hot.B);
                lgbGlow.GradientStops[2].Color = Color.FromArgb((byte)(alpha * 0.22), mid.R, mid.G, mid.B);
                _magmaGlows[li].Points = pts;
                _magmaGlows[li].StrokeThickness = 8.0 + (1.0 - layerT) * 8.0 + _bassEnergy * 8.0;

                var lgbCore = _lgbMagma[li];
                lgbCore.GradientStops[0].Color = Color.FromArgb((byte)(alpha * 0.55), mid.R, mid.G, mid.B);
                lgbCore.GradientStops[1].Color = Color.FromArgb(alpha, hot.R, hot.G, hot.B);
                lgbCore.GradientStops[2].Color = Color.FromArgb((byte)(alpha * 0.55), mid.R, mid.G, mid.B);
                _magmaLines[li].Points = pts;
                _magmaLines[li].StrokeThickness = 1.6 + (1.0 - layerT) * 2.2 + _beatPulse * 1.4;
            }
        }

        // ─── Цвет ─────────────────────────────────────────────────────────────────
        private static byte ClampByte(double v)
        {
            if (!double.IsFinite(v)) return 0;
            if (v <= 0) return 0;
            if (v >= 255) return 255;
            return (byte)v;
        }

        private static Color HsvToColor(double h, double s, double v)
        {
            h = ((h % 1.0) + 1.0) % 1.0;
            v = Math.Clamp(v, 0, 1); s = Math.Clamp(s, 0, 1);
            int hi = (int)(h * 6) % 6;
            double f = h * 6 - Math.Floor(h * 6);
            double p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
            var (r, g, b) = hi switch
            {
                0 => (v, t, p),
                1 => (q, v, p),
                2 => (p, v, t),
                3 => (p, q, v),
                4 => (t, p, v),
                _ => (v, p, q),
            };
            return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
        }
    }

    internal sealed class BarsScene : FrameworkElement
    {
        private readonly int _n;
        private readonly DrawingGroup _frame = new();
        private double _w, _ht, _floor, _barW, _step;
        private ImageSource? _slots;
        private Brush? _lit;
        public double BarSpan { get; private set; }

        private static readonly Brush Cap = Freeze(new SolidColorBrush(Color.FromRgb(0xEC, 0xF4, 0xFF)));
        private static readonly Brush Slot = Freeze(new SolidColorBrush(Color.FromArgb(0x12, 0x9E, 0xB8, 0xFF)));
        private static readonly Brush Glass = Freeze(new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x70, 0, 0, 0), 0.0),
            new(Color.FromArgb(0x60, 255, 255, 255), 0.3),
            new(Color.FromArgb(0x00, 255, 255, 255), 0.55),
            new(Color.FromArgb(0x90, 0, 0, 0), 1.0),
        }, new Point(0, 0), new Point(1, 0)));

        public BarsScene(int count) { _n = count; IsHitTestVisible = false; }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

        public void Resize(double w, double h)
        {
            if (w == _w && h == _ht) return;
            _w = w; _ht = h; Width = w; Height = h;
            _floor = h - 6;
            BarSpan = Math.Max(40, _floor - 1);
            _step = (w - 2) / (_n - 0.24);
            _barW = _step * 0.76;

            var body = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(0, _floor),
                EndPoint = new Point(0, _floor - BarSpan),
            };
            body.GradientStops.Add(new(Color.FromRgb(0x10, 0xD8, 0xC8), 0.0));
            body.GradientStops.Add(new(Color.FromRgb(0x24, 0x8C, 0xFF), 0.35));
            body.GradientStops.Add(new(Color.FromRgb(0x8A, 0x50, 0xFF), 0.68));
            body.GradientStops.Add(new(Color.FromRgb(0xFF, 0x3C, 0x8C), 1.0));
            body.Freeze();

            _slots = Bake(Slot, null);
            var lit = new ImageBrush(Bake(body, Glass))
            {
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, w, h),
            };
            _lit = Freeze(lit);
        }

        // сетка сегментов растрируется один раз на размер окна
        private ImageSource Bake(Brush fill, Brush? shine)
        {
            var visual = new DrawingVisual();
            double seg = BarSpan / 52;
            using (var dc = visual.RenderOpen())
                for (int i = 0; i < _n; i++)
                    for (int k = 1; k <= 52; k++)
                    {
                        var r = new Rect(1 + i * _step, _floor - k * seg, _barW, Math.Max(1, seg - 1.6));
                        dc.DrawRectangle(fill, null, r);
                        if (shine != null) dc.DrawRectangle(shine, null, r);
                    }

            var dpi = VisualTreeHelper.GetDpi(this);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(_w * dpi.DpiScaleX), (int)Math.Ceiling(_ht * dpi.DpiScaleY),
                96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            bmp.Render(visual);
            return Freeze(bmp);
        }

        public void Update(double[] heights, double[] peaks)
        {
            if (_slots == null || _lit == null) return;
            using var dc = _frame.Open();
            dc.DrawImage(_slots, new Rect(0, 0, _w, _ht));
            for (int i = 0; i < _n; i++)
            {
                double x = 1 + i * _step, h = Math.Max(5, heights[i]);
                dc.DrawRectangle(_lit, null, new Rect(x, _floor - h, _barW, h));
                dc.DrawRectangle(Cap, null, new Rect(x, _floor - Math.Max(5, peaks[i]) - 5, _barW, 2.5));
            }
        }

        // вызывается WPF один раз; дальше обновляется только содержимое _frame
        protected override void OnRender(DrawingContext dc) => dc.DrawDrawing(_frame);
    }

    internal class DancerParticle
    {
        public double X, Y, Vx, Vy, Life, Decay, Size;
        public int BrushIndex;
        public Ellipse? El;
    }
}

#nullable restore
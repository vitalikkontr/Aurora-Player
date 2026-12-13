// MainWindow.cs — ядро: поля, конструктор, IVisualizerDataProvider
#nullable enable

using Microsoft.Win32;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace AuroraPlayer
{
    public partial class MainWindow : Window, IVisualizerDataProvider
    {
        // ─── Константы ────────────────────────────────────────────────────────────
        internal const int FfmpegOutputSampleRate = 48000;
        internal const int FfmpegOutputChannels = 2;

        // ─── Аудио-движок ─────────────────────────────────────────────────────────
        private readonly AudioOutputEngine _audioOutput;
        private AudioFileReader? _audioReader;
        private WaveStream? _mfReader;
        private CueSegmentProvider? _cueSegment;
        private FfmpegCueSegment? _ffmpegCueSegment;

        // Кеш открытого WAV/AIFF файла
        private AudioFileReader? _cachedAudioReader;
        private string? _cachedAudioPath;

        private SurroundProvider? _surround;
        private EqualizerProvider? _equalizer;
        private CompressorProvider? _compressor;
        private FftAggregator? _fftAgg;
        private VolumeProvider? _volumeProvider;

        // ─── Визуализатор ─────────────────────────────────────────────────────────
        private VisualizerWindow? _visualizerWindow;
        private VisualizerSettings _vizSettings = new();

        // ─── Состояние ────────────────────────────────────────────────────────────
        private bool _surroundEnabled = false;
        private float _surroundWidth = 0.5f;
        private bool _isPlaying, _isDraggingSlider, _isMini, _shuffle, _repeat, _albumMode;
        private bool _liked, _isProgrammaticSelection;
        private bool _seekHandledByMouseUp;
        private bool _isMuted;
        private double _volumeBeforeMute = 0.75;
        private bool _isTransitioning;
        private bool _selectionChangedSuppressed;
        private bool _trackEndHandled;
        private bool _sessionRestoreDone; // используется в логике восстановления сессии
        private int _playSession;
        private int _albumArtSession;
        private double? _pendingSeekOnNextPlay;
        private bool _pendingPlayAfterFfmpegSeek;

        private HwndSource? _hwndSource;
        private bool _isClosingHandled;

        // ─── Аудио-устройство ─────────────────────────────────────────────────────
        private string? _audioDeviceName = null; // null = системное по умолчанию

        // ─── Плейлист / навигация ─────────────────────────────────────────────────
        private int _currentIndex = -1;
        private double _volume = 0.75;
        private string? _lastFolder;
        private TimeSpan _cueStart = TimeSpan.Zero;
        private TimeSpan _cueEnd = TimeSpan.Zero;

        // ─── Вкладки плейлиста ────────────────────────────────────────────────────
        public ObservableCollection<PlaylistTab> Tabs { get; set; } = new();

        private PlaylistTab? _activeTab;
        public PlaylistTab? ActiveTab
        {
            get => _activeTab;
            set
            {
                if (_activeTab == value) return;
                var old = _activeTab;
                _activeTab = value;

                // Если трек уже загружен — музыка продолжает играть из прежней вкладки, пока пользователь
                // не выберет трек в новой. Если вкладки, откуда играло, больше нет (закрыта) — останавливаем.
                var playing = _playingTab ?? old;
                if (_currentIndex >= 0 && playing != null && Tabs.Contains(playing))
                {
                    _playingTab = playing;
                }
                else
                {
                    _playingTab = null;
                    StopEngine();
                    SetPlaying(false);
                    _currentIndex = -1;
                }

                if (TrackList != null)
                {
                    _isProgrammaticSelection = true;
                    try
                    {
                        TrackList.ItemsSource = Playlist;
                        // Подсветка текущего трека — только если смотрим вкладку, из которой играет музыка
                        TrackList.SelectedIndex = IsViewingPlaying && _currentIndex >= 0 && _currentIndex < Playlist.Count
                            ? _currentIndex : -1;
                    }
                    finally { _isProgrammaticSelection = false; }
                }
                UpdatePlaylistHeader();
            }
        }

        /// <summary>
        /// Активный плейлист (автоматически ссылается на треки текущей вкладки).
        /// </summary>
        public RangeObservableCollection<TrackItem> Playlist => ActiveTab?.Tracks ?? _fallbackPlaylist;

        // ─── Вкладка воспроизведения ──────────────────────────────────────────────
        // Playlist — вкладка, которую пользователь СМОТРИТ. PlayingList — список, из которого ИГРАЕТ музыка
        // (_currentIndex — индекс именно в нём). null в _playingTab означает «играет активная вкладка».
        private PlaylistTab? _playingTab;

        /// <summary>Расставляет значок звука: он есть только на заголовке вкладки, из которой играет музыка.</summary>
        private void UpdatePlayingTabMarker()
        {
            if (Tabs == null) return;
            var source = _currentIndex >= 0 ? PlayingTabEffective : null;
            foreach (var tab in Tabs)
            {
                bool isSource = ReferenceEquals(tab, source);
                tab.IsPlayingSource = isSource;
                tab.IsSourcePaused = isSource && !_isPlaying;
            }
        }

        private RangeObservableCollection<TrackItem> PlayingList => _playingTab?.Tracks ?? Playlist;
        private PlaylistTab? PlayingTabEffective => _playingTab ?? _activeTab;
        private bool IsViewingPlaying => _playingTab == null || ReferenceEquals(_playingTab, _activeTab);

        /// <summary>Запуск трека, выбранного в просматриваемой вкладке: она становится вкладкой воспроизведения.</summary>
        private void LoadTrackFromView(int index, bool autoPlay = true, double seekSeconds = 0)
        {
            _playingTab = null;
            LoadTrack(index, autoPlay, seekSeconds);
            UpdatePlayingTabMarker();
        }
        private readonly RangeObservableCollection<TrackItem> _fallbackPlaylist = new();

        // Восстановление сохранённых вкладок при старте (путь из командной строки открывается только после него)
        private Task _startupRestoreTask = Task.CompletedTask;

        // ─── Таймеры ──────────────────────────────────────────────────────────────
        private readonly DispatcherTimer _timer = new();
        private readonly DispatcherTimer _vizTimer = new();
        private readonly DispatcherTimer _eqTimer = new();
        private readonly float[] _vizFftSnapshot = new float[512];

        // ─── EQ ───────────────────────────────────────────────────────────────────
        private static readonly (string Name, float[] Gains)[] EqPresets =
        {
            ("ROCK",    new float[] {  4,  3, -1,  2,  4 }),
            ("JAZZ",    new float[] {  3,  2,  0, -1,  2 }),
            ("VOCAL",   new float[] { -2,  0,  4,  3,  1 }),
            ("BASS+",   new float[] {  8,  6,  0, -2, -3 }),
            ("TREBLE+", new float[] { -3, -2,  0,  4,  7 }),
        };
        private static readonly string[] EqBandNames = { "SUB", "BASS", "MID", "HI-M", "TREB" };
        private static readonly string[] EqFreqLabels = { "60", "250", "1k", "4k", "12k" };

        private Color GetEqBarColor(int band) => band switch
        {
            0 => _accent1,
            1 => Color.FromRgb(
                     (byte)((_accent1.R + _accent2.R) / 2),
                     (byte)((_accent1.G + _accent2.G) / 2),
                     (byte)((_accent1.B + _accent2.B) / 2)),
            2 => _accent2,
            3 => Color.FromRgb(0xFF, 0x9A, 0x5C),
            _ => _cyan,
        };

        private readonly Canvas[] _eqBars = new Canvas[5];
        private readonly double[] _eqValues = new double[5];
        private bool[] _eqDragging = new bool[5];
        private readonly TextBlock[] _eqLabels = new TextBlock[5];
        private bool _eqPanelOpen;
        private int _currentPreset = -1;

        // ─── Форматы файлов ───────────────────────────────────────────────────────
        private static readonly HashSet<string> MfOnlyExt =
            new(StringComparer.OrdinalIgnoreCase) { ".ape", ".wv", ".flac", ".opus" };
        private static readonly HashSet<string> CacheableExt =
            new(StringComparer.OrdinalIgnoreCase) { ".wav", ".aiff", ".aif" };
        private static readonly HashSet<string> VorbisExt =
            new(StringComparer.OrdinalIgnoreCase) { ".ogg" };

        // ─── Прочее UI ────────────────────────────────────────────────────────────
        private readonly List<System.Windows.Shapes.Rectangle> _vizBars = new();
        private readonly Random _rng = new();
        private readonly double[] _vizHeights;
        private const int VizBarCount = 42;

        private static readonly string[] Grad1 = { "#1A1A3E", "#2D1120", "#0D2233", "#2A1800", "#0D2010", "#1E1A00" };
        private static readonly string[] Grad2 = { "#2D1B4E", "#4E1A35", "#1A3D5C", "#4A3000", "#1A3D20", "#3C3000" };

        // ─── Win32 сообщения ──────────────────────────────────────────────────────
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MINIMIZE = 0xF020;

        // ─── Конструктор ──────────────────────────────────────────────────────────
        public MainWindow()
        {
            InitializeComponent();
            ApplyAccentColors();

            _vizHeights = new double[VizBarCount];

            // Вкладка по умолчанию (поле, а не свойство — движок ещё не создан)
            var firstTab = new PlaylistTab { Title = "Плейлист 1" };
            Tabs.Add(firstTab);
            _activeTab = firstTab;

            TrackList.ItemsSource = Playlist;

            _timer.Interval = TimeSpan.FromMilliseconds(250); _timer.Tick += Timer_Tick;
            _eqTimer.Interval = TimeSpan.FromMilliseconds(100); _eqTimer.Tick += EqTimer_Tick;
            _vizTimer.Interval = TimeSpan.FromMilliseconds(50); _vizTimer.Tick += VizTimer_Tick;

            _audioOutput = new AudioOutputEngine(
                device: AudioOutputEngine.FindDevice(_audioDeviceName));
            _audioOutput.TrackEnded += OnTrackEnded;
            _audioOutput.OutputFailed += OnAudioOutputFailed;

            BuildVisualizer();
            BuildEqPanel();
            BuildMixerPanel();

            // VolumeSlider: двойной клик → сброс на 75%
            VolumeSlider.MouseDoubleClick += OnVolumeSliderDoubleClick;

            // ProgressSlider: колёсико → ±5 сек, двойной клик → в начало
            ProgressSlider.PreviewMouseWheel += OnProgressSliderWheel;
            ProgressSlider.MouseDoubleClick += OnProgressSliderDoubleClick;

            AllowDrop = true;
            Drop += Window_Drop;
            DragOver += Window_DragOver;
            // Drop на списке, вкладках и области плейлиста — в MainWindow.DragDrop.cs (подключено из XAML)
            UpdatePlaylistHeader();
            LocationChanged += MiniPlayer_TrySnap;
            SizeChanged += MiniPlayer_TrySnap;

            _sideHideTimer.Tick += OnSideHideTimerTick;
            _sideSlideTimer.Tick += SideSlide_Tick;

            Loaded += OnLoaded;
            Closing += OnWindowClosing;
            StateChanged += MainWindow_StateChanged;
            InitTray();
        }

        private void OnVolumeSliderDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Сброс на 75% — только двойной клик по самому бегунку. Быстрые клики по полосе
            // (чтобы выставить громкость) раньше считались «двойным кликом» и отбрасывали на 75%.
            if (VolumeSlider.Template?.FindName("PART_Track", VolumeSlider) is System.Windows.Controls.Primitives.Track track
                && track.Thumb != null && track.Thumb.IsMouseOver)
            {
                VolumeSlider.Value = 75;
                e.Handled = true;
            }
        }

        private void OnProgressSliderWheel(object sender, MouseWheelEventArgs e)
        {
            if (!HasReader || ProgressSlider.Maximum <= 0)
                return;

            double pos = Math.Clamp(ProgressSlider.Value + (e.Delta > 0 ? 5.0 : -5.0),
                                    0.0, ProgressSlider.Maximum);
            SeekTo(pos);
            ProgressSlider.Value = pos;
            e.Handled = true;
        }

        private void OnProgressSliderDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (!HasReader)
                return;

            SeekTo(0);
            ProgressSlider.Value = 0;
            e.Handled = true;
        }

        private void OnSideHideTimerTick(object? sender, EventArgs e)
        {
            _sideHideTimer.Stop();
            SideSlideStart(hide: true);
        }
    }
}

#nullable restore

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
        private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            OnClosing();
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                Icon = new BitmapImage(new Uri("pack://application:,,,/app.ico", UriKind.Absolute));
            }
            catch { }

            // Диагностика ffmpeg
            string? ffmpeg = FfmpegService.FindFfmpeg();
            string msg = $"EXE: {Environment.ProcessPath}\nFFmpeg: {ffmpeg ?? "НЕ НАЙДЕН"}";
            FfmpegService.AppendDecodeLog("STARTUP " + msg.Replace("\n", " | "));
            if (ffmpeg == null)
                MessageBox.Show(msg, "Aurora — диагностика ffmpeg", MessageBoxButton.OK, MessageBoxImage.Warning);

            _ = Task.Run(() =>
            {
                try { FfmpegService.CleanupStaleTempFiles(); }
                catch (Exception ex) { Debug.WriteLine($"CleanupStaleTempFiles error: {ex}"); }
            });

            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                _hwndSource = HwndSource.FromHwnd(handle);
                _hwndSource?.AddHook(WndProc);
            }

            // 1) Сначала восстанавливаем сохранённые вкладки и настройки.
            //    Раньше при запуске с путём («Открыть в плеере») LoadSettings не вызывался вовсе,
            //    и при выходе пустая сессия затирала все сохранённые плейлисты.
            try
            {
                _startupRestoreTask = LoadSettings();
                await _startupRestoreTask;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadSettings error: {ex}");
            }

            // 2) Потом путь из командной строки — в НОВУЮ вкладку, не затирая восстановленные
            try
            {
                var args = Environment.GetCommandLineArgs();
                if (args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]))
                {
                    string arg = ResolveCommandLinePath(args);

                    if (Directory.Exists(arg) || File.Exists(arg))
                    {
                        OpenFromCommandLine(arg);
                    }
                    else
                    {
                        Debug.WriteLine($"Command line: путь не найден: {arg}");
                        MessageBox.Show(this, $"Не удалось открыть:\n{arg}\n\nПуть не найден. Если в нём есть пробелы, команда \"Открыть в плеере\" " +
                            "в Проводнике должна передавать его в кавычках: \"AuroraPlayer.exe\" \"%1\".",
                            "Aurora Player", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Command line load error: {ex}");
            }
        }

        private void OnClosing()
        {
            if (_isClosingHandled)
                return;
            _isClosingHandled = true;

            SaveSettings();

            _timer.Stop();
            _eqTimer.Stop();
            _vizTimer.Stop();
            _sideHideTimer.Stop();
            _sideSlideTimer.Stop();

            _timer.Tick -= Timer_Tick;
            _eqTimer.Tick -= EqTimer_Tick;
            _vizTimer.Tick -= VizTimer_Tick;
            _sideHideTimer.Tick -= OnSideHideTimerTick;
            _sideSlideTimer.Tick -= SideSlide_Tick;

            VolumeSlider.MouseDoubleClick -= OnVolumeSliderDoubleClick;
            ProgressSlider.PreviewMouseWheel -= OnProgressSliderWheel;
            ProgressSlider.MouseDoubleClick -= OnProgressSliderDoubleClick;

            Loaded -= OnLoaded;
            Closing -= OnWindowClosing;
            StateChanged -= MainWindow_StateChanged;
            LocationChanged -= MiniPlayer_TrySnap;
            SizeChanged -= MiniPlayer_TrySnap;
            Drop -= Window_Drop;
            DragOver -= Window_DragOver;

            DisposeTray();

            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;

            _visualizerWindow?.Close();
            _visualizerWindow = null;

            _audioOutput.TrackEnded -= OnTrackEnded;
            StopEngine();
            DisposeCachedReader();
            _audioOutput.Dispose();
            FfmpegService.CleanupApeCache();
        }

        // ─── WndProc — перехват Win32 сообщений ──────────────────────────────────

        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
        private const int SW_MINIMIZE = 6;
        private const int SW_RESTORE = 9;
        private const int SC_RESTORE = 0xF120;
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (WmTaskbarButtonCreated != 0 && (uint)msg == WmTaskbarButtonCreated)
                OnTaskbarButtonCreated();

            if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
            {
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                IntPtr mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(mon, ref info))
                {
                    int maxW = info.rcWork.Right - info.rcWork.Left;
                    int maxH = info.rcWork.Bottom - info.rcWork.Top;
                    mmi.ptMaxSize.X = maxW;
                    mmi.ptMaxSize.Y = maxH;
                    mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
                    mmi.ptMaxTrackSize.X = maxW;
                    mmi.ptMaxTrackSize.Y = maxH;
                    Marshal.StructureToPtr(mmi, lParam, false);
                    handled = true;
                }
                return IntPtr.Zero;
            }

            if (msg == WM_SYSCOMMAND && _isMini)
            {
                int cmd = wParam.ToInt32() & 0xFFF0;

                if (cmd == SC_MINIMIZE)
                {
                    ShowWindow(hwnd, SW_MINIMIZE);
                    handled = true;
                    return IntPtr.Zero;
                }

                if (cmd == SC_RESTORE)
                {
                    ShowWindow(hwnd, SW_RESTORE);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_isMini && !_isClosingHandled)
                        {
                            WindowState = WindowState.Normal;
                            SizeToContent = SizeToContent.Height;
                            Width = _miniPlayerWidth;
                            ClampWindowToWorkArea();
                        }
                    }), DispatcherPriority.Render);
                    handled = true;
                    return IntPtr.Zero;
                }
            }

            return IntPtr.Zero;
        }

        // ─── IVisualizerDataProvider ──────────────────────────────────────────────
        public float[]? GetFftData()
        {
            var agg = _fftAgg;
            if (agg == null) return null;
            return agg.TryCopyFftData(_vizFftSnapshot) ? _vizFftSnapshot : null;
        }

        public bool IsPlaying => _isPlaying;

        public string CurrentTrackTitle
        {
            get
            {
                int idx = _currentIndex;
                return idx >= 0 && idx < PlayingList.Count ? PlayingList[idx].Title : "";
            }
        }

        public string CurrentArtist
        {
            get
            {
                int idx = _currentIndex;
                return idx >= 0 && idx < PlayingList.Count ? PlayingList[idx].Artist : "";
            }
        }

        // ─── Общие свойства доступа к ридеру ─────────────────────────────────────
        private TimeSpan ReaderCurrentTime
        {
            get => _audioReader?.CurrentTime ?? _mfReader?.CurrentTime ?? TimeSpan.Zero;
            set
            {
                if (_audioReader != null) _audioReader.CurrentTime = value;
                else if (_mfReader != null) _mfReader.CurrentTime = value;
            }
        }

        private bool HasReader => _audioReader != null || _mfReader != null;
    }
}

#nullable restore

// MainWindow.UI.cs — таймеры, прогресс, громкость, surround, shuffle/repeat, chrome
#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        // ─── Кэшированные ресурсы UI ─────────────────────────────────────────────
        private static readonly int[] EqMeterBinStarts = { 0, 1, 5, 23, 93 };
        private static readonly int[] EqMeterBinEnds = { 1, 5, 23, 93, int.MaxValue };

        private static readonly Geometry VolMutedGeometry = FreezeUi(
            Geometry.Parse("M11,5 L6,9 L2,9 L2,15 L6,15 L11,19 Z M3,3 L21,21"));
        private static readonly Geometry VolActiveGeometry = FreezeUi(
            Geometry.Parse("M11,5 L6,9 L2,9 L2,15 L6,15 L11,19 Z M15.54,8.46 A5,5,0,0,1,15.54,15.54 M19.07,4.93 A10,10,0,0,1,19.07,19.07"));

        private static readonly SolidColorBrush VolMutedStroke = FreezeUi(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0x6B, 0x6B)));
        private static readonly SolidColorBrush VolActiveStroke = FreezeUi(new SolidColorBrush(Color.FromArgb(0x80, 0xA8, 0x9F, 0xFF)));
        private static readonly SolidColorBrush HeartInactiveFg = FreezeUi(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)));

        private static T FreezeUi<T>(T freezable) where T : Freezable
        {
            if (freezable.CanFreeze)
                freezable.Freeze();
            return freezable;
        }

        // ─── Таймер прогресса ────────────────────────────────────────────────────

        private void Timer_Tick(object? s, EventArgs e)
        {
            if (_isDraggingSlider || !HasReader) return;

            double abs = ReaderCurrentTime.TotalSeconds;
            double readerRelPos = _cueStart > TimeSpan.Zero ? abs - _cueStart.TotalSeconds : abs;
            bool isFfmpegNonCue = _mfReader is FfmpegDecodeStream && _cueEnd <= TimeSpan.Zero;

            if (isFfmpegNonCue && _ffmpegCueSegment != null)
                _ffmpegCueSegment = null;

            double maxPos = double.IsFinite(ProgressSlider.Maximum) && ProgressSlider.Maximum > 0
                ? ProgressSlider.Maximum : 0.0;

            double rawPos;
            if (isFfmpegNonCue)
                rawPos = readerRelPos;
            else if (_cueSegment != null)
                rawPos = _cueSegment.PositionSeconds;
            else if (_ffmpegCueSegment != null)
                rawPos = _ffmpegCueSegment.PositionSeconds;
            else
                rawPos = readerRelPos;

            double relPos = double.IsFinite(rawPos) ? Math.Clamp(rawPos, 0.0, maxPos) : 0.0;

            ProgressSlider.Value = relPos;
            CurrentTime.Text = FormatTime(TimeSpan.FromSeconds(relPos));

            if (_isPlaying && !_isTransitioning && !_trackEndHandled &&
                maxPos > 0.5 && relPos >= maxPos - 0.3)
            {
                AdvanceTrack(System.Threading.Volatile.Read(ref _playSession));
                return;
            }

            if (_isMini)
            {
                MiniTime.Text = FormatTime(TimeSpan.FromSeconds(relPos));
                if (MiniProgressBar != null)
                {
                    double ratio = maxPos > 0 ? Math.Clamp(relPos / maxPos, 0.0, 1.0) : 0.0;
                    double containerW = MiniProgressBar.Parent is Grid g && g.ActualWidth > 0
                        ? g.ActualWidth
                        : MiniPlayer.ActualWidth;
                    if (containerW > 0)
                        MiniProgressBar.Width = containerW * ratio;
                }
            }
        }

        // ─── EQ Meter Tick ────────────────────────────────────────────────────────

        private void EqTimer_Tick(object? s, EventArgs e)
        {
            if (!_isPlaying) return;

            float[]? fft = GetFftData();
            bool hasData = _fftAgg != null && _fftAgg.HasData && fft != null;
            const double maxH = 18.0;

            for (int i = 0; i < 5; i++)
            {
                Rectangle? bar = i switch
                {
                    0 => Eq1,
                    1 => Eq2,
                    2 => Eq3,
                    3 => Eq4,
                    _ => Eq5
                };
                if (bar == null) continue;

                double currH = double.IsFinite(bar.Height) ? bar.Height : 3.0;

                if (hasData && fft != null)
                {
                    int fftLen = fft.Length;
                    float peak = 0f;
                    int end = Math.Min(EqMeterBinEnds[i], fftLen);
                    for (int b = EqMeterBinStarts[i]; b < end; b++)
                    {
                        float v = fft[b];
                        if (float.IsFinite(v) && v > peak) peak = v;
                    }

                    double targetH = Math.Clamp(peak * maxH * 18.0, 3.0, maxH);
                    bar.Height = targetH > currH
                        ? currH + (targetH - currH) * 0.85
                        : currH + (targetH - currH) * 0.35;
                }
                else
                {
                    bar.Height = Math.Max(currH * 0.70, 3.0);
                }
            }
        }

        // ─── Visualizer Tick (встроенные бары) ───────────────────────────────────

        private void VizTimer_Tick(object? s, EventArgs e)
        {
            if (VisualizerCanvas == null || _vizBars.Count == 0) return;

            double h = VisualizerCanvas.ActualHeight > 0 ? VisualizerCanvas.ActualHeight : 36;
            float[]? fft = GetFftData();
            bool hasData = _fftAgg != null && _fftAgg.HasData && _isPlaying && fft != null && fft.Length > 0;
            int count = Math.Min(_vizBars.Count, _vizHeights.Length);

            if (hasData && fft != null)
            {
                int fftLen = fft.Length;
                for (int i = 0; i < count; i++)
                {
                    double tLog = (double)i / count;
                    int bin = Math.Clamp((int)Math.Pow(fftLen, tLog), 0, fftLen - 1);
                    float mag = fft[bin];
                    if (!float.IsFinite(mag)) mag = 0f;

                    double target = Math.Clamp(mag * h * 6.0, 2.0, h);
                    double curr = _vizHeights[i];
                    _vizHeights[i] = target > curr
                        ? curr * 0.2 + target * 0.8
                        : curr * 0.82 + target * 0.18;

                    _vizBars[i].Height = Math.Max(_vizHeights[i], 2.0);
                    Canvas.SetBottom(_vizBars[i], 0);
                }
            }
            else if (!_isPlaying)
            {
                for (int i = 0; i < count; i++)
                {
                    _vizHeights[i] = Math.Max(_vizHeights[i] * 0.88, 2.0);
                    _vizBars[i].Height = _vizHeights[i];
                }
            }
        }

        private void BuildVisualizer()
        {
            if (VisualizerCanvas == null) return;
            VisualizerCanvas.Children.Clear();
            _vizBars.Clear();

            double barW = Math.Max((380.0 - VizBarCount * 2.0) / VizBarCount, 4);
            for (int i = 0; i < VizBarCount; i++)
            {
                double t = (double)i / VizBarCount;
                byte r = (byte)(0x7C + t * (0xFF - 0x7C));
                byte g = (byte)(0x6B * (1 - t) + 0x6B * t);
                byte b = (byte)(0xFF * (1 - t) + 0xB5 * t);
                var bar = new Rectangle
                {
                    Width = barW,
                    Height = 2,
                    RadiusX = 2,
                    RadiusY = 2,
                    Opacity = 0.85,
                    Fill = FreezeUi(new SolidColorBrush(Color.FromRgb(r, g, b))),
                };
                Canvas.SetLeft(bar, i * (barW + 2));
                Canvas.SetBottom(bar, 0);
                VisualizerCanvas.Children.Add(bar);
                _vizBars.Add(bar);
            }
        }
    }
}

#nullable restore

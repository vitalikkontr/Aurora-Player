// MainWindow.Seek.cs — перемотка и ffmpeg-seek
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.Wave;
using IOPath = System.IO.Path;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        private bool _isDraggingTrack;
        private bool _isDraggingThumb;

        // ─── Удержание слайдера на время асинхронного seek ───────────────────────
        // Пока ffmpeg / ring-buffer перематывается (сотни мс), таймер воспроизведения
        // не должен перезаписывать ProgressSlider.Value старой позицией — иначе
        // ползунок прыгает назад, а потом вперёд. Таймер уже проверяет _isDraggingSlider,
        // поэтому на время seek мы просто держим этот флаг.
        private int _seekHoldToken;
        private bool _ffmpegSeekInFlight;
        private double? _queuedSeekSeconds;

        private int BeginSeekHold()
        {
            int token = Interlocked.Increment(ref _seekHoldToken);
            if (!_isDraggingTrack && !_isDraggingThumb)
                _isDraggingSlider = true;

            // Страховка: если seek по какой-то причине не завершится — отпускаем через 4 c
            _ = Task.Delay(4000).ContinueWith(_ =>
            {
                try { Dispatcher.BeginInvoke(new Action(() => EndSeekHold(token))); }
                catch { }
            });
            return token;
        }

        private void EndSeekHold(int token)
        {
            // Более новый seek уже перехватил удержание
            if (token != Volatile.Read(ref _seekHoldToken)) return;
            // Пользователь снова тянет ползунок
            if (_isDraggingTrack || _isDraggingThumb) return;
            _isDraggingSlider = false;
        }

        // ─── Прогресс-слайдер ────────────────────────────────────────────────────

        private void ProgressSlider_MouseDown(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || !HasReader) return;
            if (IsOriginFromSliderThumb(e.OriginalSource as DependencyObject, ProgressSlider)) return;

            _isDraggingSlider = true;
            _isDraggingTrack = true;
            _isDraggingThumb = false;
            _seekHandledByMouseUp = false;

            ProgressSlider.MouseMove -= OnProgressTrackMouseMove;
            ProgressSlider.LostMouseCapture -= OnProgressLostMouseCapture;
            ProgressSlider.MouseMove += OnProgressTrackMouseMove;
            ProgressSlider.LostMouseCapture += OnProgressLostMouseCapture;

            ProgressSlider.CaptureMouse();
            double pos = CalcSliderPos(e);
            ProgressSlider.Value = pos;
            CurrentTime.Text = FormatTime(TimeSpan.FromSeconds(pos));
            e.Handled = true;
        }

        private void OnProgressTrackMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDraggingTrack || e.LeftButton != MouseButtonState.Pressed || !ProgressSlider.IsMouseCaptured)
                return;

            double pos = CalcSliderPos(e);
            ProgressSlider.Value = pos;
            CurrentTime.Text = FormatTime(TimeSpan.FromSeconds(pos));
        }

        private void ProgressSlider_MouseUp(object s, MouseButtonEventArgs e)
        {
            // Если перетаскивали сам Thumb — завершение обработает ProgressSlider_DragCompleted
            if (_isDraggingThumb || !_isDraggingTrack)
                return;

            DetachProgressTrackHandlers();
            _isDraggingSlider = false;
            _isDraggingTrack = false;
            _seekHandledByMouseUp = true;

            if (ProgressSlider.IsMouseCaptured)
                ProgressSlider.ReleaseMouseCapture();

            double pos = CalcSliderPos(e);
            ProgressSlider.Value = pos;
            SeekTo(pos);
        }

        private void OnProgressLostMouseCapture(object sender, MouseEventArgs e)
        {
            DetachProgressTrackHandlers();
            _isDraggingTrack = false;
            _isDraggingThumb = false;
            // _isDraggingSlider не трогаем: если сейчас идёт seek, его удерживает BeginSeekHold
        }

        private void DetachProgressTrackHandlers()
        {
            ProgressSlider.MouseMove -= OnProgressTrackMouseMove;
            ProgressSlider.LostMouseCapture -= OnProgressLostMouseCapture;
        }

        private void ProgressSlider_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isDraggingSlider)
                CurrentTime.Text = FormatTime(TimeSpan.FromSeconds(ProgressSlider.Value));
        }

        private void ProgressSlider_DragStarted(object s, DragStartedEventArgs e)
        {
            _isDraggingSlider = true;
            _isDraggingThumb = true;
            _isDraggingTrack = false;
            _seekHandledByMouseUp = false;
        }

        private void ProgressSlider_DragCompleted(object s, DragCompletedEventArgs e)
        {
            DetachProgressTrackHandlers();
            _isDraggingSlider = false;
            _isDraggingThumb = false;
            _isDraggingTrack = false;

            if (_seekHandledByMouseUp)
            {
                _seekHandledByMouseUp = false;
                return;
            }

            if (HasReader)
                SeekTo(ProgressSlider.Value);
        }

        private static bool IsOriginFromSliderThumb(DependencyObject? origin, DependencyObject root)
        {
            DependencyObject? current = origin;
            while (current != null && !ReferenceEquals(current, root))
            {
                if (current is Thumb) return true;
                current = current is Visual
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        private double CalcSliderPos(MouseEventArgs e)
        {
            double min = ProgressSlider.Minimum;
            double max = ProgressSlider.Maximum;
            if (max <= min) return min;

            // Считаем позицию только по координате мыши, без Track.ValueFromPoint:
            // он отсчитывает от центра Thumb по последнему layout и текущему Value,
            // поэтому при быстрых событиях мыши (Down → Move → Up) значение "уплывает".
            double width, x, thumbW = 0.0;
            if (ProgressSlider.Template?.FindName("PART_Track", ProgressSlider) is Track track &&
                track.ActualWidth > 0.0)
            {
                width = track.ActualWidth;
                x = e.GetPosition(track).X;
                thumbW = track.Thumb?.ActualWidth ?? 0.0;
            }
            else
            {
                width = ProgressSlider.ActualWidth;
                x = e.GetPosition(ProgressSlider).X;
            }

            double usable = width - thumbW;
            if (usable <= 0.0 || double.IsNaN(x) || double.IsInfinity(x))
                return Math.Clamp(ProgressSlider.Value, min, max);

            // центр Thumb ходит в диапазоне [thumbW/2 ... width - thumbW/2]
            double ratio = Math.Clamp((x - thumbW / 2.0) / usable, 0.0, 1.0);
            return min + ratio * (max - min);
        }
    }
}

#nullable restore

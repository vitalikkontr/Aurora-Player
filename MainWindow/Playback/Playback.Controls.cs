// MainWindow.Playback.cs — движок воспроизведения, загрузка треков, управление
#nullable enable

using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NAudio.Vorbis;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using TagFile = TagLib.File;
using IOPath = System.IO.Path;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        // ─── Управление воспроизведением ─────────────────────────────────────────

        private void PlayPause_Click(object s, RoutedEventArgs e)
        {
            if (_currentIndex < 0)
            {
                if (PlayingList.Count > 0) LoadTrack(0);
                return;
            }

            if (_isPlaying)
            {
                _audioOutput.Pause();
                SetPlaying(false);
            }
            else
            {
                if (_pendingSeekOnNextPlay is double pendingSeek &&
                    pendingSeek > 0 &&
                    _currentIndex >= 0 &&
                    _currentIndex < PlayingList.Count)
                {
                    var currentTrack = PlayingList[_currentIndex];

                    if (_mfReader is FfmpegDecodeStream oldFfmpeg)
                    {
                        _pendingSeekOnNextPlay = null;
                        _pendingPlayAfterFfmpegSeek = true;
                        FfmpegService.AppendDecodeLog(
                            $"PLAY pending-seek ffmpeg-async file='{currentTrack.Path}' seek='{pendingSeek:F3}'");
                        SeekFfmpegAsync(oldFfmpeg, pendingSeek);
                        return;
                    }

                    if (_mfReader is ApeRingBufferStream)
                    {
                        if (_volumeProvider != null)
                            _audioOutput.SetSource(_volumeProvider);
                        _pendingSeekOnNextPlay = null;
                        FfmpegService.AppendDecodeLog(
                            $"PLAY pending-seek ring-rebind file='{currentTrack.Path}' seek='{pendingSeek:F3}' " +
                            $"readerPos='{ReaderCurrentTime.TotalSeconds:F3}'");
                    }
                    else
                    {
                        bool shouldRebindSource = _volumeProvider != null;
                        ApplyTrackSeek(currentTrack, pendingSeek);
                        if (shouldRebindSource) _audioOutput.SetSource(_volumeProvider);
                        _pendingSeekOnNextPlay = null;
                        FfmpegService.AppendDecodeLog(
                            $"PLAY pending-seek consumed file='{currentTrack.Path}' seek='{pendingSeek:F3}' " +
                            $"readerPos='{ReaderCurrentTime.TotalSeconds:F3}' rebind='{shouldRebindSource}'");
                    }
                }

                _audioOutput.Play();
                SetPlaying(true);
            }
        }

        // ─── Режим «по альбомам» ──────────────────────────────────────────────────
        // Выключен — плейлист играет целиком. Включён — следующий/предыдущий трек, перемешивание и автопереход
        // выбираются только среди треков той же папки (GroupPath), что и текущий трек.

        /// <summary>Индексы треков, среди которых сейчас выбираем следующий (весь плейлист или текущий альбом).</summary>
        private List<int> GetPlayableIndices()
        {
            var list = PlayingList;
            var result = new List<int>(list.Count);

            if (_albumMode && _currentIndex >= 0 && _currentIndex < list.Count)
            {
                string key = list[_currentIndex].GroupPath;
                for (int i = 0; i < list.Count; i++)
                    if (string.Equals(list[i].GroupPath, key, StringComparison.OrdinalIgnoreCase))
                        result.Add(i);
            }
            else
            {
                for (int i = 0; i < list.Count; i++) result.Add(i);
            }
            return result;
        }

        private int GetNextShuffleIndex()
        {
            var pool = GetPlayableIndices();
            if (pool.Count <= 1) return pool.Count == 1 ? pool[0] : 0;

            int next = _currentIndex;
            while (next == _currentIndex)
                next = pool[_rng.Next(pool.Count)];
            return next;
        }

        /// <summary>
        /// Соседний трек в порядке плейлиста (с учётом режима альбомов). step = +1 / -1.
        /// wrap — при выходе за край перейти на другой конец; иначе вернуть -1 (конец).
        /// </summary>
        private int GetStepIndex(int step, bool wrap)
        {
            var pool = GetPlayableIndices();
            if (pool.Count == 0) return -1;

            int pos = pool.IndexOf(_currentIndex);
            if (pos < 0) return pool[step > 0 ? 0 : pool.Count - 1];

            int np = pos + step;
            if (np >= 0 && np < pool.Count) return pool[np];
            if (!wrap) return -1;
            return pool[(np % pool.Count + pool.Count) % pool.Count];
        }

        private void AlbumMode_Click(object s, RoutedEventArgs e) => SetAlbumMode(!_albumMode);

        private void SetAlbumMode(bool on)
        {
            _albumMode = on;
            if (AlbumModeButton == null) return;

            AlbumModeButton.Opacity = on ? 1.0 : 0.4;
            AlbumModeButton.ToolTip = on
                ? "Режим: по альбомам (играет текущая папка; повтор — зацикливает альбом). Нажмите — играть всё подряд"
                : "Режим: всё подряд (нажмите — играть по альбомам, не выходя из папки трека)";
        }

        private void Prev_Click(object s, RoutedEventArgs e)
        {
            if (PlayingList.Count == 0) return;

            double relPos = _ffmpegCueSegment != null
                ? _ffmpegCueSegment.PositionSeconds
                : (HasReader ? ReaderCurrentTime.TotalSeconds - _cueStart.TotalSeconds : 0);

            if ((_ffmpegCueSegment != null || HasReader) && relPos > 3.0)
            {
                SeekTo(0);
                return;
            }

            LoadTrack(_shuffle
                ? GetNextShuffleIndex()
                : GetStepIndex(-1, wrap: true));
        }

        private void Next_Click(object s, RoutedEventArgs e)
        {
            if (PlayingList.Count == 0) return;
            LoadTrack(_shuffle
                ? GetNextShuffleIndex()
                : GetStepIndex(+1, wrap: true));
        }

        // ─── Конец трека ─────────────────────────────────────────────────────────
        private void OnTrackEnded(object? sender, EventArgs e)
        {
            int capturedSession = Volatile.Read(ref _playSession);
            Dispatcher.BeginInvoke(new Action(() => AdvanceTrack(capturedSession)));
        }

        private void AdvanceTrack(int capturedSession)
        {
            if (_isClosingHandled || _trackEndHandled ||
                capturedSession != Volatile.Read(ref _playSession) || !_isPlaying)
                return;

            _trackEndHandled = true;

            if (PlayingList.Count == 0)
            {
                SetPlaying(false);
                return;
            }

            if (_shuffle)
            {
                LoadTrack(GetNextShuffleIndex());
            }
            else
            {
                // Конец списка (или конец альбома в режиме «по альбомам»): повтор — сначала, иначе стоп
                int next = GetStepIndex(+1, wrap: _repeat);
                if (next >= 0) LoadTrack(next);
                else SetPlaying(false);
            }
        }

        private void SetPlaying(bool playing)
        {
            _isPlaying = playing;
            UpdatePlayingTabMarker();

            if (PlayIcon != null)
            {
                PlayIcon.Children.Clear();
                if (playing)
                {
                    var r1 = new Rectangle { Width = 5, Height = 18, RadiusX = 2, RadiusY = 2, Fill = Brushes.White };
                    var r2 = new Rectangle { Width = 5, Height = 18, RadiusX = 2, RadiusY = 2, Fill = Brushes.White };
                    Canvas.SetLeft(r1, 5); Canvas.SetTop(r1, 3);
                    Canvas.SetLeft(r2, 14); Canvas.SetTop(r2, 3);
                    PlayIcon.Children.Add(r1);
                    PlayIcon.Children.Add(r2);
                }
                else
                {
                    var poly = new Polygon { Fill = Brushes.White };
                    poly.Points.Add(new Point(6, 3));
                    poly.Points.Add(new Point(21, 12));
                    poly.Points.Add(new Point(6, 21));
                    PlayIcon.Children.Add(poly);
                }
            }

            if (MiniPlayIcon != null)
            {
                MiniPlayIcon.Children.Clear();
                if (playing)
                {
                    var p1 = new Rectangle { Width = 3, Height = 12, RadiusX = 1, RadiusY = 1, Fill = Brushes.White };
                    var p2 = new Rectangle { Width = 3, Height = 12, RadiusX = 1, RadiusY = 1, Fill = Brushes.White };
                    Canvas.SetLeft(p1, 3); Canvas.SetTop(p1, 2);
                    Canvas.SetLeft(p2, 10); Canvas.SetTop(p2, 2);
                    MiniPlayIcon.Children.Add(p1);
                    MiniPlayIcon.Children.Add(p2);
                }
                else
                {
                    var tri = new Polygon { Fill = Brushes.White };
                    tri.Points.Add(new Point(4, 2));
                    tri.Points.Add(new Point(14, 8));
                    tri.Points.Add(new Point(4, 14));
                    MiniPlayIcon.Children.Add(tri);
                }
            }

            if (playing)
            {
                _timer.Start();
                _eqTimer.Start();
                if (VisualizerCanvas != null && VisualizerCanvas.IsVisible)
                    _vizTimer.Start();
            }
            else
            {
                _timer.Stop();
                _eqTimer.Stop();
                _vizTimer.Stop();
                foreach (var bar in new[] { Eq1, Eq2, Eq3, Eq4, Eq5 })
                {
                    if (bar != null)
                        bar.Height = 3.0;
                }
            }
        }
    }
}

#nullable restore

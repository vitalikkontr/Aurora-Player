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
        private static void SetWaveStreamTime(WaveStream stream, TimeSpan target)
        {
            if (target < TimeSpan.Zero) target = TimeSpan.Zero;

            try { stream.CurrentTime = target; }
            catch { return; }

            if (Math.Abs((stream.CurrentTime - target).TotalSeconds) <= 0.05)
                return;

            try
            {
                long bytes = (long)(target.TotalSeconds * stream.WaveFormat.AverageBytesPerSecond);
                int blockAlign = Math.Max(1, stream.WaveFormat.BlockAlign);
                bytes -= bytes % blockAlign;
                if (stream.Length > 0)
                    bytes = Math.Clamp(bytes, 0, stream.Length);
                stream.Position = Math.Max(0, bytes);
            }
            catch { }
        }

        private void ApplyTrackSeek(TrackItem track, double seekSeconds)
        {
            if (seekSeconds <= 0) return;

            var target = TimeSpan.FromSeconds(
                track.IsCue ? _cueStart.TotalSeconds + seekSeconds : seekSeconds);

            if (_cueSegment != null)
                _cueSegment.SeekTo(target);
            else if (_audioReader != null)
                SetWaveStreamTime(_audioReader, target);
            else if (_mfReader != null)
                SetWaveStreamTime(_mfReader, target);

            _surround?.FlushBuffer();
        }

        internal static BitmapImage DecodeCover(byte[] bytes, int width)
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (width > 0) bmp.DecodePixelWidth = width;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        private void FinishLoadTrack(int index, TrackItem t, ISampleProvider baseProvider,
                                     TimeSpan totalTime, bool autoPlay, double seekSeconds = 0)
        {
            if (t.IsCue)
            {
                var trackLen = (_cueEnd > _cueStart) ? _cueEnd - _cueStart : totalTime - _cueStart;
                if (trackLen < TimeSpan.Zero) trackLen = TimeSpan.Zero;
                ProgressSlider.Maximum = trackLen.TotalSeconds;
                TotalTime.Text = FormatTime(trackLen);
            }
            else
            {
                ProgressSlider.Maximum = Math.Max(0, totalTime.TotalSeconds);
                TotalTime.Text = FormatTime(totalTime);
            }
            ProgressSlider.Minimum = 0;

            _channelMixer = new ChannelMixerProvider(baseProvider, _mixMode);
            _channelMixer.Width = _mixWidth;
            _channelMixer.LfeWeight = _mixLfeWeight;
            UpdateMixInfoLabel();

            _surround = new SurroundProvider(_channelMixer) { Width = _surroundWidth, Enabled = _surroundEnabled };
            _equalizer = new EqualizerProvider(_surround);
            _compressor = new CompressorProvider(_equalizer) { Enabled = true };
            _fftAgg = new FftAggregator(_compressor);
            _volumeProvider = new VolumeProvider(_fftAgg) { Volume = (float)_volume };

            if (_currentPreset >= 0 && _currentPreset < EqPresets.Length)
            {
                var gains = EqPresets[_currentPreset].Gains;
                for (int b = 0; b < 5; b++) _equalizer.SetGain(b, gains[b]);
            }
            else
            {
                for (int b = 0; b < 5; b++) _equalizer.SetGain(b, (float)_eqValues[b]);
            }

            if (t.IsCue) _surround.FlushBuffer();

            bool isFfmpegPipeStream = _mfReader is FfmpegDecodeStream;
            bool isRingStream = _mfReader is ApeRingBufferStream;
            bool isFfmpegStream = isFfmpegPipeStream || isRingStream;

            if (seekSeconds > 0 && !isFfmpegPipeStream)
            {
                ApplyTrackSeek(t, seekSeconds);
                FfmpegService.AppendDecodeLog(
                    $"LOAD pre-seek file='{t.Path}' seek='{seekSeconds:F3}' ring='{isRingStream}'");
            }

            _audioOutput.SetSource(_volumeProvider);
            ProgressSlider.IsEnabled = true;

            if (seekSeconds > 0)
            {
                if (isFfmpegPipeStream)
                {
                    _pendingSeekOnNextPlay = seekSeconds;
                }
                else
                {
                    _pendingSeekOnNextPlay = autoPlay ? null : seekSeconds;
                }

                ProgressSlider.Value = ProgressSlider.Maximum > 0
                    ? Math.Min(seekSeconds, ProgressSlider.Maximum)
                    : 0;
                CurrentTime.Text = FormatTime(TimeSpan.FromSeconds(seekSeconds));
            }
            else
            {
                if (!t.IsCue && _audioReader != null)
                    _audioReader.CurrentTime = TimeSpan.Zero;
                _pendingSeekOnNextPlay = null;
                ProgressSlider.Value = 0;
                CurrentTime.Text = "0:00";
            }

            UpdatePlayingTabMarker();

            if (IsViewingPlaying)
            {
                _isProgrammaticSelection = true;
                TrackList.SelectedIndex = index;
                TrackList.ScrollIntoView(t);
                _isProgrammaticSelection = false;
            }

            SongTitle.Text = t.Title;
            SongArtist.Text = t.Artist;
            MiniTitle.Text = t.Title;
            MiniArtist.Text = t.Artist;
            TagBitrate.Text = !string.IsNullOrEmpty(t.AudioInfo) ? t.AudioInfo : t.Format;
            FormatBadge.Text = t.Format;
            UpdateChannelInfo();

            // ─── 1. МГНОВЕННО БЕРЕМ ОБЛОЖКУ ИЗ ПАМЯТИ ИЛИ КЭША АЛЬБОМА ───
            string? cacheKey = t.CoverCacheKey;
            BitmapSource? currentCover = t.CoverImage;

            if (currentCover == null && !string.IsNullOrEmpty(cacheKey) &&
                TrackItem.CoverCache.TryGetValue(cacheKey, out var cachedFromMap))
            {
                currentCover = cachedFromMap;
                t.CoverImage = cachedFromMap;
            }

            if (currentCover != null)
            {
                AlbumImage.Source = currentCover;
                AlbumImage.Opacity = 1;
                MiniAlbumImage.Source = currentCover;
                MiniAlbumImage.Opacity = 1;
                AlbumIcon.Visibility = Visibility.Collapsed;
                MiniAlbumIcon.Visibility = Visibility.Collapsed;
            }
            else
            {
                AlbumImage.Opacity = 0;
                MiniAlbumImage.Opacity = 0;
                AlbumIcon.Visibility = Visibility.Visible;
                MiniAlbumIcon.Visibility = Visibility.Visible;
            }

            // ─── 2. ФОНОВЫЙ ПОИСК ПОЛНОРАЗМЕРНОЙ ОБЛОЖКИ ───
            string artPath = t.Path;
            int capturedArtSession = _albumArtSession;
            int capturedPlaySession = Volatile.Read(ref _playSession);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                BitmapImage? img = null;
                BitmapImage? thumb = null;
                try
                {
                    if (PlaylistService.FindCoverBytes(artPath) is { } picBytes)
                    {
                        img = DecodeCover(picBytes, 0);
                        thumb = DecodeCover(picBytes, 68);
                    }
                }
                catch { }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_isClosingHandled) return;
                    if (capturedArtSession != _albumArtSession) return;
                    if (_currentIndex < 0 || _currentIndex >= PlayingList.Count) return;
                    if (!PlayingList[_currentIndex].Path.Equals(artPath, StringComparison.OrdinalIgnoreCase)) return;

                    if (thumb != null && !string.IsNullOrEmpty(cacheKey))
                    {
                        TrackItem.CoverCache[cacheKey] = thumb;

                        foreach (var track in PlayingList)
                        {
                            if (string.Equals(track.CoverCacheKey, cacheKey, StringComparison.OrdinalIgnoreCase))
                            {
                                track.NotifyCoverChanged();
                            }
                        }
                    }

                    if (img != null)
                    {
                        AlbumImage.Source = img;
                        AlbumImage.Opacity = 1;
                        MiniAlbumImage.Source = img;
                        MiniAlbumImage.Opacity = 1;
                        AlbumIcon.Visibility = Visibility.Collapsed;
                        MiniAlbumIcon.Visibility = Visibility.Collapsed;
                    }
                    else if (currentCover == null)
                    {
                        AlbumImage.Opacity = 0;
                        MiniAlbumImage.Opacity = 0;
                        AlbumIcon.Visibility = Visibility.Visible;
                        MiniAlbumIcon.Visibility = Visibility.Visible;
                    }

                    if (seekSeconds > 0 &&
                        !isFfmpegStream &&
                        !_isPlaying &&
                        Volatile.Read(ref _playSession) == capturedPlaySession &&
                        _pendingSeekOnNextPlay.HasValue)
                    {
                        double expectedPos = t.IsCue ? _cueStart.TotalSeconds + seekSeconds : seekSeconds;
                        double actualPos = _audioReader?.CurrentTime.TotalSeconds
                                          ?? _mfReader?.CurrentTime.TotalSeconds
                                          ?? -1;
                        if (actualPos < 0 || Math.Abs(actualPos - expectedPos) > 0.5)
                        {
                            ApplyTrackSeek(t, seekSeconds);
                        }
                    }
                }));
            });

            if (autoPlay)
            {
                _pendingSeekOnNextPlay = null;
                _audioOutput.Play();
                SetPlaying(true);
            }
        }
    }
}
#nullable restore
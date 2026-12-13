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
        // ─── Движок ──────────────────────────────────────────────────────────────

        private void StopEngine()
        {
            Interlocked.Increment(ref _playSession);
            _ffmpegCueSegment?.CancelSkip();
            _audioOutput.StopAndWait();

            _cueSegment = null;
            _ffmpegCueSegment = null;
            _channelMixer = null;
            _surround = null;
            _equalizer = null;
            _compressor = null;
            _fftAgg = null;
            _volumeProvider = null;
            _pendingSeekOnNextPlay = null;
            _pendingPlayAfterFfmpegSeek = false;

            if (_audioReader != null && _audioReader != _cachedAudioReader)
                _audioReader.Dispose();
            _audioReader = null;

            _mfReader?.Dispose();
            _mfReader = null;
        }

        private void DisposeCachedReader()
        {
            _cachedAudioReader?.Dispose();
            _cachedAudioReader = null;
            _cachedAudioPath = null;
        }

        private int InvalidateAlbumArt(bool clearSources)
        {
            int session = Interlocked.Increment(ref _albumArtSession);

            AlbumImage.Opacity = 0;
            MiniAlbumImage.Opacity = 0;
            AlbumIcon.Visibility = Visibility.Visible;
            MiniAlbumIcon.Visibility = Visibility.Visible;

            if (clearSources)
            {
                AlbumImage.Source = null;
                MiniAlbumImage.Source = null;
            }

            return session;
        }

        // ─── Загрузка трека (точка входа) ────────────────────────────────────────

        private void LoadTrack(int index, bool autoPlay = true, double seekSeconds = 0)
        {
            if (index < 0 || index >= PlayingList.Count) return;
            InvalidateAlbumArt(clearSources: false);

            var t = PlayingList[index];

            // НАШИ НОВЫЕ СТРОЧКИ:
            TagBitrate.Text = !string.IsNullOrEmpty(t.AudioInfo) ? t.AudioInfo : "-";
            TagGenre.Text = !string.IsNullOrEmpty(t.Genre) ? t.Genre : "Жанр не указан";

            string ext = IOPath.GetExtension(t.Path);
            bool useFfmpegPath = MfOnlyExt.Contains(ext);
            FfmpegService.AppendDecodeLog(
                $"LOAD request file='{t.Path}' ext='{ext}' mode='{(useFfmpegPath ? "ffmpeg-path" : "internal-path")}' seek='{seekSeconds:F3}' autoPlay='{autoPlay}'");

            if (useFfmpegPath)
                LoadTrackAsync(index, autoPlay, seekSeconds);
            else
                LoadTrackInternal(index, autoPlay, seekSeconds);
        }

        // ─── Синхронная загрузка (WAV/OGG/MP3/M4A…) ─────────────────────────────

        private void LoadTrackInternal(int index, bool autoPlay, double seekSeconds = 0)
        {
            if (index < 0 || index >= PlayingList.Count) return;
            _currentIndex = index;
            var t = PlayingList[index];

            _trackEndHandled = false;
            _isPlaying = false;
            StopEngine();
            int capturedSession = Volatile.Read(ref _playSession);

            try
            {
                _cueStart = t.IsCue ? t.CueStart : TimeSpan.Zero;
                _cueEnd = t.IsCue ? t.CueEnd : TimeSpan.Zero;

                string ext = IOPath.GetExtension(t.Path);
                ISampleProvider baseProvider;
                TimeSpan totalTime;

                if (VorbisExt.Contains(ext))
                {
                    DisposeCachedReader();
                    var vorbis = new VorbisWaveReader(t.Path);
                    _mfReader = vorbis;
                    _audioReader = null;
                    totalTime = vorbis.TotalTime;
                    var vorbisFloat = new WaveToSampleProvider(vorbis);
                    if (t.IsCue)
                    {
                        var limit = new CueLimitProvider(vorbisFloat, vorbis, _cueStart, _cueEnd);
                        vorbis.CurrentTime = _cueStart;
                        baseProvider = limit;
                    }
                    else
                    {
                        _cueSegment = null;
                        vorbis.CurrentTime = TimeSpan.Zero;
                        baseProvider = vorbisFloat;
                    }
                }
                else if (CacheableExt.Contains(ext))
                {
                    if (_cachedAudioReader == null ||
                        !string.Equals(_cachedAudioPath, t.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        DisposeCachedReader();
                        _cachedAudioReader = new AudioFileReader(t.Path);
                        _cachedAudioPath = t.Path;
                    }
                    _audioReader = _cachedAudioReader;
                    totalTime = _audioReader.TotalTime;

                    if (t.IsCue)
                    {
                        _cueSegment = new CueSegmentProvider(_audioReader, _cueStart, _cueEnd);
                        _cueSegment.SeekTo(_cueStart);
                        baseProvider = _cueSegment;
                    }
                    else
                    {
                        _cueSegment = null;
                        baseProvider = _audioReader;
                    }
                }
                else
                {
                    DisposeCachedReader();
                    _audioReader = new AudioFileReader(t.Path);
                    totalTime = _audioReader.TotalTime;
                    if (t.IsCue)
                    {
                        _cueSegment = new CueSegmentProvider(_audioReader, _cueStart, _cueEnd);
                        _cueSegment.SeekTo(_cueStart);
                        baseProvider = _cueSegment;
                    }
                    else
                    {
                        _cueSegment = null;
                        _audioReader.CurrentTime = TimeSpan.Zero;
                        baseProvider = _audioReader;
                    }
                }

                FinishLoadTrack(index, t, baseProvider, totalTime, autoPlay, seekSeconds);
            }
            catch (Exception ex)
            {
                StopEngine();
                FfmpegService.AppendDecodeLog($"OPEN fail file='{t.Path}' err='{ex.Message}'");
                string msg = ex.Message.Length > 120 ? ex.Message[..120] + "…" : ex.Message;
                int failedIndex = index;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_isClosingHandled || Volatile.Read(ref _playSession) != capturedSession)
                        return;

                    MessageBox.Show($"Ошибка открытия:\n{msg}", "Aurora Player",
                        MessageBoxButton.OK, MessageBoxImage.Warning);

                    if (_isClosingHandled || Volatile.Read(ref _playSession) != capturedSession)
                        return;

                    if (PlayingList.Count > 1)
                    {
                        int next = (failedIndex + 1) % PlayingList.Count;
                        if (next != failedIndex) LoadTrack(next, autoPlay);
                    }
                }), DispatcherPriority.Background);
            }
        }
    }
}

#nullable restore

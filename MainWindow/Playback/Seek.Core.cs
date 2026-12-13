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
        // ─── Универсальный Seek ───────────────────────────────────────────────────

        private void SeekTo(double relativeSeconds)
        {
            if (!HasReader) return;
            if (double.IsNaN(relativeSeconds) || double.IsInfinity(relativeSeconds) || relativeSeconds < 0)
                relativeSeconds = 0;

            // Предыдущий ffmpeg-seek ещё не закончился (_mfReader == null) —
            // запоминаем последний запрос и выполним его сразу после завершения.
            if (_ffmpegSeekInFlight)
            {
                _queuedSeekSeconds = relativeSeconds;
                BeginSeekHold();
                return;
            }

            _pendingSeekOnNextPlay = null;
            _trackEndHandled = false;

            if (_mfReader is FfmpegDecodeStream oldFfmpeg)
            {
                SeekFfmpegAsync(oldFfmpeg, relativeSeconds);
                return;
            }

            if (_mfReader is ApeRingBufferStream ringStream)
            {
                SeekRingBufferAsync(ringStream, relativeSeconds);
                return;
            }

            if (_cueSegment != null && _audioReader != null)
            {
                var seekAbs = TimeSpan.FromSeconds(_cueStart.TotalSeconds + relativeSeconds);
                if (_cueEnd > _cueStart && seekAbs >= _cueEnd)
                    seekAbs = TimeSpan.FromSeconds(Math.Max(_cueStart.TotalSeconds, _cueEnd.TotalSeconds - 0.5));

                bool wasPlaying = _isPlaying;
                if (wasPlaying) _audioOutput.Pause();
                _cueSegment.SeekTo(seekAbs);
                _surround?.FlushBuffer();
                if (wasPlaying) _audioOutput.Play();
                return;
            }

            if (_audioReader != null)
            {
                bool wasPlaying = _isPlaying;
                if (wasPlaying) _audioOutput.Pause();
                var target = TimeSpan.FromSeconds(relativeSeconds);
                if (_audioReader.TotalTime > TimeSpan.Zero && target > _audioReader.TotalTime)
                    target = _audioReader.TotalTime;
                _audioReader.CurrentTime = target;
                _surround?.FlushBuffer();
                if (wasPlaying) _audioOutput.Play();
                return;
            }

            if (_mfReader != null)
            {
                bool wasPlaying = _isPlaying;
                if (wasPlaying) _audioOutput.Pause();
                var target = TimeSpan.FromSeconds(relativeSeconds);
                if (_mfReader.TotalTime > TimeSpan.Zero && target > _mfReader.TotalTime)
                    target = _mfReader.TotalTime;
                _mfReader.CurrentTime = target;
                _surround?.FlushBuffer();
                if (wasPlaying) _audioOutput.Play();
            }
        }

        // ─── Ring buffer seek (не блокирует UI) ──────────────────────────────────

        private void SeekRingBufferAsync(ApeRingBufferStream oldRing, double relativeSeconds)
        {
            bool wasPlaying = _isPlaying;
            var cueEndSnapshot = _cueEnd;
            var absoluteSeek = TimeSpan.FromSeconds(_cueStart.TotalSeconds + relativeSeconds);

            if (cueEndSnapshot > _cueStart && absoluteSeek >= cueEndSnapshot)
                absoluteSeek = TimeSpan.FromSeconds(Math.Max(_cueStart.TotalSeconds, cueEndSnapshot.TotalSeconds - 0.5));

            double clampedRel = Math.Max(0.0, absoluteSeek.TotalSeconds - _cueStart.TotalSeconds);
            var surroundRef = _surround;
            var volumeRef = _volumeProvider;

            int capturedSeekSession = Interlocked.Increment(ref _playSession);
            int holdToken = BeginSeekHold();

            _audioOutput.Pause();
            _ffmpegCueSegment?.CancelSkip();

            long rawBytes = (long)(absoluteSeek.TotalSeconds * oldRing.WaveFormat.AverageBytesPerSecond);
            int align = Math.Max(1, oldRing.WaveFormat.BlockAlign);
            oldRing.Position = Math.Max(0, rawBytes - (rawBytes % align));

            Task.Run(() =>
            {
                for (int i = 0; i < 8; i++)
                {
                    if (_isClosingHandled || Volatile.Read(ref _playSession) != capturedSeekSession)
                    {
                        try { Dispatcher.BeginInvoke(new Action(() => EndSeekHold(holdToken))); } catch { }
                        return;
                    }
                    Thread.Sleep(50);
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_isClosingHandled || Volatile.Read(ref _playSession) != capturedSeekSession)
                    {
                        EndSeekHold(holdToken);
                        return;
                    }
                    if (_mfReader != oldRing)
                    {
                        EndSeekHold(holdToken);
                        return;
                    }

                    ISampleProvider seekProvider;
                    if (cueEndSnapshot > _cueStart)
                    {
                        double remaining = Math.Max(0.1, cueEndSnapshot.TotalSeconds - absoluteSeek.TotalSeconds);
                        var seg = new FfmpegCueSegment(oldRing,
                            start: TimeSpan.Zero,
                            end: TimeSpan.FromSeconds(remaining),
                            seekOffsetSeconds: clampedRel);
                        seg.MarkSkipDone();
                        _ffmpegCueSegment = seg;
                        seekProvider = seg;
                    }
                    else
                    {
                        _ffmpegCueSegment = null;
                        seekProvider = new FfmpegFloatProvider(oldRing);
                    }

                    if (surroundRef != null && volumeRef != null &&
                        _surround == surroundRef && _volumeProvider == volumeRef)
                    {
                        surroundRef.ReplaceSource(seekProvider);
                        _audioOutput.SetSource(volumeRef);
                        bool shouldPlay = wasPlaying || _pendingPlayAfterFfmpegSeek;
                        _pendingPlayAfterFfmpegSeek = false;
                        if (shouldPlay)
                        {
                            _audioOutput.Play();
                            SetPlaying(true);
                        }
                    }
                    else
                    {
                        _pendingPlayAfterFfmpegSeek = false;
                    }

                    EndSeekHold(holdToken);
                }));
            });
        }
    }
}

#nullable restore

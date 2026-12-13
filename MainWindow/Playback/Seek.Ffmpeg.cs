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
        // ─── Ffmpeg seek в Task.Run (не блокирует UI) ────────────────────────────

        private void SeekFfmpegAsync(FfmpegDecodeStream oldFfmpeg, double relativeSeconds)
        {
            var track = _currentIndex >= 0 && _currentIndex < PlayingList.Count
                ? PlayingList[_currentIndex] : null;
            string? ffmpeg = FfmpegService.FindFfmpeg();
            if (track == null || ffmpeg == null)
            {
                _pendingPlayAfterFfmpegSeek = false;
                return;
            }

            bool wasPlaying = _isPlaying;
            var cueStartSnap = _cueStart;
            var cueEndSnapshot = _cueEnd;
            var absoluteSeek = TimeSpan.FromSeconds(cueStartSnap.TotalSeconds + relativeSeconds);

            if (cueEndSnapshot > cueStartSnap && absoluteSeek >= cueEndSnapshot)
                absoluteSeek = TimeSpan.FromSeconds(Math.Max(cueStartSnap.TotalSeconds, cueEndSnapshot.TotalSeconds - 0.5));

            double clampedRel = Math.Max(0.0, absoluteSeek.TotalSeconds - cueStartSnap.TotalSeconds);
            var trackSnapshot = track;
            var surroundRef = _surround;
            var volumeRef = _volumeProvider;

            int capturedSeekSession = Interlocked.Increment(ref _playSession);
            int holdToken = BeginSeekHold();

            _audioOutput.Pause();
            _ffmpegCueSegment?.CancelSkip();
            _ffmpegCueSegment = null;
            oldFfmpeg.Dispose();
            _mfReader = null;

            _ffmpegSeekInFlight = true;
            _queuedSeekSeconds = null;

            Task.Run(() =>
            {
                bool Aborted() => _isClosingHandled || Volatile.Read(ref _playSession) != capturedSeekSession;

                FfmpegDecodeStream? newStream = null;
                bool fellBackToStart = false;

                try
                {
                    var pathVariants = FfmpegService.BuildInputPathVariants(trackSnapshot.Path);

                    foreach (var (pathVar, deleteAfter) in pathVariants)
                    {
                        if (Aborted())
                        {
                            if (deleteAfter) try { File.Delete(pathVar); } catch { }
                            continue;
                        }

                        var hints = new List<FfmpegInputHint> { FfmpegInputHint.Auto };
                        string ext2 = IOPath.GetExtension(trackSnapshot.Path);
                        if (ext2.Equals(".ape", StringComparison.OrdinalIgnoreCase)) hints.Add(FfmpegInputHint.Ape);
                        else if (ext2.Equals(".wv", StringComparison.OrdinalIgnoreCase)) hints.Add(FfmpegInputHint.Wavpack);

                        foreach (var hint in hints)
                        {
                            if (Aborted()) break;

                            FfmpegDecodeStream? candidate = null;
                            try
                            {
                                candidate = new FfmpegDecodeStream(ffmpeg, pathVar, hint,
                                    seekTo: absoluteSeek,
                                    deletePathOnDispose: deleteAfter ? pathVar : null);

                                var probe = new byte[Math.Max(candidate.WaveFormat.BlockAlign * 16, 128)];
                                int got = 0, tries = FfmpegService.ProbeRetryCount * 2;
                                while (got == 0 && tries-- > 0 && !Aborted())
                                {
                                    try { got = candidate.Read(probe, 0, probe.Length); } catch { break; }
                                    if (got == 0) Thread.Sleep(FfmpegService.ProbeRetryDelayMs);
                                }

                                if (!Aborted() && got > 0)
                                {
                                    candidate.PushBack(probe, got);
                                    newStream = candidate;
                                    candidate = null;
                                    break;
                                }

                                candidate.Dispose();
                                candidate = null;
                            }
                            catch
                            {
                                candidate?.Dispose();
                            }
                        }

                        if (newStream != null) break;
                        if (deleteAfter) try { File.Delete(pathVar); } catch { }
                    }

                    // Fallback: с начала файла
                    if (newStream == null && !Aborted())
                    {
                        try
                        {
                            newStream = CreateReadableFfmpegStream(ffmpeg, trackSnapshot.Path, shouldAbort: Aborted);
                            fellBackToStart = true;
                        }
                        catch { }
                    }
                }
                catch
                {
                    // Любая неожиданная ошибка: всё равно дойдём до Dispatcher и снимем флаги
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _ffmpegSeekInFlight = false;
                    double? queued = _queuedSeekSeconds;
                    _queuedSeekSeconds = null;

                    if (Aborted())
                    {
                        newStream?.Dispose();
                        EndSeekHold(holdToken);
                        return;
                    }

                    if (newStream == null)
                    {
                        _pendingPlayAfterFfmpegSeek = false;
                        SetPlaying(false);
                        EndSeekHold(holdToken);
                        return;
                    }

                    if (surroundRef == null || volumeRef == null ||
                        _surround != surroundRef || _volumeProvider != volumeRef)
                    {
                        _pendingPlayAfterFfmpegSeek = false;
                        newStream.Dispose();
                        EndSeekHold(holdToken);
                        return;
                    }

                    _mfReader = newStream;
                    ISampleProvider seekProvider;

                    if (cueEndSnapshot > cueStartSnap)
                    {
                        if (fellBackToStart)
                        {
                            var seg = new FfmpegCueSegment(newStream, cueStartSnap, cueEndSnapshot, seekOffsetSeconds: 0.0);
                            seg.StartSkipAsync();
                            _ffmpegCueSegment = seg;
                            seekProvider = seg;
                            ProgressSlider.Value = 0;
                            CurrentTime.Text = "0:00";
                        }
                        else
                        {
                            double remaining = Math.Max(0.1, cueEndSnapshot.TotalSeconds - absoluteSeek.TotalSeconds);
                            var seg = new FfmpegCueSegment(newStream,
                                start: TimeSpan.Zero,
                                end: TimeSpan.FromSeconds(remaining),
                                seekOffsetSeconds: clampedRel);
                            seg.MarkSkipDone();
                            _ffmpegCueSegment = seg;
                            seekProvider = seg;
                        }
                    }
                    else
                    {
                        _ffmpegCueSegment = null;
                        seekProvider = new FfmpegFloatProvider(newStream);
                        if (fellBackToStart)
                        {
                            ProgressSlider.Value = 0;
                            CurrentTime.Text = "0:00";
                        }
                    }

                    surroundRef.ReplaceSource(seekProvider);
                    _audioOutput.SetSource(volumeRef);
                    bool shouldPlay = wasPlaying || _pendingPlayAfterFfmpegSeek;
                    _pendingPlayAfterFfmpegSeek = false;
                    if (shouldPlay)
                    {
                        _audioOutput.Play();
                        SetPlaying(true);
                    }

                    EndSeekHold(holdToken);

                    // Пока шёл seek, пользователь кликнул ещё раз — выполняем последний запрос
                    if (queued.HasValue)
                        SeekTo(queued.Value);
                }));
            });
        }

        // ─── Вспомогательные ffmpeg-методы (нужны Playback и Seek) ──────────────

        private static FfmpegDecodeStream CreateReadableFfmpegStream(
            string ffmpeg, string path, TimeSpan seekTo = default, Func<bool>? shouldAbort = null)
        {
            string ext2 = IOPath.GetExtension(path);
            bool isApe = ext2.Equals(".ape", StringComparison.OrdinalIgnoreCase);
            bool isWv = ext2.Equals(".wv", StringComparison.OrdinalIgnoreCase);

            var attempts = new List<(FfmpegInputHint hint, int skip)> { (FfmpegInputHint.Auto, 0) };
            if (isApe)
            {
                attempts.Add((FfmpegInputHint.Ape, 0));
                if (FfmpegService.TryFindApeMacHeaderOffset(path, out int macOffset) && macOffset > 0)
                {
                    attempts.Add((FfmpegInputHint.Ape, macOffset));
                    attempts.Add((FfmpegInputHint.Auto, macOffset));
                }
            }
            else if (isWv)
            {
                attempts.Add((FfmpegInputHint.Wavpack, 0));
            }

            Exception? last = null;
            foreach (var (hint, skip) in attempts)
            {
                if (shouldAbort != null && shouldAbort())
                    throw new OperationCanceledException();

                FfmpegDecodeStream? stream = null;
                try
                {
                    stream = new FfmpegDecodeStream(ffmpeg, path, hint,
                        seekTo: seekTo,
                        skipInitialBytes: skip);
                    EnsureFfmpegStreamReadable(stream, path, shouldAbort);
                    return stream;
                }
                catch (Exception ex)
                {
                    stream?.Dispose();
                    last = ex;
                }
            }

            throw last ?? new Exception($"Не удалось открыть {IOPath.GetFileName(path)} через ffmpeg.");
        }

        private static void EnsureFfmpegStreamReadable(
            FfmpegDecodeStream stream, string path, Func<bool>? shouldAbort = null)
        {
            int probeSize = Math.Max(stream.WaveFormat.BlockAlign * 32, 256);
            var probe = new byte[probeSize];
            int got = 0, retries = FfmpegService.ProbeRetryCount;
            while (got == 0 && retries-- > 0)
            {
                if (shouldAbort != null && shouldAbort())
                    throw new OperationCanceledException();

                try { got = stream.Read(probe, 0, probe.Length); } catch { break; }
                if (got == 0) Thread.Sleep(FfmpegService.ProbeRetryDelayMs);
            }
            if (got <= 0)
            {
                Thread.Sleep(200);
                string details = stream.LastError;
                string name = IOPath.GetFileName(path);
                throw new Exception(string.IsNullOrWhiteSpace(details)
                    ? $"FFmpeg не смог декодировать файл {name}."
                    : $"FFmpeg не смог декодировать файл {name}: {details}");
            }
            stream.PushBack(probe, got);
        }
    }
}

#nullable restore

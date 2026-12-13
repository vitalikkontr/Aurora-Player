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
        // ─── Асинхронная загрузка (APE/WV/FLAC/OPUS через ffmpeg) ────────────────

        private void LoadTrackAsync(int index, bool autoPlay, double seekSeconds = 0)
        {
            if (index < 0 || index >= PlayingList.Count) return;
            var t = PlayingList[index];

            _trackEndHandled = false;
            _isPlaying = false;
            StopEngine();
            int capturedSession = Volatile.Read(ref _playSession);

            _cueStart = t.IsCue ? t.CueStart : TimeSpan.Zero;
            _cueEnd = t.IsCue ? t.CueEnd : TimeSpan.Zero;

            string? ffmpeg = FfmpegService.FindFfmpeg();
            if (ffmpeg == null)
            {
                FfmpegService.AppendDecodeLog($"LOAD ffmpeg missing file='{t.Path}', trying MediaFoundation fallback");
                bool mfOk = false;
                try
                {
                    using var r = new MediaFoundationReader(t.Path);
                    mfOk = r.TotalTime.TotalSeconds > 0;
                }
                catch { }

                if (!mfOk)
                {
                    string extLabel = IOPath.GetExtension(t.Path).TrimStart('.').ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(extLabel)) extLabel = "этого формата";
                    MessageBox.Show(
                        $"Для воспроизведения {extLabel} нужен ffmpeg.exe.\n\n" +
                        "Варианты:\n• Скопировать ffmpeg.exe рядом с AuroraPlayer.exe\n" +
                        "• winget install Gyan.FFmpeg\n• https://ffmpeg.org/download.html",
                        "Aurora Player — нужен ffmpeg", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                FfmpegService.AppendDecodeLog($"LOAD MediaFoundation fallback ok file='{t.Path}'");
                _isTransitioning = true;
                try
                {
                    _currentIndex = index;
                    var mfReader = new MediaFoundationReader(t.Path);
                    _mfReader = mfReader;
                    ISampleProvider baseProvider;
                    if (t.IsCue)
                    {
                        try { mfReader.CurrentTime = _cueStart; } catch { }
                        baseProvider = new CueLimitProvider(mfReader.ToSampleProvider(), mfReader, _cueStart, _cueEnd);
                    }
                    else
                    {
                        baseProvider = mfReader.ToSampleProvider();
                    }

                    FinishLoadTrack(index, t, baseProvider, mfReader.TotalTime, autoPlay, seekSeconds);
                }
                catch (Exception ex)
                {
                    StopEngine();
                    FfmpegService.AppendDecodeLog($"OPEN mf-fallback fail file='{t.Path}' err='{ex.Message}'");
                    string msg = ex.Message.Length > 120 ? ex.Message[..120] + "…" : ex.Message;
                    MessageBox.Show($"Ошибка открытия:\n{msg}", "Aurora Player",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally { _isTransitioning = false; }
                return;
            }
            else
            {
                FfmpegService.AppendDecodeLog($"LOAD ffmpeg selected file='{t.Path}' ffmpeg='{ffmpeg}'");
            }

            Task.Run(() =>
            {
                if (Volatile.Read(ref _playSession) != capturedSession || _isClosingHandled)
                    return;

                FfmpegDecodeStream? ffStream = null;
                ApeRingBufferStream? ringStream = null;
                Exception? openError = null;
                TimeSpan tagDuration = TimeSpan.Zero;

                string trackExt = IOPath.GetExtension(t.Path);
                bool isApe = trackExt.Equals(".ape", StringComparison.OrdinalIgnoreCase);
                bool isWv = trackExt.Equals(".wv", StringComparison.OrdinalIgnoreCase);
                bool isApeOrWv = isApe || isWv;

                bool tryRingDirect = isApeOrWv && FfmpegService.PathHasNonAscii(t.Path);

                if (!tryRingDirect)
                {
                    try { ffStream = CreateReadableFfmpegStream(ffmpeg, t.Path); }
                    catch (Exception exPipe)
                    {
                        FfmpegService.AppendDecodeLog(
                            $"PIPE fail file='{t.Path}' err='{exPipe.Message}'");
                        if (!isApeOrWv)
                            openError = new Exception(
                                $"Не удалось открыть {trackExt.TrimStart('.').ToUpperInvariant()} (pipe).\n" +
                                exPipe.Message, exPipe);
                    }
                }

                if ((tryRingDirect || (isApeOrWv && ffStream == null)) &&
                    openError == null &&
                    Volatile.Read(ref _playSession) == capturedSession &&
                    !_isClosingHandled)
                {
                    string ringReason = tryRingDirect ? "non-ascii-direct" : "pipe-fail-fallback";
                    try
                    {
                        var hint = isApe ? FfmpegInputHint.Ape : FfmpegInputHint.Wavpack;
                        int macOffset = 0;
                        if (isApe)
                            FfmpegService.TryFindApeMacHeaderOffset(t.Path, out macOffset);

                        ringStream = new ApeRingBufferStream(
                            ffmpegPath: ffmpeg,
                            inputPath: t.Path,
                            inputHint: hint,
                            skipInitialBytes: macOffset > 0 ? macOffset : 0);

                        // Прерываем ожидание сразу, если пользователь переключил трек или закрывает окно
                        for (int w = 0; w < 12; w++)
                        {
                            if (Volatile.Read(ref _playSession) != capturedSession || _isClosingHandled)
                                break;
                            Thread.Sleep(50);
                        }

                        if (Volatile.Read(ref _playSession) != capturedSession || _isClosingHandled)
                        {
                            ringStream.Dispose();
                            ringStream = null;
                            ffStream?.Dispose();
                            return;
                        }

                        var probe = new byte[Math.Max(ringStream.WaveFormat.BlockAlign * 16, 256)];
                        int got = 0;
                        for (int tries = 30; tries > 0 && got == 0; tries--)
                        {
                            if (Volatile.Read(ref _playSession) != capturedSession || _isClosingHandled)
                                break;
                            got = ringStream.Read(probe, 0, probe.Length);
                            if (got == 0) Thread.Sleep(50);
                        }

                        if (Volatile.Read(ref _playSession) != capturedSession || _isClosingHandled)
                        {
                            ringStream.Dispose();
                            ringStream = null;
                            ffStream?.Dispose();
                            return;
                        }

                        if (got > 0)
                        {
                            FfmpegService.AppendDecodeLog(
                                $"RING ok reason='{ringReason}' file='{t.Path}' hint='{hint}'");
                        }
                        else
                        {
                            string ringErr = ringStream.LastError;
                            ringStream.Dispose();
                            ringStream = null;
                            openError = new Exception(
                                $"Не удалось открыть {trackExt.TrimStart('.').ToUpperInvariant()} (ring).\n" +
                                (!string.IsNullOrEmpty(ringErr) ? ringErr : "ffmpeg не выдал данных"));
                        }
                    }
                    catch (Exception exRing)
                    {
                        ringStream?.Dispose();
                        ringStream = null;
                        openError = exRing;
                    }
                }

                // Читаем длительность из тегов в фоне, не блокируя UI-поток
                if (openError == null &&
                    (ffStream != null || ringStream != null) &&
                    Volatile.Read(ref _playSession) == capturedSession &&
                    !_isClosingHandled)
                {
                    try
                    {
                        using var tag = TagFile.Create(t.Path);
                        tagDuration = tag.Properties.Duration;
                    }
                    catch { }
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_isClosingHandled || Volatile.Read(ref _playSession) != capturedSession)
                    {
                        ffStream?.Dispose();
                        ringStream?.Dispose();
                        return;
                    }

                    if (openError != null)
                    {
                        ffStream?.Dispose();
                        ringStream?.Dispose();
                        FfmpegService.AppendDecodeLog($"OPEN fail file='{t.Path}' err='{openError.Message}'");
                        string msg = openError.Message.Length > 120
                            ? openError.Message[..120] + "…" : openError.Message;
                        MessageBox.Show($"Ошибка открытия:\n{msg}", "Aurora Player",
                            MessageBoxButton.OK, MessageBoxImage.Warning);

                        if (_isClosingHandled || Volatile.Read(ref _playSession) != capturedSession)
                            return;

                        if (PlayingList.Count > 1)
                        {
                            int nx = (index + 1) % PlayingList.Count;
                            if (nx != index) LoadTrack(nx, autoPlay);
                        }
                        return;
                    }

                    if (index < 0 || index >= PlayingList.Count)
                    {
                        ffStream?.Dispose();
                        ringStream?.Dispose();
                        return;
                    }

                    _isTransitioning = true;
                    try
                    {
                        _currentIndex = index;
                        ISampleProvider baseProvider;

                        if (ffStream != null)
                        {
                            _mfReader = ffStream;
                            if (t.IsCue)
                            {
                                var seg = new FfmpegCueSegment(ffStream, _cueStart, _cueEnd);
                                seg.StartSkipAsync();
                                _ffmpegCueSegment = seg;
                                _cueSegment = null;
                                baseProvider = seg;
                            }
                            else
                            {
                                _ffmpegCueSegment = null;
                                _cueSegment = null;
                                baseProvider = new FfmpegFloatProvider(ffStream);
                            }
                        }
                        else if (ringStream != null)
                        {
                            _mfReader = ringStream;
                            _audioReader = null;
                            if (t.IsCue)
                            {
                                var seg = new FfmpegCueSegment(ringStream, _cueStart, _cueEnd);
                                seg.StartSkipAsync();
                                _ffmpegCueSegment = seg;
                                _cueSegment = null;
                                baseProvider = seg;
                            }
                            else
                            {
                                _ffmpegCueSegment = null;
                                _cueSegment = null;
                                baseProvider = new FfmpegFloatProvider(ringStream);
                            }
                        }
                        else
                        {
                            return;
                        }

                        FinishLoadTrack(index, t, baseProvider, tagDuration, autoPlay, seekSeconds);
                    }
                    catch (Exception ex)
                    {
                        StopEngine();
                        FfmpegService.AppendDecodeLog($"FINISH fail file='{t.Path}' err='{ex.Message}'");
                    }
                    finally { _isTransitioning = false; }
                }));
            });
        }
    }
}

#nullable restore

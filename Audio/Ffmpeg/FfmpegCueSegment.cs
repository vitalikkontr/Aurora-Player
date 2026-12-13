// MainWindow.FfmpegStream.cs — потоковый декодер через ffmpeg pipe
#nullable enable

using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace AuroraPlayer
{
    // ─── FfmpegCueSegment ────────────────────────────────────────────────────────
    // Аналог CueSegmentProvider, но для потоков ffmpeg (APE/WV).
    internal sealed class FfmpegCueSegment : ISampleProvider
    {
        private readonly FfmpegFloatProvider _provider;
        private readonly long _startSample;
        private readonly long _endSample;
        private long _position;
        private int _skipState; // 0 = не запущен, 1 = выполняется, 2 = завершён, 3 = отменён
        private readonly double _seekOffsetSeconds;

        public WaveFormat WaveFormat => _provider.WaveFormat;

        public double PositionSeconds =>
            _seekOffsetSeconds + (double)Interlocked.Read(ref _position) / WaveFormat.Channels / WaveFormat.SampleRate;

        public FfmpegCueSegment(WaveStream stream, TimeSpan start, TimeSpan end,
                                double seekOffsetSeconds = 0.0)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            _provider = new FfmpegFloatProvider(stream);
            _seekOffsetSeconds = seekOffsetSeconds;

            int ch = _provider.WaveFormat.Channels;
            int sr = _provider.WaveFormat.SampleRate;
            _startSample = start > TimeSpan.Zero ? (long)(start.TotalSeconds * sr) * ch : 0;
            _endSample = end > start ? (long)(end.TotalSeconds * sr) * ch : 0;
        }

        /// <summary>Skip уже выполнен внешним средством (например -ss в ffmpeg).</summary>
        public void MarkSkipDone()
        {
            Interlocked.Exchange(ref _skipState, 2);
        }

        /// <summary>Отменяет фоновый skip при смене трека или остановке.</summary>
        public void CancelSkip()
        {
            Interlocked.Exchange(ref _skipState, 3);
        }

        /// <summary>Запускает skip в фоне, чтобы не блокировать аудио-поток NAudio.</summary>
        public void StartSkipAsync()
        {
            if (_startSample <= 0)
            {
                Interlocked.CompareExchange(ref _skipState, 2, 0);
                return;
            }

            if (Interlocked.CompareExchange(ref _skipState, 1, 0) != 0)
                return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    long toSkip = _startSample;
                    var tmp = new float[8192];
                    while (toSkip > 0 && Volatile.Read(ref _skipState) == 1)
                    {
                        int got = _provider.Read(tmp, 0, (int)Math.Min(toSkip, tmp.Length));
                        if (got == 0) break;
                        toSkip -= got;
                    }

                    // Переводим в "готово", только если skip не был отменён
                    Interlocked.CompareExchange(ref _skipState, 2, 1);
                }
                catch
                {
                    // Поток был закрыт/освобождён во время skip — останавливаем сегмент безопасно
                    Interlocked.Exchange(ref _skipState, 3);
                }
            });
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int state = Volatile.Read(ref _skipState);
            if (state == 3) return 0; // Отменён / поток закрыт

            // Пока skip не завершён — отдаём тишину, не блокируя аудио-поток
            if (state != 2)
            {
                Array.Clear(buffer, offset, count);
                return count;
            }

            int toRead = count;
            if (_endSample > 0)
            {
                long remaining = (_endSample - _startSample) - Interlocked.Read(ref _position);
                if (remaining <= 0) return 0;
                toRead = (int)Math.Min(count, remaining);
            }

            int read = _provider.Read(buffer, offset, toRead);
            Interlocked.Add(ref _position, read);
            return read;
        }
    }
}

#nullable restore

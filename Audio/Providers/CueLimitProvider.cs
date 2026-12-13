#nullable enable

using NAudio.Wave;
using System;
using System.Buffers;
using System.Numerics;
using System.Threading;
using BiQuadFilter = NAudio.Dsp.BiQuadFilter;

namespace AuroraPlayer
{
        // ─── CUE Segment Providers ───────────────────────────────────────────────────

        public class CueLimitProvider : ISampleProvider
        {
            private readonly ISampleProvider _source;
            private readonly WaveStream _stream;
            private readonly TimeSpan _trackEnd;

            public WaveFormat WaveFormat => _source.WaveFormat;

            public CueLimitProvider(ISampleProvider source, WaveStream stream, TimeSpan trackStart, TimeSpan trackEnd)
            {
                _source = source ?? throw new ArgumentNullException(nameof(source));
                _stream = stream ?? throw new ArgumentNullException(nameof(stream));
                _trackEnd = trackEnd;
            }

            public int Read(float[] buffer, int offset, int count)
            {
                if (count <= 0) return 0;
                if (_trackEnd > TimeSpan.Zero)
                {
                    double remaining = (_trackEnd - _stream.CurrentTime).TotalSeconds;
                    if (remaining <= 0) return 0;
                    int sr = WaveFormat.SampleRate, ch = WaveFormat.Channels;
                    long maxSamples = (long)(remaining * sr) * ch;
                    count = (int)Math.Min(count, Math.Max(0, maxSamples));
                    if (count == 0) return 0;
                }
                return _source.Read(buffer, offset, count);
            }
        }
    }


#nullable restore

#nullable enable

using NAudio.Wave;
using System;
using System.Buffers;
using System.Numerics;
using System.Threading;
using BiQuadFilter = NAudio.Dsp.BiQuadFilter;

namespace AuroraPlayer
{
        public class CueSegmentProvider : ISampleProvider
        {
            private readonly AudioFileReader _reader;
            private readonly TimeSpan _trackStart;
            private readonly TimeSpan _trackEnd;

            public WaveFormat WaveFormat => _reader.WaveFormat;

            public double PositionSeconds =>
                Math.Max(0, _reader.CurrentTime.TotalSeconds - _trackStart.TotalSeconds);

            public CueSegmentProvider(AudioFileReader reader, TimeSpan trackStart, TimeSpan trackEnd)
            {
                _reader = reader ?? throw new ArgumentNullException(nameof(reader));
                _trackStart = trackStart;
                _trackEnd = trackEnd;
            }

            public void SeekTo(TimeSpan absolutePosition)
            {
                _reader.CurrentTime = absolutePosition < TimeSpan.Zero ? TimeSpan.Zero : absolutePosition;
            }

            public int Read(float[] buffer, int offset, int count)
            {
                if (count <= 0) return 0;
                int toRead = count;
                if (_trackEnd > _trackStart)
                {
                    double readerPosSec = _reader.CurrentTime.TotalSeconds;
                    double remainingSec = _trackEnd.TotalSeconds - readerPosSec;
                    if (remainingSec <= 0) return 0;
                    long samp = (long)(remainingSec * _reader.WaveFormat.SampleRate) * _reader.WaveFormat.Channels;
                    toRead = (int)Math.Min(count, Math.Max(0, samp));
                    if (toRead == 0) return 0;
                }
                return _reader.Read(buffer, offset, toRead);
            }
        }
    }


#nullable restore

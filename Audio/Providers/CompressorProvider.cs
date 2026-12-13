#nullable enable

using NAudio.Wave;
using System;
using System.Buffers;
using System.Numerics;
using System.Threading;
using BiQuadFilter = NAudio.Dsp.BiQuadFilter;

namespace AuroraPlayer
{
        // ─── Soft Compressor ─────────────────────────────────────────────────────────
        public class CompressorProvider : ISampleProvider
        {
            private readonly ISampleProvider _source;
            private readonly float _attackCoef;
            private readonly float _releaseCoef;
            private float _envelope;
            private volatile bool _enabled = true;
            private volatile bool _resetPending;

            private const float Threshold = 0.7f;
            private const float Ratio = 4.0f;
            private const float Attack = 0.003f;
            private const float Release = 0.15f;

            public WaveFormat WaveFormat => _source.WaveFormat;

            public bool Enabled
            {
                get => _enabled;
                set => _enabled = value;
            }

            public CompressorProvider(ISampleProvider src)
            {
                _source = src ?? throw new ArgumentNullException(nameof(src));
                float sr = Math.Max(1, WaveFormat.SampleRate);
                _attackCoef = MathF.Exp(-1f / (sr * Attack));
                _releaseCoef = MathF.Exp(-1f / (sr * Release));
            }

            /// <summary>Сбрасывает огибающую компрессора — вызывать при seek, чтобы не давить тихий сигнал.</summary>
            public void Reset() => _resetPending = true;

            public int Read(float[] buffer, int offset, int count)
            {
                int read = _source.Read(buffer, offset, count);
                if (read <= 0) return 0;

                if (_resetPending)
                {
                    _envelope = 0f;
                    _resetPending = false;
                }

                if (!_enabled)
                {
                    _envelope = 0f;
                    return read;
                }

                int ch = Math.Max(1, WaveFormat.Channels);
                int frames = read / ch;
                int idx = offset;

                for (int f = 0; f < frames; f++, idx += ch)
                {
                    // Пик по всем каналам кадра: огибающая общая, поэтому громкий канал
                    // не «качается» от тихого, а стереокартина не плывёт.
                    float peak = 0f;
                    for (int c = 0; c < ch; c++)
                    {
                        float v = buffer[idx + c];
                        if (!float.IsFinite(v)) { buffer[idx + c] = 0f; continue; }
                        float av = MathF.Abs(v);
                        if (av > peak) peak = av;
                    }

                    _envelope = peak > _envelope
                        ? _attackCoef * _envelope + (1f - _attackCoef) * peak
                        : _releaseCoef * _envelope + (1f - _releaseCoef) * peak;

                    float gain = 1f;
                    if (_envelope > Threshold)
                    {
                        float target = Threshold + (_envelope - Threshold) / Ratio;
                        gain = Math.Min(target / Math.Max(_envelope, 1e-6f), 1f);
                    }

                    for (int c = 0; c < ch; c++)
                        buffer[idx + c] = Math.Clamp(buffer[idx + c] * gain, -1f, 1f);
                }
                return read;
            }
        }
    }


#nullable restore

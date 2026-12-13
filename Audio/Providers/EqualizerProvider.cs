#nullable enable

using NAudio.Wave;
using System;
using System.Buffers;
using System.Numerics;
using System.Threading;
using BiQuadFilter = NAudio.Dsp.BiQuadFilter;

namespace AuroraPlayer
{
        // ─── 5-Band Equalizer (BiQuad PeakingEQ) ─────────────────────────────────────
        public class EqualizerProvider : ISampleProvider
        {
            private readonly ISampleProvider _source;
            private readonly object _filterSync = new();
            private readonly BiQuadFilter[,] _filters;
            private readonly float[] _gains;
            private readonly int _channels;
            private static readonly float[] Freqs = { 60f, 250f, 1000f, 4000f, 12000f };

            public WaveFormat WaveFormat => _source.WaveFormat;

            public EqualizerProvider(ISampleProvider source)
            {
                _source = source ?? throw new ArgumentNullException(nameof(source));
                _channels = Math.Max(1, source.WaveFormat.Channels);
                _gains = new float[5];
                _filters = new BiQuadFilter[5, _channels];
                RebuildFilters();
            }

            public void SetGain(int band, float dB)
            {
                if (band < 0 || band >= 5) return;
                float clamped = float.IsFinite(dB) ? Math.Clamp(dB, -24f, 24f) : 0f;

                lock (_filterSync)
                {
                    _gains[band] = clamped;
                    int sr = _source.WaveFormat.SampleRate;
                    for (int ch = 0; ch < _channels; ch++)
                    {
                        float g = Freqs[band] < sr * 0.45f ? clamped : 0f; // выше ~Найквиста - нейтрально
                        if (_filters[band, ch] == null)
                            _filters[band, ch] = BiQuadFilter.PeakingEQ(sr, Freqs[band], 1.0f, g);
                        else
                            _filters[band, ch].SetPeakingEq(sr, Freqs[band], 1.0f, g);
                    }
                }
            }

            public float GetGain(int band)
            {
                if (band < 0 || band >= 5) return 0f;
                lock (_filterSync)
                    return _gains[band];
            }

            private void RebuildFilters()
            {
                lock (_filterSync)
                {
                    int sr = _source.WaveFormat.SampleRate;
                    for (int b = 0; b < 5; b++)
                        for (int ch = 0; ch < _channels; ch++)
                            _filters[b, ch] = BiQuadFilter.PeakingEQ(sr, Freqs[b], 1.0f, Freqs[b] < sr * 0.45f ? _gains[b] : 0f);
                }
            }

            public int Read(float[] buffer, int offset, int count)
            {
                int read = _source.Read(buffer, offset, count);
                if (read <= 0) return 0;

                lock (_filterSync)
                {
                    for (int i = 0; i < read; i++)
                    {
                        int ch = i % _channels;
                        float s = buffer[offset + i];
                        if (!float.IsFinite(s)) s = 0f;

                        for (int b = 0; b < 5; b++)
                            s = _filters[b, ch].Transform(s);

                        buffer[offset + i] = float.IsFinite(s) ? s : 0f;
                    }
                }
                return read;
            }
        }
    }


#nullable restore

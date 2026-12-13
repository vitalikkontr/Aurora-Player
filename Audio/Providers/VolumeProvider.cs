#nullable enable

using NAudio.Wave;
using System;
using System.Buffers;
using System.Numerics;
using System.Threading;
using BiQuadFilter = NAudio.Dsp.BiQuadFilter;

namespace AuroraPlayer
{
        // ─── Volume ──────────────────────────────────────────────────────────────────
        public class VolumeProvider : ISampleProvider
        {
            private readonly ISampleProvider _source;
            private volatile float _volume = 1.0f;
            private float _applied = float.NaN;   // усиление, применённое к предыдущему буферу (только аудиопоток)

            public WaveFormat WaveFormat => _source.WaveFormat;

            public float Volume
            {
                get => _volume;
                set => _volume = float.IsFinite(value) ? Math.Max(0f, value) : 1.0f;
            }

            public VolumeProvider(ISampleProvider src)
            {
                _source = src ?? throw new ArgumentNullException(nameof(src));
            }

            public int Read(float[] buffer, int offset, int count)
            {
                int read = _source.Read(buffer, offset, count);
                if (read <= 0) return 0;

                float target = _volume;
                float start = float.IsNaN(_applied) ? target : _applied;
                _applied = target;

                if (start == target)
                {
                    if (target == 1.0f) return read;
                    if (target <= 0.0f)
                    {
                        Array.Clear(buffer, offset, read);
                        return read;
                    }

                    for (int i = 0; i < read; i++)
                        buffer[offset + i] *= target;

                    return read;
                }

                // Громкость изменилась — ведём усиление линейно от прежнего значения к новому
                // в пределах буфера, чтобы не было ступенек (треск/«рывки» при движении ползунка).
                int channels = Math.Max(1, WaveFormat.Channels);
                int frames = read / channels;
                float step = (target - start) / Math.Max(1, frames);
                int pos = offset;

                for (int f = 0; f < frames; f++)
                {
                    float g = start + step * (f + 1);
                    for (int ch = 0; ch < channels; ch++)
                        buffer[pos++] *= g;
                }

                for (int end = offset + read; pos < end; pos++)
                    buffer[pos] *= target;

                return read;
            }
        }
    }


#nullable restore

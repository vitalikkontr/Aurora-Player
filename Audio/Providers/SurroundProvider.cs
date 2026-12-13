#nullable enable

using NAudio.Wave;
using System;
using System.Buffers;
using System.Numerics;
using System.Threading;
using BiQuadFilter = NAudio.Dsp.BiQuadFilter;

namespace AuroraPlayer
{
    // ─── Surround ────────────────────────────────────────────────────────────────
    public class SurroundProvider : ISampleProvider
    {
        private readonly object _sync = new();
        private ISampleProvider _source;
        private float[] _delayBuffer;
        private int _delayPos;
        private int _delayGen;

        private volatile float _width = 0.5f;
        private volatile bool _enabled = true;

        // Матрица даунмикса для fallback-пути (источник >2 каналов); используется только в потоке Read()
        private float[] _dmL = Array.Empty<float>();
        private float[] _dmR = Array.Empty<float>();
        private int _dmChannels = -1;
        private bool _stale; // задержка устарела (эффект был выключен) - очистить при включении

        public WaveFormat WaveFormat { get; private set; }

        public float Width
        {
            get => _width;
            set => _width = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0.5f;
        }

        public bool Enabled
        {
            get => _enabled;
            set => _enabled = value;
        }

        public SurroundProvider(ISampleProvider source)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
            int delSampl = (int)(source.WaveFormat.SampleRate * 0.020);
            _delayBuffer = new float[Math.Max(delSampl, 2)];
        }

        public void FlushBuffer()
        {
            lock (_sync)
            {
                Array.Clear(_delayBuffer, 0, _delayBuffer.Length);
                _delayPos = 0;
                _delayGen++;
            }
        }

        public void ReplaceSource(ISampleProvider newSource)
        {
            if (newSource == null) throw new ArgumentNullException(nameof(newSource));
            int newDelay = Math.Max((int)(newSource.WaveFormat.SampleRate * 0.020), 2);
            lock (_sync)
            {
                // Если ниже по цепочке стоит ChannelMixerProvider - подменяем источник ВНУТРИ него,
                // иначе микшер (режим, ширина, LFE) пропадает из цепочки после seek.
                if (_source is ChannelMixerProvider mixer &&
                    newSource.WaveFormat.SampleRate == mixer.WaveFormat.SampleRate)
                {
                    mixer.ReplaceSource(newSource);
                }
                else
                {
                    _source = newSource;
                }
                if (_delayBuffer.Length != newDelay)
                    _delayBuffer = new float[newDelay];
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(newSource.WaveFormat.SampleRate, 2);
                Array.Clear(_delayBuffer, 0, _delayBuffer.Length);
                _delayPos = 0;
                _delayGen++;
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset + count > buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (count < 2) return 0;

            ISampleProvider src;
            float[] delay;
            lock (_sync)
            {
                src = _source;
                delay = _delayBuffer;
            }

            bool enabled = _enabled;
            float width = _width;
            int channels = src.WaveFormat.Channels;
            if (channels <= 0) return 0;

            if (channels == 1)
            {
                int monoCount = count / 2;
                var mono = ArrayPool<float>.Shared.Rent(monoCount);
                try
                {
                    int monoRead = src.Read(mono, 0, monoCount);
                    if (monoRead <= 0) return 0;

                    int read = monoRead * 2;
                    for (int i = 0; i < monoRead; i++)
                    {
                        float s = mono[i];
                        buffer[offset + i * 2] = s;
                        buffer[offset + i * 2 + 1] = s;
                    }
                    if (!enabled || width < 0.01f) { _stale = true; return read; }
                    ApplySurround(buffer, offset, read, delay, width);
                    return read;
                }
                finally { ArrayPool<float>.Shared.Return(mono); }
            }
            else if (channels == 2)
            {
                int evenCount = count - (count & 1);
                int read = src.Read(buffer, offset, evenCount);
                if (read <= 0) return 0;

                int evenRead = read - (read & 1);
                if (!enabled || width < 0.01f) { _stale = true; return evenRead; }
                ApplySurround(buffer, offset, evenRead, delay, width);
                return evenRead;
            }
            else
            {
                // Многоканал (5.1/7.1) → Стерео через ITU-R BS.775 даунмикс
                int inSamplesReq = (count / 2) * channels;
                var tmp = ArrayPool<float>.Shared.Rent(inSamplesReq);
                try
                {
                    int inRead = src.Read(tmp, 0, inSamplesReq);
                    if (inRead <= 0) return 0;

                    int frames = inRead / channels;
                    int outSamples = frames * 2;

                    if (_dmChannels != channels)
                    {
                        DownmixTables.BuildMatrix(channels, 0f, out _dmL, out _dmR); // LFE отбрасываем
                        _dmChannels = channels;
                    }
                    float[] ml = _dmL, mr = _dmR;

                    for (int i = 0; i < frames; i++)
                    {
                        float L = 0f, R = 0f;
                        int baseIdx = i * channels;
                        for (int ch = 0; ch < channels; ch++)
                        {
                            float s = tmp[baseIdx + ch];
                            L += s * ml[ch];
                            R += s * mr[ch];
                        }
                        buffer[offset + i * 2] = L;
                        buffer[offset + i * 2 + 1] = R;
                    }

                    if (!enabled || width < 0.01f) { _stale = true; return outSamples; }
                    ApplySurround(buffer, offset, outSamples, delay, width);
                    return outSamples;
                }
                finally { ArrayPool<float>.Shared.Return(tmp); }
            }
        }
        private void ApplySurround(float[] buffer, int offset, int read, float[] delay, float width)
        {
            int dlen = delay.Length;
            int evenRead = read - (read & 1);
            if (dlen == 0 || evenRead <= 0) return;

            int pos;
            int gen;
            lock (_sync)
            {
                if (!ReferenceEquals(delay, _delayBuffer)) return;
                if (_stale)
                {
                    Array.Clear(delay, 0, delay.Length);
                    _delayPos = 0;
                    _stale = false;
                }
                pos = _delayPos;
                gen = _delayGen;
            }

            // Компенсация подъёма энергии: предотвращает перегруз при широком 3D
            float gainComp = 1.0f / (1.0f + width * 0.35f);

            float sideScale = 0.5f * (1f + width * 2f);
            float dryGain = 1f - width * 0.3f;
            float wetGain = width * 0.3f;

            for (int i = 0; i < evenRead; i += 2)
            {
                float L = buffer[offset + i];
                float R = buffer[offset + i + 1];

                float mid = (L + R) * 0.5f;
                float side = (L - R) * sideScale;

                // Применяем компенсацию усиления
                float wL = (mid + side) * gainComp;
                float wR = (mid - side) * gainComp;

                float delayed = delay[pos];
                delay[pos] = wR;
                pos = (pos + 1) % dlen;

                float outR = wR * dryGain + delayed * wetGain;

                // Мягкое студийное ограничение без щелчков и клиппинга
                buffer[offset + i] = SoftLimit(wL);
                buffer[offset + i + 1] = SoftLimit(outR);
            }

            lock (_sync)
            {
                if (_delayGen == gen && ReferenceEquals(delay, _delayBuffer))
                    _delayPos = pos;
            }
        }

        /// <summary>
        /// Мягкий лимитер: звук до -2 dB (0.8f) проходит абсолютно нетронутым,
        /// а редкие пики выше 0.8f плавно компрессируются без щелчков (вместо грубого Math.Clamp).
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static float SoftLimit(float x)
        {
            const float threshold = 0.82f;
            if (x > threshold)
            {
                float over = x - threshold;
                return threshold + (1f - threshold) * MathF.Tanh(over / (1f - threshold));
            }
            if (x < -threshold)
            {
                float over = -x - threshold;
                return -(threshold + (1f - threshold) * MathF.Tanh(over / (1f - threshold)));
            }
            return x;
        }
    }
    }


#nullable restore

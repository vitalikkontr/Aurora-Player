// ChannelMixerProvider.cs - умное микширование каналов.
// Поддерживает:
//   - Mono -> Stereo (с Haas-эффектом)
//   - Stereo -> Mono (суммирование с нормализацией)
//   - Многоканал (3-8+) -> Stereo (матричное даунмикширование по ITU-R BS.775,
//     отдельная раскладка под каждое число каналов)
//   - Многоканал -> Mono (через тот же стерео-даунмикс)
//   - Passthrough
//
// Клиппинг здесь НЕ выполняется: цепочка float, ограничение уровня - на выходе цепочки.
#nullable enable

using System;
using System.Buffers;
using System.Threading;
using NAudio.Wave;

namespace AuroraPlayer
{
    public enum MixMode
    {
        /// <summary>Ничего не менять - выводим как есть.</summary>
        Passthrough = 0,
        /// <summary>Принудительно в Mono.</summary>
        ForceMono = 1,
        /// <summary>Принудительно в Stereo (для mono - с Haas-эффектом, для многоканала - матрица).</summary>
        ForceStereo = 2,
        /// <summary>Stereo -> Mid/Side расширение (увеличивает ширину).</summary>
        WideStero = 3, // Оставлено как есть: используется в других файлах.
        /// <summary>Stereo -> Mid/Side сужение (уменьшает ширину, хорошо для наушников).</summary>
        NarrowStereo = 4,
    }

    /// <summary>
    /// Гибкий микшер каналов. Вставляется первым в цепочку ISampleProvider,
    /// сразу после baseProvider. Всегда выдает ровно <see cref="OutputChannels"/> каналов.
    /// </summary>
    public sealed class ChannelMixerProvider : ISampleProvider
    {
        public const int OutputChannels = 2; // Всегда stereo на выходе

        /// <summary>Задержка Haas-эффекта, мс (рабочий диапазон эффекта 5-35 мс).</summary>
        private const int HaasMs = 12;

        private ISampleProvider _source;
        private readonly object _sync = new();

        private MixMode _mode;
        private float _width = 1.0f; // Для WideStero / NarrowStereo: 0..2
        private int _inChannels;
        private float _lfeWeight = 0.0f;
        private bool _resetCarry;

        // Состояние ниже используется только в потоке Read()
        private readonly float[] _haasDelay;
        private int _haasDelayPos;
        private bool _resetHaasDelay;

        private float[] _carry = Array.Empty<float>(); // неполный кадр с прошлого чтения
        private int _carryCount;

        private float[] _matL = Array.Empty<float>();
        private float[] _matR = Array.Empty<float>();
        private int _matInCh = -1;
        private float _matLfe = float.NaN;

        public float LfeWeight
        {
            get { lock (_sync) return _lfeWeight; }
            set { lock (_sync) _lfeWeight = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f; }
        }

        public WaveFormat WaveFormat { get; }

        public MixMode Mode
        {
            get { lock (_sync) return _mode; }
            set
            {
                lock (_sync)
                {
                    if (_mode != value)
                    {
                        _mode = value;
                        _resetHaasDelay = true;
                    }
                }
            }
        }

        /// <summary>Ширина stereo для WideStero/NarrowStereo: 0=Mono, 1=Original, 2=Max Wide.</summary>
        public float Width
        {
            get { lock (_sync) return _width; }
            set { lock (_sync) _width = float.IsFinite(value) ? Math.Clamp(value, 0f, 2f) : 1.0f; }
        }

        public int InputChannels => Volatile.Read(ref _inChannels);

        public ChannelMixerProvider(ISampleProvider source, MixMode mode = MixMode.Passthrough)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _inChannels = source.WaveFormat.Channels;
            _mode = mode;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, OutputChannels);
            _haasDelay = new float[Math.Max(1, source.WaveFormat.SampleRate * HaasMs / 1000)];
        }

        /// <summary>
        /// Горячая замена источника (вызывается из ReplaceSource в SurroundProvider).
        /// Частота дискретизации должна совпадать: WaveFormat уже закэширован ниже по цепочке.
        /// </summary>
        public void ReplaceSource(ISampleProvider newSource)
        {
            if (newSource == null) throw new ArgumentNullException(nameof(newSource));
            if (newSource.WaveFormat.SampleRate != WaveFormat.SampleRate)
                throw new ArgumentException(
                    $"Sample rate нового источника ({newSource.WaveFormat.SampleRate}) не совпадает с текущим ({WaveFormat.SampleRate}). Нужен ресемплинг до микшера.",
                    nameof(newSource));

            lock (_sync)
            {
                _source = newSource;
                Volatile.Write(ref _inChannels, newSource.WaveFormat.Channels);
                _resetHaasDelay = true;
                _resetCarry = true;
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset + count > buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(count));

            ISampleProvider src;
            MixMode mode;
            float width;
            float lfe;
            int inCh;
            bool resetDelay;
            bool resetCarry;

            lock (_sync)
            {
                src = _source;
                mode = _mode;
                width = _width;
                lfe = _lfeWeight;
                inCh = _inChannels;
                resetDelay = _resetHaasDelay;
                resetCarry = _resetCarry;
                _resetHaasDelay = false;
                _resetCarry = false;
            }

            if (inCh <= 0 || count < OutputChannels)
                return 0;

            if (resetDelay)
            {
                Array.Clear(_haasDelay, 0, _haasDelay.Length);
                _haasDelayPos = 0;
            }
            if (resetCarry)
                _carryCount = 0;
            if (_carry.Length < inCh)
            {
                _carry = new float[inCh];
                _carryCount = 0;
            }

            int frameCount = count / OutputChannels;
            int inSamplesReq = frameCount * inCh;

            float[] inBuf = ArrayPool<float>.Shared.Rent(inSamplesReq);
            try
            {
                // Хвост неполного кадра с прошлого чтения идет в начало буфера
                int total = _carryCount;
                if (total > 0)
                    Array.Copy(_carry, 0, inBuf, 0, total);

                int got = src.Read(inBuf, total, inSamplesReq - total);
                if (got > 0) total += got;

                // Нужен минимум один целый кадр; если источник отдает по крохам - дочитываем
                while (got > 0 && total < inCh)
                {
                    got = src.Read(inBuf, total, inSamplesReq - total);
                    if (got > 0) total += got;
                }

                if (total < inCh)
                {
                    _carryCount = 0; // источник закончился, неполный хвост отбрасываем
                    return 0;
                }

                int framesRead = total / inCh;
                int rem = total - framesRead * inCh;
                if (rem > 0)
                    Array.Copy(inBuf, framesRead * inCh, _carry, 0, rem);
                _carryCount = rem;

                int outSamples = framesRead * OutputChannels;

                if (inCh > 2)
                    EnsureMatrix(inCh, lfe);

                switch (mode)
                {
                    case MixMode.Passthrough:
                        if (inCh == 1)
                            MonoToWideStereo(inBuf, buffer, offset, framesRead, 0f);
                        else if (inCh == 2)
                            Buffer.BlockCopy(inBuf, 0, buffer, offset * sizeof(float), outSamples * sizeof(float));
                        else
                            SmartDownmix(inBuf, buffer, offset, framesRead, inCh, 1.0f);
                        break;

                    case MixMode.ForceMono:
                        MixToMono(inBuf, buffer, offset, framesRead, inCh);
                        break;

                    case MixMode.ForceStereo:
                        if (inCh == 1)
                            MonoToWideStereo(inBuf, buffer, offset, framesRead, 0.3f);
                        else if (inCh == 2)
                            Buffer.BlockCopy(inBuf, 0, buffer, offset * sizeof(float), outSamples * sizeof(float));
                        else
                            SmartDownmix(inBuf, buffer, offset, framesRead, inCh, 1.0f);
                        break;

                    case MixMode.WideStero:
                        if (inCh == 1)
                            MonoToWideStereo(inBuf, buffer, offset, framesRead, width * 0.5f);
                        else if (inCh == 2)
                            MidSideProcess(inBuf, buffer, offset, framesRead, width);
                        else
                            SmartDownmix(inBuf, buffer, offset, framesRead, inCh, width);
                        break;

                    case MixMode.NarrowStereo:
                    {
                        float narrow = Math.Clamp(width * 0.5f, 0f, 1f);
                        if (inCh == 1)
                            MonoToWideStereo(inBuf, buffer, offset, framesRead, 0.1f);
                        else if (inCh == 2)
                            MidSideProcess(inBuf, buffer, offset, framesRead, narrow);
                        else
                            SmartDownmix(inBuf, buffer, offset, framesRead, inCh, narrow);
                        break;
                    }

                    default:
                        Array.Clear(buffer, offset, outSamples);
                        break;
                }

                return outSamples;
            }
            finally
            {
                ArrayPool<float>.Shared.Return(inBuf);
            }
        }

        /// <summary>Пересобирает матрицу даунмикса, если изменилось число каналов или вес LFE.</summary>
        private void EnsureMatrix(int inCh, float lfe)
        {
            if (_matInCh == inCh && _matLfe == lfe)
                return;

            DownmixTables.BuildMatrix(inCh, lfe, out _matL, out _matR);
            _matInCh = inCh;
            _matLfe = lfe;
        }

        /// <summary>
        /// Mono -> Stereo с непрерывным Haas-эффектом (задержка на R-канале).
        /// </summary>
        private void MonoToWideStereo(float[] src, float[] dst, int offset, int frames, float widthFactor)
        {
            if (widthFactor <= 0f)
            {
                for (int i = 0; i < frames; i++)
                {
                    float direct = src[i];
                    dst[offset + i * 2] = direct;
                    dst[offset + i * 2 + 1] = direct;
                }
                return;
            }

            int delayLen = _haasDelay.Length;
            float dryMix = 1f - widthFactor * 0.5f;
            float wetMix = widthFactor * 0.5f;

            for (int i = 0; i < frames; i++)
            {
                float s = src[i];
                float delayed = _haasDelay[_haasDelayPos];
                _haasDelay[_haasDelayPos] = s;
                _haasDelayPos++;
                if (_haasDelayPos >= delayLen)
                    _haasDelayPos = 0;

                dst[offset + i * 2] = s;
                dst[offset + i * 2 + 1] = s * dryMix + delayed * wetMix;
            }
        }

        /// <summary>Любое число каналов -> Mono: стерео-даунмикс по матрице, затем (L+R)/2.</summary>
        private void MixToMono(float[] src, float[] dst, int offset, int frames, int inCh)
        {
            if (inCh == 1)
            {
                for (int i = 0; i < frames; i++)
                {
                    float s = src[i];
                    dst[offset + i * 2] = s;
                    dst[offset + i * 2 + 1] = s;
                }
                return;
            }

            if (inCh == 2)
            {
                for (int i = 0; i < frames; i++)
                {
                    float mono = (src[i * 2] + src[i * 2 + 1]) * 0.5f;
                    dst[offset + i * 2] = mono;
                    dst[offset + i * 2 + 1] = mono;
                }
                return;
            }

            // Mid = (L+R)/2, поэтому достаточно SmartDownmix с widthScale = 0
            SmartDownmix(src, dst, offset, frames, inCh, 0f);
        }

        /// <summary>
        /// Матричный даунмикс до stereo по ITU-R BS.775 (матрица собрана в EnsureMatrix).
        /// widthScale: 1.0 = нейтральный, >1 усиливает разнос каналов, 0 = моно.
        /// </summary>
        private void SmartDownmix(float[] src, float[] dst, int offset, int frames, int inCh, float widthScale)
        {
            float[] ml = _matL;
            float[] mr = _matR;

            for (int i = 0; i < frames; i++)
            {
                float L = 0f;
                float R = 0f;
                int baseIdx = i * inCh;
                for (int ch = 0; ch < inCh; ch++)
                {
                    float s = src[baseIdx + ch];
                    L += s * ml[ch];
                    R += s * mr[ch];
                }

                float mid = (L + R) * 0.5f;
                float side = (L - R) * 0.5f * widthScale;
                dst[offset + i * 2] = mid + side;
                dst[offset + i * 2 + 1] = mid - side;
            }
        }

        /// <summary>Mid/Side ширина для stereo-сигнала.</summary>
        private static void MidSideProcess(float[] src, float[] dst, int offset, int frames, float widthScale)
        {
            for (int i = 0; i < frames; i++)
            {
                float L = src[i * 2];
                float R = src[i * 2 + 1];
                float mid = (L + R) * 0.5f;
                float side = (L - R) * 0.5f * widthScale;
                dst[offset + i * 2] = mid + side;
                dst[offset + i * 2 + 1] = mid - side;
            }
        }
    }
}

#nullable restore

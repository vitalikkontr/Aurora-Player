#nullable enable

using NAudio.Wave;
using System;
using System.Buffers;
using System.Numerics;
using System.Threading;
using BiQuadFilter = NAudio.Dsp.BiQuadFilter;

namespace AuroraPlayer
{
        // ─── FFT Aggregator ───────────────────────────────────────────────────────────
        public class FftAggregator : ISampleProvider
        {
            private readonly ISampleProvider _source;
            private readonly float[] _fftBuffer;
            private readonly float[] _hannWindow;
            private readonly Complex[] _fftComplex;
            private readonly object _fftLock = new();
            private int _fftPos;
            private int _readCount;

            private const int FftSize = 1024;
            private const int FftSkipBuffers = 0;

            public WaveFormat WaveFormat => _source.WaveFormat;
            public float[] FftData { get; } = new float[FftSize / 2];
            private volatile bool _hasData;
            public bool HasData => _hasData;

            public FftAggregator(ISampleProvider source)
            {
                _source = source ?? throw new ArgumentNullException(nameof(source));
                _fftBuffer = new float[FftSize];
                _hannWindow = new float[FftSize];
                _fftComplex = new Complex[FftSize];

                for (int i = 0; i < FftSize; i++)
                    _hannWindow[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
            }

            public int Read(float[] buffer, int offset, int count)
            {
                int read = _source.Read(buffer, offset, count);
                if (read <= 0) return 0;

                _readCount++;
                if (_readCount % (FftSkipBuffers + 1) != 0)
                    return read;

                int channels = WaveFormat.Channels;
                if (channels <= 0) return read;

                int limit = read - (read % channels);
                for (int i = 0; i < limit; i += channels)
                {
                    float sample = 0f;
                    for (int ch = 0; ch < channels; ch++)
                    {
                        float s = buffer[offset + i + ch];
                        if (float.IsFinite(s)) sample += s;
                    }
                    sample /= channels;

                    _fftBuffer[_fftPos] = sample * _hannWindow[_fftPos];
                    _fftPos++;
                    if (_fftPos >= FftSize)
                    {
                        _fftPos = 0;
                        for (int j = 0; j < FftSize; j++)
                            _fftComplex[j] = new Complex(_fftBuffer[j], 0);
                        Fft(_fftComplex);

                        lock (_fftLock)
                        {
                            for (int j = 0; j < FftSize / 2; j++)
                                FftData[j] = (float)_fftComplex[j].Magnitude / FftSize;
                            _hasData = true;
                        }
                    }
                }
                return read;
            }

            public bool TryCopyFftData(float[] destination)
            {
                if (destination == null || destination.Length == 0) return false;
                lock (_fftLock)
                {
                    if (!_hasData) return false;
                    int len = Math.Min(destination.Length, FftData.Length);
                    Array.Copy(FftData, destination, len);
                    if (destination.Length > len)
                        Array.Clear(destination, len, destination.Length - len);
                    return true;
                }
            }

            private static void Fft(Complex[] x)
            {
                int n = x.Length;
                for (int i = 1, j = 0; i < n; i++)
                {
                    int bit = n >> 1;
                    for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                    j ^= bit;
                    if (i < j) (x[i], x[j]) = (x[j], x[i]);
                }
                for (int len = 2; len <= n; len <<= 1)
                {
                    double ang = -2 * Math.PI / len;
                    var wlen = new Complex(Math.Cos(ang), Math.Sin(ang));
                    for (int i = 0; i < n; i += len)
                    {
                        var w = Complex.One;
                        for (int j = 0; j < len / 2; j++)
                        {
                            var u = x[i + j];
                            var v = x[i + j + len / 2] * w;
                            x[i + j] = u + v;
                            x[i + j + len / 2] = u - v;
                            w *= wlen;
                        }
                    }
                }
            }
        }
    }


#nullable restore

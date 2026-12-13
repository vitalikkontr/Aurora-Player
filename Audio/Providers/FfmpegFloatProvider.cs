#nullable enable

using NAudio.Wave;
using System;
using System.Buffers;
using System.Numerics;
using System.Threading;
using BiQuadFilter = NAudio.Dsp.BiQuadFilter;

namespace AuroraPlayer
{
        // ─── FfmpegFloatProvider ──────────────────────────────────────────────────────
        public class FfmpegFloatProvider : ISampleProvider
        {
            private readonly WaveStream _source;
            private readonly byte[] _tailBytes;
            private readonly int _frameAlign;
            private int _tailLength;

            public WaveFormat WaveFormat { get; }

            public FfmpegFloatProvider(WaveStream source)
            {
                _source = source ?? throw new ArgumentNullException(nameof(source));
                WaveFormat = source.WaveFormat;
                _frameAlign = Math.Max(4, WaveFormat.BlockAlign);
                _tailBytes = new byte[_frameAlign];
            }

            public int Read(float[] buffer, int offset, int count)
            {
                if (buffer == null) throw new ArgumentNullException(nameof(buffer));
                if (offset < 0 || count <= 0 || offset >= buffer.Length) return 0;

                int maxSamples = buffer.Length - offset;
                int samplesToRead = Math.Min(count, maxSamples);
                int channels = Math.Max(1, WaveFormat.Channels);
                if (samplesToRead >= channels)
                    samplesToRead -= samplesToRead % channels;

                int bytesToRead = samplesToRead * 4;
                if (bytesToRead <= 0) return 0;

                byte[] tmp = ArrayPool<byte>.Shared.Rent(bytesToRead);
                int bytesRead = 0;

                try
                {
                    if (_tailLength > 0)
                    {
                        int take = Math.Min(_tailLength, bytesToRead);
                        Buffer.BlockCopy(_tailBytes, 0, tmp, 0, take);
                        bytesRead = take;
                        if (take < _tailLength)
                            Buffer.BlockCopy(_tailBytes, take, _tailBytes, 0, _tailLength - take);
                        _tailLength -= take;
                    }

                    while (bytesRead < bytesToRead)
                    {
                        int got;
                        try { got = _source.Read(tmp, bytesRead, bytesToRead - bytesRead); }
                        catch (ObjectDisposedException) { break; }
                        if (got == 0) break;
                        bytesRead += got;
                    }

                    // Если пайп вернул неполный кадр — добираем до целого кадра (frameAlign байт)
                    while (bytesRead > 0 && bytesRead < _frameAlign && bytesRead < bytesToRead)
                    {
                        int got;
                        try { got = _source.Read(tmp, bytesRead, Math.Min(_frameAlign, bytesToRead) - bytesRead); }
                        catch (ObjectDisposedException) { break; }
                        if (got == 0) break;
                        bytesRead += got;
                    }

                    int alignedBytes = bytesRead - (bytesRead % _frameAlign);
                    int remainder = bytesRead - alignedBytes;
                    if (remainder > 0)
                    {
                        Buffer.BlockCopy(tmp, alignedBytes, _tailBytes, 0, remainder);
                        _tailLength = remainder;
                    }

                    if (alignedBytes > 0)
                        Buffer.BlockCopy(tmp, 0, buffer, offset * 4, alignedBytes);

                    return alignedBytes / 4;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(tmp);
                }
            }
        }
    }


#nullable restore

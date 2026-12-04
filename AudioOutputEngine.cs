#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NAudio.CoreAudioApi;

namespace AuroraPlayer
{
    public sealed class AudioDeviceInfo
    {
        /// <summary>Номера устройств WASAPI начинаются с этого значения (у WaveOut — индексы 0, 1, 2…, у «по умолчанию» — -1).</summary>
        public const int WasapiNumberBase = 1000;

        public int DeviceNumber { get; }
        public string Name { get; }

        /// <summary>Идентификатор endpoint-устройства Windows. Не null — устройство WASAPI, null — WaveOut (MME).</summary>
        public string? EndpointId { get; }

        public bool IsWasapi => EndpointId != null;

        public AudioDeviceInfo(int deviceNumber, string name, string? endpointId = null)
        {
            DeviceNumber = deviceNumber;
            Name = name;
            EndpointId = endpointId;
        }

        public override string ToString() => Name;
    }

    internal sealed class AudioOutputEngine : IDisposable
    {
        private sealed class SwappableSampleProvider : ISampleProvider
        {
            private readonly object _sync = new();
            private readonly object _readLock = new();
            private readonly ManualResetEventSlim _readIdle = new(true);

            private ISampleProvider? _source;
            private int _activeReads;
            private int _zeroReadStreak;
            private const int EndOfStreamZeroReads = 3;

            public WaveFormat WaveFormat { get; }

            public SwappableSampleProvider(WaveFormat waveFormat)
            {
                WaveFormat = waveFormat;
            }

            public void SetSource(ISampleProvider? source)
            {
                lock (_sync)
                {
                    _source = source;
                    _zeroReadStreak = 0;
                }
            }

            public void WaitForIdle(int timeoutMs = 500)
            {
                try { _readIdle.Wait(timeoutMs); }
                catch (ObjectDisposedException) { }
            }

            public void DisposeWaitHandle()
            {
                try { _readIdle.Dispose(); }
                catch { }
            }

            public event EventHandler? SourceReturnedZero;

            public int Read(float[] buffer, int offset, int count)
            {
                lock (_readLock)
                {
                    _activeReads++;
                    try { _readIdle.Reset(); } catch (ObjectDisposedException) { }
                }

                try
                {
                    ISampleProvider? source;
                    lock (_sync)
                    {
                        source = _source;
                    }

                    if (source == null) return 0;

                    int read = source.Read(buffer, offset, count);
                    if (read == 0)
                    {
                        bool shouldNotify = false;
                        lock (_sync)
                        {
                            if (!ReferenceEquals(_source, source))
                                return 0;

                            _zeroReadStreak++;
                            if (_zeroReadStreak < EndOfStreamZeroReads)
                            {
                                Array.Clear(buffer, offset, count);
                                return count;
                            }

                            _zeroReadStreak = 0;
                            shouldNotify = true;
                        }

                        if (shouldNotify)
                            SourceReturnedZero?.Invoke(this, EventArgs.Empty);
                    }
                    else
                    {
                        lock (_sync)
                        {
                            if (ReferenceEquals(_source, source))
                                _zeroReadStreak = 0;
                        }
                    }

                    return read;
                }
                finally
                {
                    lock (_readLock)
                    {
                        _activeReads--;
                        if (_activeReads <= 0)
                        {
                            _activeReads = 0;
                            try { _readIdle.Set(); } catch (ObjectDisposedException) { }
                        }
                    }
                }
            }
        }

        private readonly object _sync = new();
        private readonly WaveFormat _outputFormat;
        private readonly SwappableSampleProvider _router;
        private readonly EventHandler _sourceZeroHandler;
        private IWavePlayer? _output;          // WaveOutEvent (MME) или WasapiOut
        private MMDevice? _outputDevice;       // endpoint, который держит WasapiOut (освобождаем вместе с ним)
        private bool _disposed;
        private volatile bool _manualStop;
        private readonly int _desiredLatencyMs;

        public static IReadOnlyList<AudioDeviceInfo> EnumerateDevices()
        {
            var list = new List<AudioDeviceInfo>
            {
                new AudioDeviceInfo(-1, "По умолчанию (системное)")
            };

            int count;
            try { count = WaveOut.DeviceCount; }
            catch { return list; }

            for (int i = 0; i < count; i++)
            {
                try
                {
                    var caps = WaveOut.GetCapabilities(i);
                    string name = caps.ProductName?.TrimEnd('\0', ' ') ?? $"Устройство #{i}";
                    if (string.IsNullOrWhiteSpace(name))
                        name = $"Устройство #{i}";
                    list.Add(new AudioDeviceInfo(i, name));
                }
                catch { }
            }

            // WASAPI (общий режим): активные устройства вывода с полными именами, как в Windows
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                int w = 0;
                foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    using (dev)
                    {
                        string friendly;
                        string id;
                        try
                        {
                            friendly = dev.FriendlyName;
                            id = dev.ID;
                        }
                        catch { continue; }

                        if (string.IsNullOrWhiteSpace(friendly))
                            friendly = $"Устройство #{w}";
                        list.Add(new AudioDeviceInfo(AudioDeviceInfo.WasapiNumberBase + w, "WASAPI: " + friendly, id));
                        w++;
                    }
                }
            }
            catch (Exception ex)
            {
                App.Log($"AUDIO enumerate WASAPI FAILED: {ex.GetType().Name}: {ex.Message}");
            }

            return list;
        }

        /// <summary>Ищет устройство по сохранённому имени. null — не найдено (или «по умолчанию»).</summary>
        public static AudioDeviceInfo? FindDevice(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            foreach (var d in EnumerateDevices())
                if (d.DeviceNumber != -1 && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
                    return d;
            return null;
        }

        private static (int sampleRate, int channels) DetectOutputFormat(int fallbackSampleRate, int fallbackChannels)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var mix = device?.AudioClient?.MixFormat;
                if (mix == null)
                    return (fallbackSampleRate, fallbackChannels);

                int sampleRate = mix.SampleRate > 0 ? mix.SampleRate : fallbackSampleRate;
                int channels = mix.Channels > 0 ? Math.Clamp(mix.Channels, 1, 2) : fallbackChannels;
                return (sampleRate, channels);
            }
            catch
            {
                return (fallbackSampleRate, fallbackChannels);
            }
        }

        public event EventHandler? TrackEnded;

        /// <summary>Вывод аварийно остановился (устройство отключено/пропало). Приходит НЕ из UI-потока.</summary>
        public event EventHandler? OutputFailed;

        public PlaybackState PlaybackState
        {
            get
            {
                lock (_sync)
                {
                    if (_disposed || _output == null)
                        return PlaybackState.Stopped;
                    return _output.PlaybackState;
                }
            }
        }

        public AudioOutputEngine(int sampleRate = 48000, int channels = 2,
                                 int desiredLatencyMs = 200, AudioDeviceInfo? device = null)
        {
            // Запас под пики загрузки CPU (Photoshop и т.п.): ниже 300 мс на WaveOut/WASAPI-shared легко получить щелчки
            _desiredLatencyMs = Math.Max(300, desiredLatencyMs);
            var detected = DetectOutputFormat(sampleRate, channels);
            _outputFormat = WaveFormat.CreateIeeeFloatWaveFormat(detected.sampleRate, detected.channels);
            _router = new SwappableSampleProvider(_outputFormat);

            _sourceZeroHandler = (_, _) =>
            {
                if (!_manualStop && !_disposed)
                    TrackEnded?.Invoke(this, EventArgs.Empty);
            };
            _router.SourceReturnedZero += _sourceZeroHandler;

            _output = InitOutputWithFallback(device);
        }

        private IWavePlayer CreatePlayer(AudioDeviceInfo? device, out MMDevice? mmDevice)
        {
            mmDevice = null;

            if (device != null && device.IsWasapi)
            {
                using var enumerator = new MMDeviceEnumerator();
                var dev = enumerator.GetDevice(device.EndpointId!);
                try
                {
                    // Общий режим + событийная синхронизация. Если частота/каналы отличаются от формата устройства,
                    // WasapiOut сам подключает ресемплер.
                    var wasapi = new WasapiOut(dev, AudioClientShareMode.Shared, true, _desiredLatencyMs);
                    mmDevice = dev;
                    return wasapi;
                }
                catch
                {
                    try { dev.Dispose(); } catch { }
                    throw;
                }
            }

            return CreateWaveOut(device?.DeviceNumber ?? -1);
        }

        private void OnPlayerStopped(object? sender, StoppedEventArgs e)
        {
            if (e.Exception == null) return;

            App.Log($"AUDIO output stopped with error: {e.Exception.GetType().Name}: {e.Exception.Message}");

            // Устройство отключили во время игры: сообщаем наверх (блокировку _sync здесь не берём -
            // событие может прийти из потока воспроизведения, пока SwitchDevice держит _sync).
            if (_manualStop || _disposed) return;
            if (!ReferenceEquals(sender, Volatile.Read(ref _output))) return;
            OutputFailed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Аварийное восстановление: пересоздаёт вывод на системном устройстве и, если нужно, продолжает игру.
        /// Возвращает false, если поднять вывод не удалось.
        /// </summary>
        public bool RecoverToDefaultDevice(bool resume)
        {
            lock (_sync)
            {
                if (_disposed) return false;
                _manualStop = true;
                try
                {
                    DisposeCurrentOutput();
                    _output = InitOutputWithFallback(null);
                    if (_output == null) return false;
                    if (resume)
                    {
                        try { _output.Play(); }
                        catch (Exception ex)
                        {
                            App.Log($"AUDIO recover Play FAILED: {ex.GetType().Name}: {ex.Message}");
                            return false;
                        }
                    }
                    return true;
                }
                finally
                {
                    _manualStop = false;
                }
            }
        }

        private IWavePlayer? InitOutputWithFallback(AudioDeviceInfo? device)
        {
            IWavePlayer? player = null;
            MMDevice? mm = null;
            try
            {
                player = CreatePlayer(device, out mm);
                player.PlaybackStopped += OnPlayerStopped;
                player.Init(_router);
                _outputDevice = mm;
                return player;
            }
            catch (Exception ex)
            {
                App.Log($"AUDIO init '{device?.Name ?? "default"}' FAILED: {ex.GetType().Name}: {ex.Message}");
                try { player?.Dispose(); } catch { }
                try { mm?.Dispose(); } catch { }
                _outputDevice = null;

                // Не получилось (устройство занято/пропало/WASAPI недоступен) — откат на системное WaveOut
                if (device != null && device.DeviceNumber != -1)
                {
                    WaveOutEvent? fallback = null;
                    try
                    {
                        fallback = CreateWaveOut(-1);
                        fallback.PlaybackStopped += OnPlayerStopped;
                        fallback.Init(_router);
                        return fallback;
                    }
                    catch
                    {
                        try { fallback?.Dispose(); } catch { }
                    }
                }
                return null;
            }
        }

        /// <summary>Останавливает и освобождает текущий вывод. Вызывать под _sync.</summary>
        private void DisposeCurrentOutput()
        {
            var output = _output;
            var device = _outputDevice;
            _output = null;
            _outputDevice = null;

            if (output != null)
            {
                try { output.PlaybackStopped -= OnPlayerStopped; } catch { }
                try { output.Stop(); } catch { }
                _router.WaitForIdle(500);
                try { output.Dispose(); } catch { }
            }
            try { device?.Dispose(); } catch { }
        }

        public void SwitchDevice(AudioDeviceInfo? device)
        {
            lock (_sync)
            {
                if (_disposed) return;

                bool wasPlaying = false;
                if (_output != null)
                {
                    try { wasPlaying = _output.PlaybackState == PlaybackState.Playing; } catch { }
                }

                _manualStop = true;
                try
                {
                    DisposeCurrentOutput();

                    IWavePlayer? next = null;
                    MMDevice? nextDevice = null;
                    try
                    {
                        next = CreatePlayer(device, out nextDevice);
                        next.PlaybackStopped += OnPlayerStopped;
                        next.Init(_router);
                        _output = next;
                        _outputDevice = nextDevice;
                        next = null;
                        nextDevice = null;

                        if (wasPlaying)
                            _output.Play();
                    }
                    catch (Exception ex)
                    {
                        try { next?.Dispose(); } catch { }
                        try { nextDevice?.Dispose(); } catch { }
                        App.Log($"AUDIO SwitchDevice('{device?.Name ?? "default"}') FAILED: {ex.GetType().Name}: {ex.Message}");

                        DisposeCurrentOutput();
                        _output = InitOutputWithFallback(null);
                        if (_output == null)
                        {
                            App.Log("AUDIO SwitchDevice: fallback to default device also failed.");
                            return;
                        }

                        if (wasPlaying)
                        {
                            try { _output.Play(); } catch { }
                        }
                        throw;
                    }
                }
                finally
                {
                    _manualStop = false;
                }
            }
        }

        private WaveOutEvent CreateWaveOut(int deviceNumber)
        {
            return new WaveOutEvent
            {
                DeviceNumber = Math.Max(deviceNumber, -1),
                DesiredLatency = _desiredLatencyMs,
                NumberOfBuffers = 4,
            };
        }

        public void SetSource(ISampleProvider? source)
        {
            if (_disposed) return;
            _router.SetSource(source == null ? null : EnsureOutputFormat(source));
        }

        public void Play()
        {
            _manualStop = false;
            lock (_sync)
            {
                if (_disposed) return;
                // Вывод мог не подняться при старте (устройство было занято/отсутствовало) - пробуем ещё раз
                _output ??= InitOutputWithFallback(null);
                if (_output == null) return;
                _output.Play();
            }
        }

        public void Pause()
        {
            lock (_sync)
            {
                if (_disposed || _output == null) return;
                _output.Pause();
            }
        }

        public void Stop()
        {
            _manualStop = true;
            try
            {
                lock (_sync)
                {
                    if (!_disposed && _output != null)
                    {
                        try { _output.Stop(); } catch { }
                    }
                }
            }
            finally
            {
                _manualStop = false;
            }
        }

        public void StopAndWait()
        {
            _manualStop = true;
            try
            {
                _router.SetSource(null);
                lock (_sync)
                {
                    if (!_disposed && _output != null)
                    {
                        try { _output.Stop(); } catch { }
                    }
                }
                _router.WaitForIdle(500);
                WaitForWasapiStopped();
            }
            finally
            {
                _manualStop = false;
            }
        }

        // WaveOutEvent.Stop() синхронный, а WasapiOut.Stop() только просит поток остановиться.
        // Ждём фактической остановки (не дольше ~400 мс), чтобы следующий Play() не столкнулся с завершающимся потоком.
        private void WaitForWasapiStopped()
        {
            IWavePlayer? player;
            lock (_sync) player = _disposed ? null : _output;
            if (player is not WasapiOut) return;

            try
            {
                for (int i = 0; i < 40 && player.PlaybackState != PlaybackState.Stopped; i++)
                    Thread.Sleep(10);
            }
            catch { }
        }

        private ISampleProvider EnsureOutputFormat(ISampleProvider source)
        {
            ISampleProvider current = source;

            if (_outputFormat.Channels == 1)
            {
                // ChannelMixerProvider всегда отдаёт 2 канала, поэтому для моно-выхода
                // после него обязательно сводим стерео в моно (иначе формат не совпадёт с устройством).
                if (current.WaveFormat.Channels > 2)
                    current = new ChannelMixerProvider(current, MixMode.ForceStereo);
                if (current.WaveFormat.Channels == 2)
                    current = new StereoToMonoSampleProvider(current) { LeftVolume = 0.5f, RightVolume = 0.5f };
            }
            else
            {
                if (current.WaveFormat.Channels == 1)
                    current = new MonoToStereoSampleProvider(current);
                else if (current.WaveFormat.Channels > 2)
                    current = new ChannelMixerProvider(current, MixMode.ForceStereo);
            }

            if (current.WaveFormat.SampleRate != _outputFormat.SampleRate)
                current = new WdlResamplingSampleProvider(current, _outputFormat.SampleRate);

            return current;
        }

        public void Dispose()
        {
            IWavePlayer? output;
            MMDevice? outputDevice;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _manualStop = true;
                output = _output;
                outputDevice = _outputDevice;
                _output = null;
                _outputDevice = null;
            }

            _router.SourceReturnedZero -= _sourceZeroHandler;
            _router.SetSource(null);

            if (output != null)
            {
                try { output.Stop(); } catch { }
                _router.WaitForIdle(500);
                try { output.Dispose(); } catch { }
            }
            try { outputDevice?.Dispose(); } catch { }

            _router.DisposeWaitHandle();
            TrackEnded = null;
            OutputFailed = null;
        }
    }
}

#nullable restore
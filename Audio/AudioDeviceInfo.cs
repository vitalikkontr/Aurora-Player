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
}

#nullable restore

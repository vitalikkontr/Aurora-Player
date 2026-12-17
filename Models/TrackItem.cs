#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;

namespace AuroraPlayer
{
    public class TrackItem : INotifyPropertyChanged
    {
        private const int MaxCoverCacheEntries = 4096;

        private string _path = "";
        private string _title = "";
        private string _artist = "";
        private string _genre = "";
        private string _duration = "—";
        private string _format = "";
        private int _index;
        private string _color1 = "#1A1A3E";
        private string _color2 = "#2D1B4E";
        private string? _coverCacheKey;
        private BitmapSource? _coverDirect;

        private int _bitrate;
        private int _sampleRate;
        private int _bitsPerSample;
        private string _audioInfo = "";

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Path
        {
            get => _path;
            set => SetField(ref _path, value ?? "");
        }

        public string Title
        {
            get => _title;
            set => SetField(ref _title, value ?? "");
        }

        public string Artist
        {
            get => _artist;
            set => SetField(ref _artist, value ?? "");
        }

        public string Genre
        {
            get => _genre;
            set => SetField(ref _genre, value ?? "");
        }

        public string Duration
        {
            get => _duration;
            set => SetField(ref _duration, value ?? "—");
        }

        public string Format
        {
            get => _format;
            set
            {
                SetField(ref _format, value ?? "");
                UpdateAudioInfo();
            }
        }

        public int Index
        {
            get => _index;
            set => SetField(ref _index, value);
        }

        public string Color1
        {
            get => _color1;
            set => SetField(ref _color1, value ?? "#1A1A3E");
        }

        public string Color2
        {
            get => _color2;
            set => SetField(ref _color2, value ?? "#2D1B4E");
        }

        public int Bitrate
        {
            get => _bitrate;
            set
            {
                if (SetField(ref _bitrate, value))
                    UpdateAudioInfo();
            }
        }

        public int SampleRate
        {
            get => _sampleRate;
            set
            {
                if (SetField(ref _sampleRate, value))
                    UpdateAudioInfo();
            }
        }

        public int BitsPerSample
        {
            get => _bitsPerSample;
            set
            {
                if (SetField(ref _bitsPerSample, value))
                    UpdateAudioInfo();
            }
        }

        public string AudioInfo
        {
            get => _audioInfo;
            private set => SetField(ref _audioInfo, value ?? "");
        }

        private void UpdateAudioInfo()
        {
            var parts = new List<string>();

            if (_bitsPerSample > 0)
                parts.Add($"{_bitsPerSample}-bit");

            if (_sampleRate > 0)
            {
                if (_sampleRate >= 1000)
                    parts.Add($"{(_sampleRate / 1000.0):0.#} kHz");
                else
                    parts.Add($"{_sampleRate} Hz");
            }

            if (_bitrate > 0)
                parts.Add($"{_bitrate} kbps");

            AudioInfo = string.Join(" • ", parts);
        }

        public BitmapSource? CoverImage
        {
            get
            {
                string? key = Volatile.Read(ref _coverCacheKey);
                if (key != null && CoverCache.TryGetValue(key, out var bmp))
                    return bmp;

                return Volatile.Read(ref _coverDirect);
            }
            set
            {
                if (value != null && !value.IsFrozen && value.CanFreeze)
                {
                    try { value.Freeze(); }
                    catch { }
                }

                string? key = Volatile.Read(ref _coverCacheKey);
                if (key != null && value != null)
                {
                    bool isNew = !CoverCache.ContainsKey(key);
                    CoverCache[key] = value;
                    if (isNew)
                    {
                        _coverCacheOrder.Enqueue(key);
                        TrimCoverCacheIfNeeded();
                    }
                    Volatile.Write(ref _coverDirect, null);
                }
                else
                {
                    Volatile.Write(ref _coverDirect, value);
                }

                OnPropertyChanged();
            }
        }

        public string? CoverCacheKey
        {
            get => Volatile.Read(ref _coverCacheKey);
            set
            {
                string? prev = Volatile.Read(ref _coverCacheKey);
                if (string.Equals(prev, value, StringComparison.OrdinalIgnoreCase))
                    return;

                Volatile.Write(ref _coverCacheKey, value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(CoverImage));
            }
        }

        /// <summary>
        /// Принудительно уведомляет UI об обновлении обложки (когда она загрузилась в кэш).
        /// </summary>
        public void NotifyCoverChanged()
        {
            if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(NotifyCoverChanged));
                return;
            }
            OnPropertyChanged(nameof(CoverImage));
        }

        public static readonly ConcurrentDictionary<string, BitmapSource> CoverCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentQueue<string> _coverCacheOrder = new();

        public static void ClearCoverCache()
        {
            CoverCache.Clear();
            while (_coverCacheOrder.TryDequeue(out _)) { }
        }

        private static void TrimCoverCacheIfNeeded()
        {
            while (CoverCache.Count > MaxCoverCacheEntries &&
                   _coverCacheOrder.TryDequeue(out var oldest))
            {
                CoverCache.TryRemove(oldest, out _);
            }
        }

        private string _groupPath = "";
        private bool _isGroupStart;

        public string GroupPath
        {
            get => _groupPath;
            set
            {
                if (SetField(ref _groupPath, value ?? ""))
                {
                    OnPropertyChanged(nameof(GroupTitle));
                    OnPropertyChanged(nameof(GroupParent));
                    OnPropertyChanged(nameof(GroupMargin));
                }
            }
        }

        public bool IsTemporary { get; set; }

        public bool IsGroupStart
        {
            get => _isGroupStart;
            set => SetField(ref _isGroupStart, value);
        }

        public string GroupTitle =>
            _groupPath.Length == 0 ? "Отдельные файлы" : _groupPath[(_groupPath.LastIndexOf('\\') + 1)..];

        public string GroupParent
        {
            get
            {
                int i = _groupPath.LastIndexOf('\\');
                return i < 0 ? "" : _groupPath[..i].Replace("\\", " › ");
            }
        }

        public Thickness GroupMargin
        {
            get
            {
                int depth = 0;
                foreach (char ch in _groupPath)
                    if (ch == '\\') depth++;
                return new Thickness(Math.Min(depth, 6) * 10, 0, 0, 0);
            }
        }

        public TimeSpan CueStart { get; set; } = TimeSpan.Zero;
        public TimeSpan CueEnd { get; set; } = TimeSpan.Zero;
        public bool IsCue { get; set; } = false;

        private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
#nullable restore
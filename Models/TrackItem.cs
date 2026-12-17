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
        private string _genre = ""; // <--- Добавлено поле жанра
        private string _duration = "—";
        private string _format = "";
        private int _index;
        private string _color1 = "#1A1A3E";
        private string _color2 = "#2D1B4E";
        private string? _coverCacheKey;
        private BitmapSource? _coverDirect;

        // Новые поля качества звука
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

        /// <summary>Битрейт в kbps (например: 320, 1040)</summary>
        public int Bitrate
        {
            get => _bitrate;
            set
            {
                if (SetField(ref _bitrate, value))
                    UpdateAudioInfo();
            }
        }

        /// <summary>Частота дискретизации в Гц (например: 44100, 48000, 96000)</summary>
        public int SampleRate
        {
            get => _sampleRate;
            set
            {
                if (SetField(ref _sampleRate, value))
                    UpdateAudioInfo();
            }
        }

        /// <summary>Разрядность звука (например: 16, 24 бит)</summary>
        public int BitsPerSample
        {
            get => _bitsPerSample;
            set
            {
                if (SetField(ref _bitsPerSample, value))
                    UpdateAudioInfo();
            }
        }

        /// <summary>
        /// Готовая красивая строка качества для UI.
        /// Например: "MP3 • 320 kbps • 44.1 kHz" или "FLAC • 24-bit • 96.0 kHz • 2450 kbps"
        /// </summary>
        public string AudioInfo
        {
            get => _audioInfo;
            private set => SetField(ref _audioInfo, value ?? "");
        }

        private void UpdateAudioInfo()
        {
            var parts = new List<string>();

            // Убрали формат, оставляем только разрядность, частоту и битрейт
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

        /// <summary>
        /// Обложка из тегов. Null — показывать градиентную заглушку.
        /// </summary>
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

        /// <summary>Ключ кэша обложек (обычно путь к папке альбома).</summary>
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

        // ─── Структура папок ──────────────────────────────────────────────────────

        private string _groupPath = "";
        private bool _isGroupStart;

        /// <summary>
        /// Папка трека относительно добавленной корневой папки, включая её имя:
        /// «Музыка\Исполнитель\Альбом». Пусто — отдельный файл, добавленный без папки.
        /// </summary>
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

        /// <summary>Открыт из Проводника: не сохраняется и заменяется при следующем таком открытии.</summary>
        public bool IsTemporary { get; set; }

        /// <summary>Первый трек подряд идущей группы одной папки — над ним рисуется заголовок папки.</summary>
        public bool IsGroupStart
        {
            get => _isGroupStart;
            set => SetField(ref _isGroupStart, value);
        }

        /// <summary>Имя папки (последний сегмент пути) для заголовка группы.</summary>
        public string GroupTitle =>
            _groupPath.Length == 0 ? "Отдельные файлы" : _groupPath[(_groupPath.LastIndexOf('\\') + 1)..];

        /// <summary>Путь к папке выше: «Музыка › Исполнитель».</summary>
        public string GroupParent
        {
            get
            {
                int i = _groupPath.LastIndexOf('\\');
                return i < 0 ? "" : _groupPath[..i].Replace("\\", " › ");
            }
        }

        /// <summary>Отступ заголовка по глубине вложенности папки.</summary>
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

        // CUE: смещение внутри большого файла (TimeSpan.Zero = обычный файл)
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
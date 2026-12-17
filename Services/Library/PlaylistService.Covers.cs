#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using TagFile = TagLib.File;
using IOPath = System.IO.Path;

namespace AuroraPlayer
{
    /// <summary>
    /// Отвечает за формирование и наполнение плейлиста:
    /// чтение тегов, добавление файлов/папок/CUE.
    /// </summary>
    public partial class PlaylistService
    {
        /// <summary>
        /// Подгружает обложки в фоне (после восстановления сессии теги не читались).
        /// На каждую папку — не более 3 попыток, одна обложка на все треки папки.
        /// </summary>
        public Task LoadMissingCoversAsync(IReadOnlyList<TrackItem> items, CancellationToken cancellationToken = default)
        {
            var snapshot = items.ToList();

            return Task.Run(() =>
            {
                var groups = snapshot
                    .Where(t => !string.IsNullOrEmpty(t.CoverCacheKey) && t.CoverImage == null && !t.IsCue)
                    .GroupBy(t => t.CoverCacheKey!, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var g in groups)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    BitmapSource? cover = null;
                    int attempts = 0;
                    foreach (var t in g)
                    {
                        if (++attempts > 3) break;
                        try
                        {
                            using var tag = TagFile.Create(t.Path);
                            lock (CoverLock)
                                cover = TryGetOrLoadCoverFromTag(tag, g.Key);
                        }
                        catch { }
                        if (cover != null) break;
                    }

                    if (cover == null) continue;
                    foreach (var t in g)
                        t.CoverImage = cover;
                }
            }, cancellationToken);
        }

        /// <summary>Сортировка как в Проводнике: «Track 2» раньше «Track 10».</summary>
        internal sealed class NaturalPathComparer : IComparer<string>
        {
            public static readonly NaturalPathComparer Instance = new();

            [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            private static extern int StrCmpLogicalW(string x, string y);

            private static bool _nativeFailed;

            public int Compare(string? x, string? y)
            {
                if (ReferenceEquals(x, y)) return 0;
                if (x == null) return -1;
                if (y == null) return 1;

                if (!_nativeFailed)
                {
                    try { return StrCmpLogicalW(x, y); }
                    catch { _nativeFailed = true; }
                }
                return StringComparer.OrdinalIgnoreCase.Compare(x, y);
            }
        }

        // ─── Вспомогательные ─────────────────────────────────────────────────────

        public static string FixEncoding(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;

            bool hasHighLatin1 = false;
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c > 0xFF) return input;
                if (c >= 0x80) hasHighLatin1 = true;
            }
            if (!hasHighLatin1) return input;

            try
            {
                byte[] bytes = Latin1Encoding.GetBytes(input);
                string decoded = Cp1251Encoding.GetString(bytes);
                for (int i = 0; i < decoded.Length; i++)
                {
                    char c = decoded[i];
                    if ((c >= 'А' && c <= 'я') || c == 'ё' || c == 'Ё')
                        return decoded;
                }
            }
            catch { }

            return input;
        }

        public static string FormatTime(TimeSpan ts)
        {
            if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
            return $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";
        }

        private static BitmapSource? TryGetOrLoadCoverFromTag(TagFile tag, string coverKey)
        {
            if (TrackItem.CoverCache.TryGetValue(coverKey, out var cached))
                return cached;

            try
            {
                var pic = tag.Tag.Pictures?.FirstOrDefault();
                if (pic?.Data?.Data is not { Length: > 0 } bytes)
                    return null;

                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.DecodePixelWidth = 68;
                bmp.EndInit();
                bmp.Freeze();

                return bmp;
            }
            catch
            {
                return null;
            }

        }
    }
}
#nullable restore

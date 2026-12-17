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
    public partial class PlaylistService
    {
        private static readonly string[] CoverFileNames =
        {
            "cover.jpg", "cover.png", "cover.jpeg",
            "folder.jpg", "folder.png", "folder.jpeg",
            "front.jpg", "front.png", "front.jpeg",
            "albumart.jpg", "albumart.png",
            "album.jpg", "album.png",
            "artwork.jpg", "artwork.png"
        };

        private sealed class ReadOnlyFileAbstraction : TagFile.IFileAbstraction
        {
            public string Name { get; }
            public Stream ReadStream { get; }
            public Stream WriteStream => throw new NotSupportedException();

            public ReadOnlyFileAbstraction(string name, Stream stream)
            {
                Name = name;
                ReadStream = stream;
            }

            public void CloseStream(Stream stream) => stream.Dispose();
        }

        /// <summary>
        /// Преобразует массив байт картинки в замороженный BitmapImage.
        /// </summary>
        public static BitmapImage DecodeCover(byte[] bytes, int width)
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (width > 0) bmp.DecodePixelWidth = width;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        /// <summary>
        /// Фоновая загрузка обложек для всех треков альбома.
        /// </summary>
        public Task LoadMissingCoversAsync(IReadOnlyList<TrackItem> items, CancellationToken cancellationToken = default)
        {
            var snapshot = items.ToList();

            return Task.Run(() =>
            {
                var groups = snapshot
                    .Where(t => !string.IsNullOrEmpty(t.CoverCacheKey))
                    .GroupBy(t => t.CoverCacheKey!, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var g in groups)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // 1. Если обложка уже в кэше — обновляем все треки группы
                    if (TrackItem.CoverCache.TryGetValue(g.Key, out var existingBmp))
                    {
                        foreach (var t in g)
                            t.NotifyCoverChanged();
                        continue;
                    }

                    // 2. Ищем файл обложки в папке
                    byte[]? picBytes = FindFolderImageBytes(g.Key);

                    // 3. Если файла нет — перебираем треки папки, пока не найдем встроенную картинку
                    if (picBytes == null)
                    {
                        foreach (var t in g)
                        {
                            picBytes = ReadPicture(t.Path);
                            if (picBytes != null) break;
                        }
                    }

                    if (picBytes == null) continue;

                    try
                    {
                        var bmp = DecodeCover(picBytes, 68);
                        TrackItem.CoverCache[g.Key] = bmp;

                        foreach (var t in g)
                            t.NotifyCoverChanged();
                    }
                    catch { }
                }
            }, cancellationToken);
        }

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

        public static byte[]? FindCoverBytes(string path)
        {
            string? folder = IOPath.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder))
            {
                var folderImg = FindFolderImageBytes(folder);
                if (folderImg != null) return folderImg;
            }

            var own = ReadPicture(path);
            if (own != null) return own;

            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;

                return Directory.EnumerateFiles(folder)
                    .Where(f => SupportedExtSet.Contains(IOPath.GetExtension(f))
                                && !f.Equals(path, StringComparison.OrdinalIgnoreCase))
                    .Select(ReadPicture)
                    .FirstOrDefault(bytes => bytes != null);
            }
            catch
            {
                return null;
            }
        }

        public static byte[]? FindFolderImageBytes(string folderPath)
        {
            try
            {
                if (!Directory.Exists(folderPath)) return null;

                foreach (var name in CoverFileNames)
                {
                    string full = IOPath.Combine(folderPath, name);
                    if (File.Exists(full))
                        return File.ReadAllBytes(full);
                }

                var anyImg = Directory.EnumerateFiles(folderPath)
                    .FirstOrDefault(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                         f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                         f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase));
                if (anyImg != null && new FileInfo(anyImg).Length < 15 * 1024 * 1024)
                {
                    return File.ReadAllBytes(anyImg);
                }
            }
            catch { }
            return null;
        }

        private static byte[]? ReadPicture(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var tag = TagFile.Create(new ReadOnlyFileAbstraction(path, fs));
                var pics = tag.Tag.Pictures;
                if (pics == null || pics.Length == 0) return null;

                var pic = pics.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pics[0];
                return pic?.Data?.Data is { Length: > 0 } bytes ? bytes : null;
            }
            catch
            {
                return null;
            }
        }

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
                var folderImg = FindFolderImageBytes(coverKey);
                byte[]? bytes = folderImg;

                if (bytes == null && tag.Tag.Pictures is { Length: > 0 } pics)
                {
                    var pic = pics.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pics[0];
                    bytes = pic?.Data?.Data;
                }

                if (bytes is not { Length: > 0 })
                    return null;

                var bmp = DecodeCover(bytes, 68);
                TrackItem.CoverCache[coverKey] = bmp;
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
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
        static PlaylistService()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Latin1Encoding = Encoding.GetEncoding("iso-8859-1");
            Cp1251Encoding = Encoding.GetEncoding(1251);
        }

        private static readonly Encoding Latin1Encoding;
        private static readonly Encoding Cp1251Encoding;

        // Поддерживаемые расширения
        public static readonly string[] SupportedExt =
            { ".mp3", ".flac", ".wav", ".aiff", ".aif", ".ogg", ".opus",
              ".m4a", ".aac", ".wma", ".ape", ".mp4", ".m4b", ".wv" };

        public static readonly HashSet<string> SupportedExtSet =
            new(SupportedExt, StringComparer.OrdinalIgnoreCase);

        // Кэш обложек (TrackItem.CoverCache) не рассчитан на параллельный доступ,
        // а теги теперь читаются в несколько потоков — доступ к обложкам сериализуем.
        private static readonly object CoverLock = new();

        private static readonly string[] Grad1 =
            { "#1A1A3E","#2D1120","#0D2233","#2A1800","#0D2010","#1E1A00" };
        private static readonly string[] Grad2 =
            { "#2D1B4E","#4E1A35","#1A3D5C","#4A3000","#1A3D20","#3C3000" };

        // ─── Публичные методы ─────────────────────────────────────────────────────

        /// <summary>Создаёт один TrackItem из пути к файлу, читая теги.</summary>
        public TrackItem BuildTrackItem(string path, int index)
        {
            int safeIdx = Math.Max(0, index);
            string title = IOPath.GetFileNameWithoutExtension(path);
            string artist = "Неизвестен";
            string genre = "";
            string duration = "—";
            int bitrate = 0;
            int sampleRate = 0;
            int bitsPerSample = 0;
            BitmapSource? cover = null;

            // Ключ кэша обложек — папка файла (треки одного альбома делят одну BitmapSource)
            string coverKey = IOPath.GetDirectoryName(path) ?? path;

            try
            {
                using var tag = TagFile.Create(path);
                if (!string.IsNullOrWhiteSpace(tag.Tag.Title))
                    title = FixEncoding(tag.Tag.Title);

                if (tag.Tag.Performers?.Length > 0)
                {
                    var performers = tag.Tag.Performers
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Select(FixEncoding)
                        .ToArray();
                    if (performers.Length > 0)
                        artist = string.Join(", ", performers);
                }

                if (!string.IsNullOrWhiteSpace(tag.Tag.FirstGenre))
                    genre = FixEncoding(tag.Tag.FirstGenre);
                else if (tag.Tag.Genres?.Length > 0)
                    genre = FixEncoding(tag.Tag.Genres[0]);

                bitrate = tag.Properties.AudioBitrate;
                sampleRate = tag.Properties.AudioSampleRate;
                bitsPerSample = tag.Properties.BitsPerSample;

                var ts = tag.Properties.Duration;
                if (ts > TimeSpan.Zero)
                    duration = FormatTime(ts);

                lock (CoverLock)
                    cover = TryGetOrLoadCoverFromTag(tag, coverKey);
            }
            catch { }

            var item = new TrackItem
            {
                Path = path,
                Title = title,
                Artist = artist,
                Genre = genre,
                Duration = duration,
                Format = IOPath.GetExtension(path).TrimStart('.').ToUpperInvariant(),
                Index = safeIdx + 1,
                Color1 = Grad1[safeIdx % Grad1.Length],
                Color2 = Grad2[safeIdx % Grad2.Length],
                CoverCacheKey = coverKey,
                Bitrate = bitrate,
                SampleRate = sampleRate,
                BitsPerSample = bitsPerSample,
            };

            if (cover != null)
            {
                lock (CoverLock)
                    item.CoverImage = cover;
            }

            return item;
        }

        /// <summary>Строит список TrackItem из CUE-файла.</summary>
        public List<TrackItem> BuildCueItems(string cuePath, int startIndex)
        {
            var result = new List<TrackItem>();
            if (string.IsNullOrWhiteSpace(cuePath) || !File.Exists(cuePath))
                return result;

            var cueTracks = CueParser.Parse(cuePath);
            if (cueTracks == null || cueTracks.Count == 0)
                return result;

            int idx = Math.Max(0, startIndex);

            string? firstAudioWithFile = cueTracks
                .Select(ct => ct.AudioFile)
                .FirstOrDefault(f => !string.IsNullOrEmpty(f) && File.Exists(f));

            string? sharedCoverKey = !string.IsNullOrEmpty(firstAudioWithFile)
                ? (IOPath.GetDirectoryName(firstAudioWithFile) ?? firstAudioWithFile)
                : null;

            BitmapSource? sharedCover = null;
            TimeSpan totalAudioDur = TimeSpan.Zero;
            int cueBitrate = 0;
            int cueSampleRate = 0;
            int cueBitsPerSample = 0;
            string cueGenre = "";

            if (!string.IsNullOrEmpty(firstAudioWithFile))
            {
                try
                {
                    using var tag = TagFile.Create(firstAudioWithFile);
                    totalAudioDur = tag.Properties.Duration;
                    cueBitrate = tag.Properties.AudioBitrate;
                    cueSampleRate = tag.Properties.AudioSampleRate;
                    cueBitsPerSample = tag.Properties.BitsPerSample;
                    if (!string.IsNullOrWhiteSpace(tag.Tag.FirstGenre))
                        cueGenre = FixEncoding(tag.Tag.FirstGenre);

                    if (sharedCoverKey != null)
                        sharedCover = TryGetOrLoadCoverFromTag(tag, sharedCoverKey);
                }
                catch { }
            }

            foreach (var ct in cueTracks)
            {
                if (string.IsNullOrWhiteSpace(ct.AudioFile) || !File.Exists(ct.AudioFile))
                    continue;

                TimeSpan durTs = ct.End > ct.Start
                    ? ct.End - ct.Start
                    : (totalAudioDur > ct.Start ? totalAudioDur - ct.Start : TimeSpan.Zero);
                string dur = durTs > TimeSpan.Zero ? FormatTime(durTs) : "—";

                var item = new TrackItem
                {
                    Path = ct.AudioFile,
                    Title = string.IsNullOrWhiteSpace(ct.Title) ? $"Track {ct.Number}" : FixEncoding(ct.Title),
                    Artist = string.IsNullOrWhiteSpace(ct.Performer) ? "Неизвестен" : FixEncoding(ct.Performer),
                    Genre = cueGenre,
                    Duration = dur,
                    Format = IOPath.GetExtension(ct.AudioFile).TrimStart('.').ToUpperInvariant() + " CUE",
                    Index = idx + 1,
                    Color1 = Grad1[idx % Grad1.Length],
                    Color2 = Grad2[idx % Grad2.Length],
                    IsCue = true,
                    CueStart = ct.Start,
                    CueEnd = ct.End,
                    CoverCacheKey = sharedCoverKey,
                    Bitrate = cueBitrate,
                    SampleRate = cueSampleRate,
                    BitsPerSample = cueBitsPerSample,
                };

                if (sharedCover != null)
                    item.CoverImage = sharedCover;

                result.Add(item);
                idx++;
            }

            return result;
        }
    }
}
#nullable restore

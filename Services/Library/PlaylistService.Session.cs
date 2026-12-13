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
        // ─── Сохранение / восстановление сессии ───────────────────────────────────

        public static SavedTrackDto ToSaved(TrackItem t) => new()
        {
            Path = t.Path,
            Title = t.Title,
            Artist = t.Artist,
            Genre = t.Genre,
            Duration = t.Duration,
            Format = t.Format,
            Bitrate = t.Bitrate,
            SampleRate = t.SampleRate,
            BitsPerSample = t.BitsPerSample,
            IsCue = t.IsCue,
            CueStartTicks = t.CueStart.Ticks,
            CueEndTicks = t.CueEnd.Ticks,
            GroupPath = t.GroupPath,
        };

        /// <summary>Создаёт TrackItem из сохранённых данных без чтения тегов (мгновенно).</summary>
        public static TrackItem FromSaved(SavedTrackDto d, int index)
        {
            int idx = Math.Max(0, index);
            string coverKey = IOPath.GetDirectoryName(d.Path) ?? d.Path;

            var item = new TrackItem
            {
                Path = d.Path,
                Title = string.IsNullOrWhiteSpace(d.Title) ? IOPath.GetFileNameWithoutExtension(d.Path) : d.Title,
                Artist = string.IsNullOrWhiteSpace(d.Artist) ? "Неизвестен" : d.Artist,
                Genre = d.Genre ?? "",
                Duration = string.IsNullOrWhiteSpace(d.Duration) ? "—" : d.Duration,
                Index = idx + 1,
                Color1 = Grad1[idx % Grad1.Length],
                Color2 = Grad2[idx % Grad2.Length],
                IsCue = d.IsCue,
                CueStart = TimeSpan.FromTicks(Math.Max(0, d.CueStartTicks)),
                CueEnd = TimeSpan.FromTicks(Math.Max(0, d.CueEndTicks)),
                CoverCacheKey = coverKey,
                GroupPath = d.GroupPath ?? "",
                Bitrate = d.Bitrate,
                SampleRate = d.SampleRate,
                BitsPerSample = d.BitsPerSample,
            };
            // Format ставим после битрейта/частоты — он пересчитывает строку качества
            item.Format = string.IsNullOrWhiteSpace(d.Format)
                ? IOPath.GetExtension(d.Path).TrimStart('.').ToUpperInvariant()
                : d.Format;
            return item;
        }
    }
}
#nullable restore

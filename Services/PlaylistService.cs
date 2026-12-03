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
    public class PlaylistService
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

        /// <summary>
        /// Асинхронно сканирует папку, возвращает все треки (CUE имеют приоритет).
        /// Папка перебирается за один проход, теги читаются параллельно.
        /// progress: Total == 0 — идёт поиск файлов (Done = сколько аудио найдено),
        /// Total &gt; 0 — чтение тегов (готово / всего).
        /// </summary>
        public async Task<(List<TrackItem> Tracks, HashSet<string> CoveredFiles)> ScanFolderAsync(
            string folderPath, HashSet<string>? existingPaths, int startIndex,
            IProgress<(int Done, int Total)>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return (new List<TrackItem>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            var enumOpts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 32,   // защита от циклических ссылок/junction
            };

            return await Task.Run(() =>
            {
                var cueFiles = new List<string>();
                var audioFiles = new List<string>();
                int seen = 0;
                var swEnum = Stopwatch.StartNew();

                foreach (var f in Directory.EnumerateFiles(folderPath, "*", enumOpts))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string ext = IOPath.GetExtension(f);
                    if (ext.Equals(".cue", StringComparison.OrdinalIgnoreCase))
                        cueFiles.Add(f);
                    else if (SupportedExtSet.Contains(ext))
                        audioFiles.Add(f);
                    else
                        continue;

                    if ((++seen & 0x7F) == 0)
                        progress?.Report((seen, 0));
                }

                ScanLog($"Папка «{folderPath}»: аудио={audioFiles.Count}, cue={cueFiles.Count}, перебор {swEnum.ElapsedMilliseconds} мс");
                var result = BuildFromFiles(cueFiles, audioFiles, existingPaths, startIndex, progress, cancellationToken);
                ApplyFolderStructure(result.Tracks, folderPath);
                return result;
            }, cancellationToken);
        }

        /// <summary>
        /// Асинхронно строит треки из списка отдельных файлов (выбор в диалоге, drag-and-drop).
        /// Файлы .cue разворачиваются в треки, остальные читаются параллельно.
        /// </summary>
        public Task<(List<TrackItem> Tracks, HashSet<string> CoveredFiles)> ScanFilesAsync(
            IEnumerable<string> files, HashSet<string>? existingPaths, int startIndex,
            IProgress<(int Done, int Total)>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var list = files?.ToList() ?? new List<string>();

            return Task.Run(() =>
            {
                var cueFiles = new List<string>();
                var audioFiles = new List<string>();

                foreach (var f in list)
                {
                    if (string.IsNullOrWhiteSpace(f) || !File.Exists(f)) continue;
                    string ext = IOPath.GetExtension(f);
                    if (ext.Equals(".cue", StringComparison.OrdinalIgnoreCase)) cueFiles.Add(f);
                    else if (SupportedExtSet.Contains(ext)) audioFiles.Add(f);
                }

                return BuildFromFiles(cueFiles, audioFiles, existingPaths, startIndex, progress, cancellationToken,
                                      sortFiles: false);
            }, cancellationToken);
        }

        private (List<TrackItem> Tracks, HashSet<string> CoveredFiles) BuildFromFiles(
            List<string> cueFiles, List<string> audioFiles,
            HashSet<string>? existingPaths, int startIndex,
            IProgress<(int Done, int Total)>? progress,
            CancellationToken cancellationToken, bool sortFiles = true)
        {
            var tracks = new List<TrackItem>();
            var coveredFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            existingPaths ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int safeStart = Math.Max(0, startIndex);
            var swTotal = Stopwatch.StartNew();

            if (sortFiles)
            {
                cueFiles.Sort(NaturalPathComparer.Instance);
                audioFiles.Sort(NaturalPathComparer.Instance);
            }

            foreach (var cf in cueFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var items = BuildCueItems(cf, safeStart + tracks.Count);
                    foreach (var item in items)
                    {
                        coveredFiles.Add(item.Path);
                        if (!existingPaths.Contains(item.Path))
                            tracks.Add(item);
                    }
                }
                catch (Exception ex) { Debug.WriteLine($"CUE error ({cf}): {ex.Message}"); }
            }

            long cueMs = swTotal.ElapsedMilliseconds;

            var files = audioFiles
                .Where(f => !coveredFiles.Contains(f) && !existingPaths.Contains(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            int total = files.Length;
            progress?.Report((0, total));

            // Один файл с ошибкой не должен ломать загрузку всей папки;
            // порядок треков сохраняется (результат пишется по индексу).
            int baseIndex = safeStart + tracks.Count;
            var built = new TrackItem?[total];
            int done = 0;
            long lastReportTicks = 0;

            var options = new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4)
            };

            Parallel.For(0, total, options, i =>
            {
                long t0 = Environment.TickCount64;
                try { built[i] = BuildTrackItem(files[i], baseIndex + i); }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Track error ({files[i]}): {ex.Message}");
                    ScanLog($"Ошибка чтения: {files[i]}: {ex.Message}");
                }

                long spent = Environment.TickCount64 - t0;
                if (spent >= 1500)
                    ScanLog($"Медленный файл ({spent} мс): {files[i]}");

                int d = Interlocked.Increment(ref done);

                // Не чаще ~10 раз в секунду — иначе очередь сообщений UI забивается
                long now = Environment.TickCount64;
                long prev = Interlocked.Read(ref lastReportTicks);
                if (d == total || (now - prev >= 100 && Interlocked.CompareExchange(ref lastReportTicks, now, prev) == prev))
                    progress?.Report((d, total));
            });

            foreach (var t in built)
                if (t != null) tracks.Add(t);

            ScanLog($"Готово: cue={cueFiles.Count} (за {cueMs} мс), аудио={total}, треков={tracks.Count}, всего {swTotal.ElapsedMilliseconds} мс");
            return (tracks, coveredFiles);
        }

        // ─── Структура папок ──────────────────────────────────────────────────────

        /// <summary>
        /// Раскладывает треки папки по подпапкам: порядок «папка за папкой» (файлы одной папки идут подряд)
        /// и каждому треку проставляется GroupPath — путь от добавленной корневой папки, включая её имя.
        /// </summary>
        private static void ApplyFolderStructure(List<TrackItem> tracks, string rootFolder)
        {
            if (tracks.Count == 0) return;

            string root;
            try { root = IOPath.GetFullPath(rootFolder).TrimEnd('\\', '/'); }
            catch { return; }

            string rootName = IOPath.GetFileName(root);
            if (string.IsNullOrEmpty(rootName))
                rootName = root.TrimEnd(':', '\\', '/');   // корень диска «D:\» → «D»
            if (string.IsNullOrEmpty(rootName))
                rootName = "Корень";

            // OrderBy — устойчивая сортировка: внутри папки сохраняется прежний порядок (CUE, затем по имени)
            var sorted = tracks
                .OrderBy(t => IOPath.GetDirectoryName(t.Path) ?? "", FolderOrderComparer.Instance)
                .ToList();
            tracks.Clear();
            tracks.AddRange(sorted);

            var cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in tracks)
            {
                string dir = IOPath.GetDirectoryName(t.Path) ?? "";
                if (!cache.TryGetValue(dir, out var group))
                {
                    string rel;
                    try { rel = IOPath.GetRelativePath(root, dir); }
                    catch { rel = ".."; }

                    if (rel == "." || rel.Length == 0)
                        group = rootName;
                    else if (rel == ".." || rel.StartsWith("..\\") || rel.StartsWith("../") || IOPath.IsPathRooted(rel))
                        group = IOPath.GetFileName(dir);   // папка вне корня (ссылка/junction) — просто по имени
                    else
                        group = rootName + "\\" + rel.Replace('/', '\\');

                    cache[dir] = group;
                }
                t.GroupPath = group;
            }
        }

        /// <summary>
        /// Расставляет IsGroupStart: заголовок папки рисуется над первым треком каждой подряд идущей группы.
        /// Порядок треков не меняется (индексы воспроизведения остаются прежними).
        /// Если во вкладке меньше двух разных папок, заголовки не нужны.
        /// </summary>
        public static void RefreshGroups(IReadOnlyList<TrackItem> list, bool show)
        {
            bool needed = false;
            if (show && list.Count > 0)
            {
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < list.Count && keys.Count < 2; i++)
                    keys.Add(list[i].GroupPath);
                needed = keys.Count >= 2;
            }

            string? prev = null;
            for (int i = 0; i < list.Count; i++)
            {
                var t = list[i];
                string key = t.GroupPath;
                bool start = needed && (i == 0 ? key.Length > 0 : !string.Equals(key, prev, StringComparison.OrdinalIgnoreCase));
                t.IsGroupStart = start;
                prev = key;
            }
        }

        /// <summary>
        /// Строит дерево папок плейлиста по GroupPath треков. FirstIndex — индекс первого трека ветки,
        /// TrackCount — число треков в ветке. Состояние «развёрнуто» берётся из expandedState (по умолчанию — раскрыто всё).
        /// </summary>
        public static List<FolderNode> BuildFolderTree(IReadOnlyList<TrackItem> tracks, Dictionary<string, bool> expandedState)
        {
            var roots = new List<FolderNode>();
            var map = new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase);
            Action<string, bool> onChanged = (path, value) => expandedState[path] = value;

            for (int i = 0; i < tracks.Count; i++)
            {
                string key = tracks[i].GroupPath;

                if (key.Length == 0)
                {
                    if (!map.TryGetValue("", out var loose))
                    {
                        loose = new FolderNode { Name = "Отдельные файлы", Path = "", FirstIndex = i };
                        map[""] = loose;
                        roots.Add(loose);
                    }
                    loose.TrackCount++;
                    continue;
                }

                FolderNode? parent = null;
                int pos = 0;
                while (pos < key.Length)
                {
                    int next = key.IndexOf('\\', pos);
                    int end = next < 0 ? key.Length : next;
                    string path = key.Substring(0, end);

                    if (!map.TryGetValue(path, out var node))
                    {
                        // По умолчанию раскрыто всё дерево; ручные сворачивания запоминаются
                        bool expanded = expandedState.TryGetValue(path, out var saved) ? saved : true;
                        node = new FolderNode
                        {
                            Name = key.Substring(pos, end - pos),
                            Path = path,
                            FirstIndex = i,
                            IsExpanded = expanded,
                            ExpandedChanged = onChanged,
                        };
                        map[path] = node;
                        (parent == null ? roots : parent.Children).Add(node);
                    }

                    node.TrackCount++;
                    parent = node;
                    pos = end + 1;
                }
            }

            return roots;
        }

        private sealed class FolderOrderComparer : IComparer<string>
        {
            public static readonly FolderOrderComparer Instance = new();

            public int Compare(string? x, string? y)
            {
                if (ReferenceEquals(x, y)) return 0;

                var a = (x ?? "").Split('\\', '/');
                var b = (y ?? "").Split('\\', '/');
                int n = Math.Min(a.Length, b.Length);

                for (int i = 0; i < n; i++)
                {
                    int c = NaturalPathComparer.Instance.Compare(a[i], b[i]);
                    if (c != 0) return c;
                }

                // Папка выше идёт раньше своих подпапок
                return a.Length.CompareTo(b.Length);
            }
        }

        // ─── Лог сканирования: %AppData%\AuroraPlayer\aurora_scan.log ────────────────

        private static readonly object ScanLogLock = new();

        internal static void ScanLog(string message)
        {
            try
            {
                string dir = IOPath.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AuroraPlayer");
                Directory.CreateDirectory(dir);
                lock (ScanLogLock)
                    File.AppendAllText(IOPath.Combine(dir, "aurora_scan.log"),
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}\n");
            }
            catch { }
        }

        /// <summary>Проставляет сквозные номера и цвета-заглушки (после добавления/удаления дублей).</summary>
        public static void Renumber(IList<TrackItem> list, int from = 0)
        {
            for (int i = Math.Max(0, from); i < list.Count; i++)
            {
                var t = list[i];
                t.Index = i + 1;
                t.Color1 = Grad1[i % Grad1.Length];
                t.Color2 = Grad2[i % Grad2.Length];
            }
        }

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
        private sealed class NaturalPathComparer : IComparer<string>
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
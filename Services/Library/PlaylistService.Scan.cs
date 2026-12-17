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
        /// Асинхронно сканирует папку, возвращает все треки (CUE имеют приоритет).
        /// Папка перебирается за один проход, теги читаются параллельно.
        /// progress: Total == 0 — идёт поиск файлов (Done = сколько аудио найдено),
        /// Total &gt; 0 — чтение тегов (готово / всего).
        /// preserveStructure: true — треки получают GroupPath (папки в плейлисте);
        /// false — плоский список в том же порядке, без папок.
        /// </summary>
        public async Task<(List<TrackItem> Tracks, HashSet<string> CoveredFiles)> ScanFolderAsync(
            string folderPath, HashSet<string>? existingPaths, int startIndex,
            IProgress<(int Done, int Total)>? progress = null,
            CancellationToken cancellationToken = default,
            bool preserveStructure = true)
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
                ApplyFolderStructure(result.Tracks, folderPath, assignGroups: preserveStructure);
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
    }
}
#nullable restore

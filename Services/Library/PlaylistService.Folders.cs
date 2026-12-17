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
        // ─── Структура папок ──────────────────────────────────────────────────────

        /// <summary>
        /// Раскладывает треки папки по подпапкам: порядок «папка за папкой» (файлы одной папки идут подряд)
        /// и каждому треку проставляется GroupPath — путь от добавленной корневой папки, включая её имя.
        /// assignGroups == false — только порядок «папка за папкой», GroupPath остаётся пустым.
        /// </summary>
        private static void ApplyFolderStructure(List<TrackItem> tracks, string rootFolder, bool assignGroups)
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

            if (!assignGroups) return;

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
    }
}
#nullable restore

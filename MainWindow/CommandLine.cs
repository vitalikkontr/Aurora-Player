// MainWindow.cs — ядро: поля, конструктор, IVisualizerDataProvider
#nullable enable

using Microsoft.Win32;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace AuroraPlayer
{
    public partial class MainWindow : Window, IVisualizerDataProvider
    {
        /// <summary>
        /// Путь из командной строки. Если пункт Проводника записан без кавычек (… %1), путь с пробелами
        /// приходит разорванным на несколько аргументов — склеиваем их обратно.
        /// </summary>
        private static string ResolveCommandLinePath(string[] args)
        {
            string first = NormalizeIncomingPath(args[1]);
            if (Directory.Exists(first) || File.Exists(first))
                return first;

            string joined = NormalizeIncomingPath(string.Join(" ", args.Skip(1)));
            if (Directory.Exists(joined) || File.Exists(joined))
                return joined;

            return first;
        }

        /// <summary>
        /// Чистит путь из командной строки: кавычки, и корень диска — "D:\" в кавычках приходит как D:"
        /// (обратная косая + кавычка трактуются как экранирование).
        /// </summary>
        internal static string NormalizeIncomingPath(string? raw)
        {
            string p = (raw ?? "").Trim().Trim('"').Trim();
            if (p.Length == 2 && char.IsLetter(p[0]) && p[1] == ':')
                p += "\\";
            return p;
        }

        // ─── Открытие из Проводника (ПКМ, двойной клик, второй экземпляр) ─────────
        // Открытое живёт отдельно от ваших плейлистов: в пустой или одной общей вкладке. Это временные треки:
        // следующее открытие заменяет их, при выходе они не сохраняются. Проводник при нескольких
        // выделенных файлах присылает их по одному, поэтому сначала собираем их в одну порцию.
        private readonly List<string> _shellQueue = new();
        private bool _shellQueueBusy;
        private const int ShellBatchDelayMs = 600;

        public async void OpenFromCommandLine(string? arg)
        {
            if (string.IsNullOrWhiteSpace(arg))
                return;

            if (!Dispatcher.CheckAccess())
            {
                _ = Dispatcher.BeginInvoke(new Action(() => OpenFromCommandLine(arg)));
                return;
            }

            _shellQueue.Add(NormalizeIncomingPath(arg));
            if (_shellQueueBusy) return;   // путь заберёт уже идущая обработка
            _shellQueueBusy = true;

            try
            {
                // Пока не восстановлены сохранённые вкладки, не добавляем — иначе восстановление всё затрёт
                await _startupRestoreTask;

                while (_shellQueue.Count > 0)
                {
                    int count;
                    do
                    {
                        count = _shellQueue.Count;
                        await Task.Delay(ShellBatchDelayMs);
                    }
                    while (_shellQueue.Count != count);

                    if (_isClosingHandled) return;

                    var batch = _shellQueue.ToArray();
                    _shellQueue.Clear();
                    await AddAndPlayAsync(batch);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OpenFromCommandLine error: {ex}");
                ReportFolderError(ex);
            }
            finally
            {
                _shellQueueBusy = false;
            }
        }

        /// <summary>Открывает файлы и содержимое папок отдельно от плейлистов пользователя и запускает первый трек.</summary>
        private async Task AddAndPlayAsync(string[] paths)
        {
            var items = FilterItems(paths)
                .OrderBy(p => p, PlaylistService.NaturalPathComparer.Instance)
                .ToArray();
            var folders = items.Where(Directory.Exists).ToArray();
            var files = items.Where(File.Exists).ToArray();
            if (folders.Length == 0 && files.Length == 0) return;

            RemoveTemporaryTracks();
            var tab = PickShellTab();
            ActiveTab = tab;

            foreach (var folder in folders)
            {
                await AddFolderAsync(folder, targetTab: tab, preserveStructure: false, temporary: true);
                if (_isClosingHandled || !Tabs.Contains(tab)) return;
            }

            await AddFilesAsync(files, tab, temporary: true);
            if (_isClosingHandled || !Tabs.Contains(tab) || tab.Tracks.Count == 0) return;

            ActiveTab = tab;
            LoadTrackFromView(0, autoPlay: true);
            RestoreListSelection();
            ScrollListTo(0);
        }

        /// <summary>
        /// Вкладка для открытого из Проводника: прежняя такая же, иначе любая пустая, иначе новая.
        /// Во вкладки с треками пользователя ничего не подмешивается.
        /// </summary>
        private PlaylistTab PickShellTab()
        {
            static bool Free(PlaylistTab t) => !t.IsLoading && t.Tracks.Count == 0;

            var tab = Tabs.FirstOrDefault(t => t.IsShellTab && Free(t))
                      ?? (ActiveTab != null && Free(ActiveTab) ? ActiveTab : Tabs.FirstOrDefault(Free));
            if (tab == null)
            {
                tab = new PlaylistTab { Title = "Из Проводника", IsShellTab = true };
                Tabs.Add(tab);
            }
            return tab;
        }

        /// <summary>Убирает из всех вкладок то, что было открыто из Проводника в прошлый раз.</summary>
        private void RemoveTemporaryTracks()
        {
            foreach (var tab in Tabs)
            {
                if (!tab.Tracks.Any(t => t.IsTemporary)) continue;

                var keep = tab.Tracks.Where(t => !t.IsTemporary).ToList();

                // _currentIndex указывает в список играющей вкладки — переносим его или останавливаем звук
                if (ReferenceEquals(tab, PlayingTabEffective) && _currentIndex >= 0 && _currentIndex < tab.Tracks.Count)
                {
                    int newIndex = keep.IndexOf(tab.Tracks[_currentIndex]);
                    if (newIndex < 0)
                    {
                        StopEngine();
                        DisposeCachedReader();
                        SetPlaying(false);
                        _playingTab = null;
                    }
                    _currentIndex = newIndex;
                }

                tab.Tracks.Clear();
                tab.Tracks.AddRange(keep);
                PlaylistService.Renumber(tab.Tracks);
                PlaylistService.RefreshGroups(tab.Tracks, tab.ShowFolders);

                if (ReferenceEquals(tab, ActiveTab))
                {
                    RestoreListSelection();
                    UpdatePlaylistHeader();
                }
            }
        }

        // ─── Форматирование времени ───────────────────────────────────────────────
        private static string FormatTime(TimeSpan ts)
            => $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";

        // ─── Исправление кодировки тегов ─────────────────────────────────────────
        private static string FixEncoding(string input)
            => PlaylistService.FixEncoding(input);
    }
}

#nullable restore

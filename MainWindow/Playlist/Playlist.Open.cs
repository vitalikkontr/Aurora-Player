// MainWindow.Playlist.cs — управление плейлистом, файлы, drag-and-drop
#nullable enable

using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        private int _activeScans;

        // ─── Открытие файлов ──────────────────────────────────────────────────────

        private async void OpenFolder_Click(object s, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Выберите папку с музыкой", Multiselect = true };
            if (dlg.ShowDialog() != true) return;

            try
            {
                // Пустой плейлист — просто загружаем; иначе спрашиваем: добавить / заменить / в новую вкладку
                await ImportItemsAsync(dlg.FolderNames, DragDropKeyStates.None, target: null, allowNewTab: true);
            }
            catch (Exception ex)
            {
                ReportFolderError(ex);
            }
        }

        /// <summary>
        /// Открывает папку в отдельной вкладке (уже собранный плейлист не затирается).
        /// Загрузка привязана к вкладке: можно переключаться между вкладками и открывать другие папки.
        /// </summary>
        private void OpenFolderInNewTab(string folder, bool autoPlay)
        {
            try
            {
                string name = FolderDisplayName(folder);
                var tab = OpenInNewTabIfNotEmpty(string.IsNullOrWhiteSpace(name) ? $"Плейлист {Tabs.Count + 1}" : name);
                tab.SourceFolder = folder;
                _ = AddFolderAsync(folder, clearFirst: true, autoPlayFirst: autoPlay, targetTab: tab);
            }
            catch (Exception ex)
            {
                ReportFolderError(ex);
            }
        }

        private static string FolderDisplayName(string folder)
        {
            string trimmed = folder.TrimEnd(IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar);
            string name = IOPath.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? trimmed : name;   // корень диска: «D:»
        }

        /// <summary>Показывает ошибку открытия папки и пишет её в aurora_folder_error.log (рядом с настройками).</summary>
        private void ReportFolderError(Exception ex)
        {
            Debug.WriteLine($"Folder open error: {ex}");
            try
            {
                string dir = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AuroraPlayer");
                Directory.CreateDirectory(dir);
                File.AppendAllText(IOPath.Combine(dir, "aurora_folder_error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]\n{ex}\n\n");
            }
            catch { }

            if (!_isClosingHandled)
                MessageBox.Show(this, $"Не удалось открыть папку:\n\n{ex}", "Aurora Player", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>
        /// Если в активной вкладке уже есть плейлист (или он ещё загружается) — создаёт НОВУЮ вкладку и делает её
        /// активной, чтобы не затирать созданное. Пустая вкладка используется как есть. Возвращает вкладку для загрузки.
        /// </summary>
        private PlaylistTab OpenInNewTabIfNotEmpty(string title)
        {
            var current = ActiveTab;
            if (current != null && current.Tracks.Count == 0 && !current.IsLoading)
            {
                current.Title = title;
                return current;
            }

            var tab = new PlaylistTab { Title = title };
            Tabs.Add(tab);
            ActiveTab = tab;
            Dispatcher.BeginInvoke(new Action(() => TabsScroll.ScrollToRightEnd()),
                DispatcherPriority.Loaded);
            return tab;
        }

        private async void OpenFiles_Click(object s, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Multiselect = true,
                Filter = "Музыкальные файлы|" +
                         string.Join(";", PlaylistService.SupportedExt.Select(x => $"*{x}")) +
                         "|CUE листы|*.cue|Все файлы|*.*",
                Title = "Выберите файлы",
            };
            if (dlg.ShowDialog() != true) return;

            try
            {
                // Пустой плейлист — просто загружаем; иначе спрашиваем: добавить / заменить / в новую вкладку
                await ImportItemsAsync(dlg.FileNames, DragDropKeyStates.None, target: null, allowNewTab: true);
            }
            catch (Exception ex)
            {
                ReportFolderError(ex);
            }
        }

        // ─── Добавление треков ────────────────────────────────────────────────────

        private void AddTrack(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            string ext = IOPath.GetExtension(path);
            if (!PlaylistService.SupportedExtSet.Contains(ext)) return;
            if (Playlist.Any(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;

            int idx = Playlist.Count;
            var item = new PlaylistService().BuildTrackItem(path, idx);
            Playlist.Add(item);
            PlaylistService.RefreshGroups(Playlist, ActiveTab?.ShowFolders ?? true);
            UpdatePlaylistHeader();
        }

        private void AddCueFile(string cuePath)
        {
            if (string.IsNullOrWhiteSpace(cuePath) || !File.Exists(cuePath)) return;
            try
            {
                int idx = Playlist.Count;
                var items = new PlaylistService().BuildCueItems(cuePath, idx);
                if (items == null) return;

                foreach (var item in items)
                {
                    bool exists = Playlist.Any(t =>
                        t.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase) &&
                        t.CueStart == item.CueStart &&
                        t.CueEnd == item.CueEnd);
                    if (!exists)
                        Playlist.Add(item);
                }
                PlaylistService.RefreshGroups(Playlist, ActiveTab?.ShowFolders ?? true);
                UpdatePlaylistHeader();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AddCueFile error: {ex}");
            }
        }

        private Task AddFolderAsync(string path, bool clearFirst = false,
            int initialIndex = -1, double initialSeek = 0,
            bool autoPlayFirst = false, PlaylistTab? targetTab = null)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return Task.CompletedTask;

            return LoadIntoTabAsync(
                label: FolderDisplayName(path),
                tab: targetTab,
                clearFirst: clearFirst,
                initialIndex: initialIndex,
                initialSeek: initialSeek,
                autoPlayFirst: autoPlayFirst,
                lastFolder: path,
                scan: (existing, startIndex, progress, ct) =>
                    new PlaylistService().ScanFolderAsync(path, existing, startIndex, progress, ct));
        }

        private Task AddFilesAsync(IEnumerable<string> files, PlaylistTab? targetTab = null,
            bool clearFirst = false, bool autoPlayFirst = false)
        {
            var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            if (list.Count == 0) return Task.CompletedTask;

            return LoadIntoTabAsync(
                label: list.Count == 1 ? IOPath.GetFileName(list[0]) : $"{list.Count} файлов",
                tab: targetTab,
                clearFirst: clearFirst,
                initialIndex: -1,
                initialSeek: 0,
                autoPlayFirst: autoPlayFirst,
                lastFolder: null,
                scan: (existing, startIndex, progress, ct) =>
                    new PlaylistService().ScanFilesAsync(list, existing, startIndex, progress, ct));
        }
    }
}

#nullable restore

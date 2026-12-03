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

        /// <summary>
        /// Общая загрузка треков в конкретную вкладку. Результат всегда попадает в targetTab,
        /// даже если пользователь за это время переключился на другую вкладку.
        /// </summary>
        private async Task LoadIntoTabAsync(
            string label, PlaylistTab? tab, bool clearFirst, int initialIndex, double initialSeek,
            bool autoPlayFirst, string? lastFolder,
            Func<HashSet<string>, int, IProgress<(int Done, int Total)>, CancellationToken,
                 Task<(List<TrackItem> Tracks, HashSet<string> CoveredFiles)>> scan)
        {
            tab ??= ActiveTab ?? (Tabs.Count > 0 ? Tabs[0] : null);
            if (tab == null) return;

            var cts = tab.BeginScan(cancelPrevious: clearFirst);

            bool IsStale() => _isClosingHandled || cts.IsCancellationRequested || !Tabs.Contains(tab);
            bool IsActive() => ReferenceEquals(ActiveTab, tab);

            BeginScanUi();
            try
            {
                if (clearFirst)
                {
                    if (ReferenceEquals(tab, PlayingTabEffective))
                    {
                        _playingTab = null;
                        StopEngine();
                        DisposeCachedReader();
                        SetPlaying(false);
                        _currentIndex = -1;
                        InvalidateAlbumArt(clearSources: true);
                    }
                    tab.Tracks.Clear();
                    if (IsActive()) UpdatePlaylistHeader();
                }

                if (lastFolder != null) _lastFolder = lastFolder;
                else if (clearFirst) _lastFolder = null;

                ReportScanProgress(tab, label, 0, 0, searching: true);

                var existing = new HashSet<string>(
                    tab.Tracks.Select(t => t.Path), StringComparer.OrdinalIgnoreCase);

                // Progress создан в UI-потоке — обновления приходят в UI-поток
                var progress = new Progress<(int Done, int Total)>(p =>
                {
                    if (!IsStale())
                        ReportScanProgress(tab, label, p.Done, p.Total, searching: p.Total == 0);
                });

                int startIndex = tab.Tracks.Count;
                var (tracks, _) = await scan(existing, startIndex, progress, cts.Token);

                // Вкладку закрыли / окно закрывается / загрузку заменили другой — выходим
                if (IsStale())
                    return;

                // Один проход вместо Playlist.Any() для каждого трека (было O(n²))
                var toAdd = new List<TrackItem>(tracks?.Count ?? 0);
                if (tracks != null)
                {
                    var knownPlain = new HashSet<string>(
                        tab.Tracks.Where(t => !t.IsCue).Select(t => t.Path), StringComparer.OrdinalIgnoreCase);
                    var knownCue = new HashSet<(string, long, long)>(
                        tab.Tracks.Where(t => t.IsCue)
                                  .Select(t => (t.Path.ToLowerInvariant(), t.CueStart.Ticks, t.CueEnd.Ticks)));

                    foreach (var item in tracks)
                    {
                        if (!item.IsCue)
                        {
                            if (!knownPlain.Add(item.Path)) continue;
                        }
                        else if (!knownCue.Add((item.Path.ToLowerInvariant(), item.CueStart.Ticks, item.CueEnd.Ticks)))
                        {
                            continue;
                        }
                        toAdd.Add(item);
                    }
                }

                // Один Reset вместо тысяч Add — интерфейс не «замирает» на 3–4 тысячах треков
                int firstNew = tab.Tracks.Count;
                PlaylistService.ScanLog($"UI: в «{tab.Title}» добавляется треков: {toAdd.Count}");
                tab.Tracks.AddRange(toAdd);
                PlaylistService.Renumber(tab.Tracks, firstNew);
                PlaylistService.RefreshGroups(tab.Tracks, tab.ShowFolders);

                // Reset сбрасывает выделение в ListBox — возвращаем подсветку текущего трека
                if (IsActive())
                    RestoreListSelection();

                // Обложки не блокируют загрузку: BuildTrackItem уже подтянул их из тегов,
                // а недостающие (например, из сохранённой сессии) догружаются в фоне.
                if (IsActive()) UpdatePlaylistHeader();

                if (toAdd.Count == 0 && tab.Tracks.Count == 0 && IsActive())
                {
                    PlaylistHeader.Text = "В папке не найдено поддерживаемых аудиофайлов";
                    SongTitle.Text = "Выберите музыку";
                    SongArtist.Text = "Добавьте папку или файл";
                }

                if (IsActive() && _currentIndex < 0 && tab.Tracks.Count > 0)
                {
                    int idx = initialIndex >= 0 && initialIndex < tab.Tracks.Count ? initialIndex : 0;
                    if (!clearFirst && _sessionRestoreDone && initialSeek == 0 && initialIndex < 0 && !autoPlayFirst)
                        return;
                    if (initialSeek > 0 || initialIndex >= 0)
                        _sessionRestoreDone = true;

                    LoadTrackFromView(idx, autoPlay: autoPlayFirst, seekSeconds: initialSeek);
                }
            }
            catch (OperationCanceledException)
            {
                // загрузку отменили (открыли другую папку / закрыли вкладку) — это не ошибка
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadIntoTabAsync error: {ex}");
                if (!_isClosingHandled)
                {
                    if (IsActive()) PlaylistHeader.Text = $"Ошибка загрузки: {ex.Message}";
                    ReportFolderError(ex);
                }
            }
            finally
            {
                tab.EndScan(cts);
                EndScanUi();

                // Если загрузка отменена/пуста, заголовки не должны остаться на «Загрузка…»
                if (!_isClosingHandled && IsActive() && !tab.IsLoading && _currentIndex < 0)
                {
                    UpdatePlaylistHeader();
                    if (tab.Tracks.Count == 0)
                    {
                        SongTitle.Text = "Выберите музыку";
                        SongArtist.Text = "Добавьте папку или файл";
                    }
                }
            }
        }

        // ─── Видимый ход загрузки ────────────────────────────────────────────────

        // Заголовок плейлиста в покое еле виден (alpha 25%) — на время загрузки делаем его заметным
        private static readonly Brush ScanHeaderBrush = CreateScanHeaderBrush();
        private Brush? _headerNormalBrush;

        private static Brush CreateScanHeaderBrush()
        {
            var b = new SolidColorBrush(Color.FromRgb(0xC0, 0xB8, 0xFF));
            b.Freeze();
            return b;
        }

        private void BeginScanUi()
        {
            if (Interlocked.Increment(ref _activeScans) == 1)
            {
                TaskbarItemInfo ??= new System.Windows.Shell.TaskbarItemInfo();
                TaskbarItemInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Indeterminate;

                _headerNormalBrush = PlaylistHeader.Foreground;
                PlaylistHeader.Foreground = ScanHeaderBrush;
                ScanProgress.IsIndeterminate = true;
                ScanProgress.Visibility = Visibility.Visible;
            }
        }

        private void EndScanUi()
        {
            if (Interlocked.Decrement(ref _activeScans) <= 0)
            {
                _activeScans = 0;

                ScanProgress.Visibility = Visibility.Collapsed;
                if (_headerNormalBrush != null)
                {
                    PlaylistHeader.Foreground = _headerNormalBrush;
                    _headerNormalBrush = null;
                }

                if (TaskbarItemInfo != null)
                {
                    TaskbarItemInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
                    TaskbarItemInfo.ProgressValue = 0;
                }
            }
        }

        /// <summary>Прогресс в заголовке плейлиста, на главной надписи плеера и в кнопке на панели задач.</summary>
        private void ReportScanProgress(PlaylistTab tab, string label, int done, int total, bool searching)
        {
            // Видимая полоса прогресса под заголовком плейлиста
            if (searching || total <= 0)
            {
                ScanProgress.IsIndeterminate = true;
            }
            else
            {
                ScanProgress.IsIndeterminate = false;
                ScanProgress.Maximum = total;
                ScanProgress.Value = Math.Min(done, total);
            }
            ScanProgress.Visibility = Visibility.Visible;

            if (TaskbarItemInfo != null)
            {
                if (searching || total <= 0)
                {
                    TaskbarItemInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Indeterminate;
                }
                else
                {
                    TaskbarItemInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Normal;
                    TaskbarItemInfo.ProgressValue = Math.Clamp((double)done / total, 0.0, 1.0);
                }
            }

            if (!ReferenceEquals(ActiveTab, tab)) return;

            string text = searching
                ? (done > 0 ? $"Поиск файлов… найдено {done}" : "Поиск файлов…")
                : $"Чтение тегов… {done} из {total}";

            PlaylistHeader.Text = $"{label}: {text}";

            // Пока трек не выбран, показываем ход загрузки и в главной надписи — её видно всегда
            if (_currentIndex < 0)
            {
                SongTitle.Text = "Загрузка…";
                SongArtist.Text = $"{label} · {text}";
            }
        }

        /// <summary>Возвращает в ListBox подсветку текущего трека после массового обновления списка.</summary>
        private void RestoreListSelection()
        {
            if (TrackList == null) return;

            _isProgrammaticSelection = true;
            try
            {
                TrackList.SelectedIndex = IsViewingPlaying && _currentIndex >= 0 && _currentIndex < Playlist.Count ? _currentIndex : -1;
            }
            finally
            {
                _isProgrammaticSelection = false;
            }
        }

        // ─── Drag & Drop ──────────────────────────────────────────────────────────

        // Обработчики Drop (окно, список, вкладки) — в MainWindow.DragDrop.cs

        // ─── Список треков (UI events) ────────────────────────────────────────────

        private void TrackList_SelectionChanged(object s, SelectionChangedEventArgs e)
        {
            if (_isProgrammaticSelection || _isTransitioning || _selectionChangedSuppressed) return;
            if (TrackList.SelectedIndex >= 0 &&
                TrackList.SelectedIndex < Playlist.Count &&
                (!IsViewingPlaying || TrackList.SelectedIndex != _currentIndex))
            {
                LoadTrackFromView(TrackList.SelectedIndex, autoPlay: true);
            }
        }

        private void TrackList_PreviewMouseLeftButtonDown(object s, MouseButtonEventArgs e)
        {
            if (_isProgrammaticSelection || _isTransitioning) return;

            // Клик по заголовку папки — не выбор трека: воспроизведение не запускаем
            for (var d = e.OriginalSource as DependencyObject; d != null && d is not ListBoxItem;
                 d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (d is FrameworkElement { Tag: "GroupHeader" })
                {
                    e.Handled = true;
                    return;
                }
            }

            var hit = e.OriginalSource as DependencyObject;
            while (hit != null && hit is not ListBoxItem)
            {
                hit = hit is Visual
                    ? VisualTreeHelper.GetParent(hit)
                    : LogicalTreeHelper.GetParent(hit);
            }
            if (hit is not ListBoxItem item) return;

            int idx = TrackList.ItemContainerGenerator.IndexFromContainer(item);
            if (idx < 0 || idx >= Playlist.Count) return;

            if (IsViewingPlaying && idx == _currentIndex)
            {
                if (!_isPlaying) PlayPause_Click(this, e);
                e.Handled = true;
                return;
            }

            _selectionChangedSuppressed = true;
            try
            {
                LoadTrackFromView(idx, autoPlay: true);
                e.Handled = true;
            }
            finally
            {
                Dispatcher.BeginInvoke(new Action(() => _selectionChangedSuppressed = false));
            }
        }

        private void TrackList_DoubleClick(object s, MouseButtonEventArgs e)
        {
            if (TrackList.SelectedIndex >= 0 && TrackList.SelectedIndex < Playlist.Count)
                LoadTrackFromView(TrackList.SelectedIndex, autoPlay: true);
        }

        private void ClearPlaylist_Click(object s, RoutedEventArgs e)
        {
            ActiveTab?.CancelScans();
            _lastFolder = null;

            if (!IsViewingPlaying)
            {
                Playlist.Clear();
                UpdatePlaylistHeader();
                return;
            }

            _timer.Stop();
            _vizTimer.Stop();
            _eqTimer.Stop();
            StopEngine();
            DisposeCachedReader();
            SetPlaying(false);

            Playlist.Clear();
            _currentIndex = -1;
            _playingTab = null;

            SongTitle.Text = "Выберите музыку";
            SongArtist.Text = "Добавьте папку или файл";
            MiniTitle.Text = "Aurora Player";
            MiniArtist.Text = "";
            FormatBadge.Text = "-";
            TagBitrate.Text = "-";
            TagGenre.Text = "-";
            CurrentTime.Text = "0:00";
            TotalTime.Text = "0:00";
            ProgressSlider.Maximum = 0;
            ProgressSlider.Value = 0;
            ProgressSlider.IsEnabled = false;

            InvalidateAlbumArt(clearSources: true);
            UpdatePlaylistHeader();
        }

        // ─── Заголовок плейлиста ──────────────────────────────────────────────────

        private void UpdatePlaylistHeader()
        {
            PlaylistHeader.Text = Playlist.Count == 0
                ? "Плейлист пуст"
                : $"Плейлист · {Playlist.Count} {TrackWord(Playlist.Count)}";
            UpdateFoldersButton();
            RefreshLibraryTree();
            UpdatePlayingTabMarker();
        }

        // ─── Библиотека: дерево папок ─────────────────────────────────────────────

        private bool IsLibraryOpen => LibraryPanel != null && LibraryPanel.Visibility == Visibility.Visible;

        private void LibraryToggle_Click(object s, RoutedEventArgs e) => SetLibraryOpen(!IsLibraryOpen);

        private void SetLibraryOpen(bool open)
        {
            LibraryPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            LibrarySplitter.Visibility = LibraryPanel.Visibility;
            LibraryButton.Opacity = open ? 1.0 : 0.6;

            if (open)
            {
                _libraryUserSized = false;      // при каждом открытии высота снова подгоняется под список
                RefreshLibraryTree();
            }
            else
            {
                LibraryRow.Height = new GridLength(0);
            }
        }

        // ─── Авто-высота панели библиотеки ───────────────────────────────────────
        // Панель сама подстраивается под длину списка папок (но не больше доли окна).
        // Если пользователь сам потянул разделитель — его размер не трогаем до следующего открытия.

        private bool _libraryUserSized;
        private bool _libraryFitPending;
        private const double LibraryMaxShare = 0.6;   // максимум от высоты области плейлиста
        private const double LibraryMinHeight = 48;

        private void LibrarySplitter_DragCompleted(object s, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
            => _libraryUserSized = true;

        private void LibraryTree_ExpandChanged(object s, RoutedEventArgs e) => FitLibraryHeight();

        private void FitLibraryHeight()
        {
            if (!IsLibraryOpen || _libraryUserSized || _libraryFitPending) return;

            _libraryFitPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _libraryFitPending = false;
                if (!IsLibraryOpen || _libraryUserSized) return;

                double content;
                if (LibraryEmpty.Visibility == Visibility.Visible)
                {
                    content = 60;
                }
                else
                {
                    LibraryTree.Measure(new Size(Math.Max(1, LibraryPanel.ActualWidth), double.PositiveInfinity));
                    content = LibraryTree.DesiredSize.Height;
                }

                // padding панели (4+4) + рамка (1+1) + небольшой запас
                double wanted = content + 12;

                double area = (LibraryPanel.Parent as FrameworkElement)?.ActualHeight ?? 0;
                double max = area > 0 ? Math.Max(LibraryMinHeight, area * LibraryMaxShare) : 320;

                LibraryRow.Height = new GridLength(Math.Clamp(wanted, LibraryMinHeight, max));
            }), DispatcherPriority.Loaded);
        }

        private void RefreshLibraryTree()
        {
            if (!IsLibraryOpen) return;

            var tab = ActiveTab;
            var nodes = tab == null
                ? new List<FolderNode>()
                : PlaylistService.BuildFolderTree(tab.Tracks, tab.FolderExpanded);

            LibraryTree.ItemsSource = nodes;
            LibraryEmpty.Visibility = nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FitLibraryHeight();
        }

        // Клик по папке — список прокручивается к её первому треку; двойной клик — трек готовится на паузе
        private void LibraryNode_MouseDown(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if ((s as FrameworkElement)?.DataContext is not FolderNode node) return;

            int idx = node.FirstIndex;
            if (idx < 0 || idx >= Playlist.Count) return;

            if (e.ClickCount >= 2)
            {
                e.Handled = true;   // двойной клик не должен ещё и сворачивать/разворачивать папку
                PrepareTrackPaused(idx);
                return;
            }

            ScrollListTo(idx);
        }

        private void PrepareTrackPaused(int idx)
        {
            if (!IsViewingPlaying || idx != _currentIndex)
            {
                _selectionChangedSuppressed = true;
                try
                {
                    LoadTrackFromView(idx, autoPlay: false);
                }
                finally
                {
                    Dispatcher.BeginInvoke(new Action(() => _selectionChangedSuppressed = false));
                }
            }

            ScrollListTo(idx);
        }

        // Сначала в конец, потом к цели — так цель оказывается у верхнего края списка
        private void ScrollListTo(int index)
        {
            var list = Playlist;
            if (index < 0 || index >= list.Count) return;

            var target = list[index];
            TrackList.ScrollIntoView(list[list.Count - 1]);
            Dispatcher.BeginInvoke(new Action(() => TrackList.ScrollIntoView(target)), DispatcherPriority.Background);
        }

        // ─── Заголовки папок (структура папок плейлиста) ──────────────────────────

        private void FoldersToggle_Click(object s, RoutedEventArgs e)
        {
            var tab = ActiveTab;
            if (tab == null) return;

            tab.ShowFolders = !tab.ShowFolders;
            PlaylistService.RefreshGroups(tab.Tracks, tab.ShowFolders);
            UpdateFoldersButton();
        }

        private void UpdateFoldersButton()
        {
            if (FoldersButton == null) return;

            bool on = ActiveTab?.ShowFolders ?? true;
            FoldersButton.Opacity = on ? 1.0 : 0.4;
            FoldersButton.ToolTip = on
                ? "Структура папок: показана (нажмите, чтобы скрыть заголовки)"
                : "Структура папок: скрыта (нажмите, чтобы показать заголовки)";
        }

        private static string TrackWord(int n)
        {
            if (n % 100 is >= 11 and <= 14) return "треков";
            return (n % 10) switch { 1 => "трек", 2 or 3 or 4 => "трека", _ => "треков" };
        }

        // ─── Resize полоса плейлиста ──────────────────────────────────────────────

        private bool _isResizingPlaylist;
        private double _resizeStartY;
        private double _resizeStartWindowHeight;
        private double _resizeContentHeight;

        private void PlaylistResize_MouseDown(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || _isMini) return;
            if (PresentationSource.FromVisual(this) == null) return;

            _isResizingPlaylist = true;
            _resizeStartY = PointToScreen(e.GetPosition(this)).Y;
            _resizeStartWindowHeight = ActualHeight;
            double trackH = TrackList != null && TrackList.ActualHeight > 0 ? TrackList.ActualHeight : 0;
            _resizeContentHeight = ActualHeight - trackH;
            MinHeight = 0;

            LostMouseCapture -= PlaylistResize_LostMouseCapture;
            LostMouseCapture += PlaylistResize_LostMouseCapture;
            CaptureMouse();
            e.Handled = true;
        }

        private void PlaylistResize_MouseMove(object s, MouseEventArgs e)
        {
            if (!_isResizingPlaylist) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                FinishPlaylistResize();
                return;
            }

            if (PresentationSource.FromVisual(this) is not PresentationSource src ||
                src.CompositionTarget == null)
                return;

            double dpiY = src.CompositionTarget.TransformToDevice.M22;
            if (dpiY <= 0) dpiY = 1.0;

            double deltaDip = (PointToScreen(e.GetPosition(this)).Y - _resizeStartY) / dpiY;
            double newH = _resizeStartWindowHeight + deltaDip;
            double minH = _resizeContentHeight > 0 ? _resizeContentHeight : 420;

            var wa = GetCurrentMonitorWorkAreaDip();
            double maxH = Math.Max(minH, wa.Bottom - Top);

            Height = Math.Clamp(newH, minH, maxH);
        }

        private void PlaylistResize_MouseUp(object s, MouseButtonEventArgs e)
        {
            FinishPlaylistResize();
        }

        private void PlaylistResize_LostMouseCapture(object sender, MouseEventArgs e)
        {
            FinishPlaylistResize();
        }

        private void FinishPlaylistResize()
        {
            if (!_isResizingPlaylist) return;
            _isResizingPlaylist = false;
            LostMouseCapture -= PlaylistResize_LostMouseCapture;
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            MinHeight = 0;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_isResizingPlaylist) PlaylistResize_MouseMove(this, e);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_isResizingPlaylist) PlaylistResize_MouseUp(this, e);
        }
    }
}

#nullable restore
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
        /// <summary>
        /// Общая загрузка треков в конкретную вкладку. Результат всегда попадает в targetTab,
        /// даже если пользователь за это время переключился на другую вкладку.
        /// </summary>
        private async Task LoadIntoTabAsync(
            string label, PlaylistTab? tab, bool clearFirst, int initialIndex, double initialSeek,
            bool autoPlayFirst, string? lastFolder,
            Func<HashSet<string>, int, IProgress<(int Done, int Total)>, CancellationToken,
                 Task<(List<TrackItem> Tracks, HashSet<string> CoveredFiles)>> scan,
            bool temporary = false)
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

                // Обычное добавление не считает временные треки «уже добавленными»: они станут постоянными
                var existing = new HashSet<string>(
                    tab.Tracks.Where(t => temporary || !t.IsTemporary).Select(t => t.Path), StringComparer.OrdinalIgnoreCase);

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

                    var temps = new Dictionary<(string, long, long), TrackItem>();
                    if (!temporary)
                        foreach (var t in tab.Tracks.Where(t => t.IsTemporary))
                            temps[(t.Path.ToLowerInvariant(), t.CueStart.Ticks, t.CueEnd.Ticks)] = t;

                    foreach (var item in tracks)
                    {
                        // Временный трек добавили через диалог или перетаскиванием — теперь он сохраняется
                        if (temps.Remove((item.Path.ToLowerInvariant(), item.CueStart.Ticks, item.CueEnd.Ticks), out var temp))
                        {
                            temp.IsTemporary = false;
                            temp.GroupPath = item.GroupPath;
                            continue;
                        }

                        item.IsTemporary = temporary;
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
    }
}

#nullable restore

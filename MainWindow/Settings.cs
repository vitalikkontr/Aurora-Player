// MainWindow.Settings.cs — сохранение и загрузка настроек
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        // Защитный флаг, предотвращающий перезапись настроек во время старта
        private bool _isLoadingSettings = false;

        // Идёт асинхронное восстановление вкладок — сохранять сессию в этот момент нельзя
        // (закрытие окна посреди восстановления затёрло бы сохранённые плейлисты пустыми).
        private bool _isRestoringTabs = false;

        public void SaveSettings()
        {
            // Не сохраняем, пока идёт чтение настроек и восстановление вкладок
            if (_isLoadingSettings || _isRestoringTabs)
                return;

            try
            {
                var gains = new float[5];
                for (int b = 0; b < 5; b++)
                {
                    double g = _eqValues != null && b < _eqValues.Length ? _eqValues[b] : 0;
                    gains[b] = double.IsFinite(g) ? (float)Math.Clamp(g, -12.0, 12.0) : 0f;
                }

                double pos = 0;
                string posSource = "none";

                if (_pendingSeekOnNextPlay is double pendingPos &&
                    double.IsFinite(pendingPos) && pendingPos > 0)
                {
                    pos = pendingPos;
                    posSource = $"pendingSeek={pendingPos:F3}";
                }
                else if (HasReader || (_cachedAudioReader != null && _cachedAudioPath != null))
                {
                    double sliderPos = (ProgressSlider != null && double.IsFinite(ProgressSlider.Value))
                        ? ProgressSlider.Value : 0;

                    double readerPos = HasReader
                        ? Math.Max(0, ReaderCurrentTime.TotalSeconds - _cueStart.TotalSeconds)
                        : Math.Max(0, _cachedAudioReader!.CurrentTime.TotalSeconds - _cueStart.TotalSeconds);

                    if (!double.IsFinite(readerPos)) readerPos = 0;

                    bool isFfmpegReader = _mfReader is FfmpegDecodeStream;

                    if (isFfmpegReader && readerPos > 0.5 &&
                        (sliderPos < 0.5 || Math.Abs(readerPos - sliderPos) > 1.0))
                        pos = readerPos;
                    else if (sliderPos > 0.5)
                        pos = sliderPos;
                    else if (readerPos > 0.5)
                        pos = readerPos;
                    else
                        pos = Math.Max(sliderPos, readerPos);

                    string ffmpegHint = isFfmpegReader ? " ffmpeg=True" : "";
                    posSource = $"slider={sliderPos:F3} reader={readerPos:F3} chosen={pos:F3} cueStart={_cueStart.TotalSeconds:F3}{ffmpegHint}";
                }

                if (!double.IsFinite(pos) || pos < 0) pos = 0;

                // Корректно получаем геометрию окна
                Rect bounds = WindowState == WindowState.Normal
                    ? new Rect(
                        double.IsFinite(Left) ? Left : 100,
                        double.IsFinite(Top) ? Top : 100,
                        double.IsFinite(ActualWidth) && ActualWidth > 0 ? ActualWidth : (double.IsFinite(Width) ? Width : 800),
                        double.IsFinite(ActualHeight) && ActualHeight > 0 ? ActualHeight : (double.IsFinite(Height) ? Height : 680))
                    : RestoreBounds;

                double winLeft = double.IsFinite(bounds.Left) ? bounds.Left : 100;
                double winTop = double.IsFinite(bounds.Top) ? bounds.Top : 100;

                double miniW = _isMini
                    ? (ActualWidth >= 260 ? ActualWidth : _miniPlayerWidth)
                    : _miniPlayerWidth;
                if (!double.IsFinite(miniW) || miniW < 260) miniW = 480;

                double winWidth = _isMini
                    ? miniW
                    : (double.IsFinite(bounds.Width) && bounds.Width >= 420 ? bounds.Width : 420);

                double winHeight = double.IsFinite(bounds.Height) && bounds.Height >= 300 ? bounds.Height : 680;

                // Сохраняем все вкладки и их треки
                // Вкладка «Из Проводника» без постоянных треков не сохраняется
                var tabsToSave = Tabs?.Where(t => !t.IsShellTab || t.Tracks.Any(x => !x.IsTemporary)).ToList();

                var savedTabs = tabsToSave != null && tabsToSave.Count > 0
                    ? tabsToSave.Select(tab => new SavedTabDto
                    {
                        Title = tab.Title,
                        SourceFolder = tab.SourceFolder,
                        ShowFolders = tab.ShowFolders,
                        // Треки целиком (теги + CUE-смещения): раньше сохранялись только пути без дублей,
                        // и CUE-альбомы после перезапуска превращались в один большой трек,
                        // а все теги при старте читались заново (при 3–4 тыс. файлов — долгое «зависание»)
                        Tracks = tab.Tracks?
                              .Where(t => !string.IsNullOrWhiteSpace(t.Path) && !t.IsTemporary)
                              .Select(PlaylistService.ToSaved)
                              .ToList() ?? new List<SavedTrackDto>()
                    }).ToList()
                    : new List<SavedTabDto> { new SavedTabDto { Title = "Плейлист 1" } };

                // Временные треки (открытые из Проводника) не сохраняются — поправляем позицию под сохраняемый список
                int lastIndex = _currentIndex;
                var playingList = PlayingList;
                if (lastIndex >= 0 && lastIndex < playingList.Count)
                {
                    if (playingList[lastIndex].IsTemporary)
                    {
                        lastIndex = 0;
                        pos = 0;
                    }
                    else
                    {
                        lastIndex -= playingList.Take(lastIndex).Count(t => t.IsTemporary);
                    }
                }

                var s = new AppSettings
                {
                    LastFolder = _lastFolder,
                    SavedTabs = savedTabs,
                    ActiveTabIndex = PlayingTabEffective != null && tabsToSave != null
                        ? Math.Max(0, tabsToSave.IndexOf(PlayingTabEffective)) : 0,
                    LastIndex = lastIndex,
                    LastPosition = pos,
                    Volume = double.IsFinite(_volume) ? Math.Clamp(_volume, 0.0, 1.0) : 0.75,
                    Shuffle = _shuffle,
                    Repeat = _repeat,
                    AlbumMode = _albumMode,
                    MinimizeToTray = _minimizeToTray,
                    SurroundOn = _surroundEnabled,
                    SurroundWidth = float.IsFinite(_surroundWidth) ? Math.Clamp(_surroundWidth, 0.0f, 1.0f) : 0.5f,
                    EqGains = gains,
                    EqPreset = _currentPreset,
                    VizMode = _vizSettings?.Mode ?? 0,
                    VizLeft = _vizSettings != null && double.IsFinite(_vizSettings.Left) ? _vizSettings.Left : 100,
                    VizTop = _vizSettings != null && double.IsFinite(_vizSettings.Top) ? _vizSettings.Top : 100,
                    VizWidth = _vizSettings != null && double.IsFinite(_vizSettings.Width) && _vizSettings.Width > 0 ? _vizSettings.Width : 760,
                    VizHeight = _vizSettings != null && double.IsFinite(_vizSettings.Height) && _vizSettings.Height > 0 ? _vizSettings.Height : 430,
                    MiniPlayerWidth = miniW,
                    MixMode = (int)_mixMode,
                    MixWidth = float.IsFinite(_mixWidth) ? Math.Clamp(_mixWidth, 0.0f, 2.0f) : 1.0f,
                    MixLfeWeight = float.IsFinite(_mixLfeWeight) ? Math.Clamp(_mixLfeWeight, 0.0f, 1.0f) : 0.0f,
                    WindowLeft = winLeft,
                    WindowTop = winTop,
                    WindowWidth = winWidth,
                    WindowHeight = winHeight,
                    IsMini = _isMini,
                    AudioDeviceName = _audioDeviceName,
                };

                SaveColorsToSettings(s);
                SettingsService.Save(s);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SaveSettings error: {ex}");
                FfmpegService.AppendDecodeLog($"SAVE_ERR {ex.Message}");
            }
        }

        /// <summary>
        /// Читает настройки. Возвращает задачу восстановления вкладок (завершается, когда плейлисты готовы).
        /// </summary>
        private Task LoadSettings()
        {
            Task restoreTask = Task.CompletedTask;
            _isLoadingSettings = true;
            try
            {
                var s = SettingsService.Load();
                if (s == null) return Task.CompletedTask;

                // ── Громкость и эффекты ──────────────────────────────────────
                _volume = double.IsFinite(s.Volume) ? Math.Clamp(s.Volume, 0.0, 1.0) : 0.75;
                _surroundEnabled = s.SurroundOn;
                _surroundWidth = float.IsFinite(s.SurroundWidth) ? Math.Clamp(s.SurroundWidth, 0.0f, 1.0f) : 0.5f;

                if (VolumeSlider != null)
                {
                    VolumeSlider.Value = Math.Clamp(_volume * 100.0, VolumeSlider.Minimum, VolumeSlider.Maximum);
                }
                UpdateSurroundButton();

                // ── Эквалайзер ───────────────────────────────────────────────
                _currentPreset = s.EqPreset;
                if (s.EqPreset >= 0 && s.EqPreset < EqPresets.Length)
                {
                    ApplyPreset(s.EqPreset);
                }
                else if (s.EqGains?.Length == 5)
                {
                    for (int b = 0; b < 5; b++)
                    {
                        float g = s.EqGains[b];
                        _eqValues[b] = float.IsFinite(g) ? Math.Clamp(g, -12f, 12f) : 0f;
                    }
                    BuildEqPanel();
                }
                else
                {
                    _currentPreset = -1;
                    UpdateAllPresetChips();
                }

                // ── Режимы воспроизведения ───────────────────────────────────
                if (s.Shuffle != _shuffle)
                    Shuffle_Click(this, new RoutedEventArgs());

                if (s.Repeat != _repeat)
                    Repeat_Click(this, new RoutedEventArgs());

                SetAlbumMode(s.AlbumMode);
                SetMinimizeToTray(s.MinimizeToTray);

                // ── Визуализатор ─────────────────────────────────────────────
                _vizSettings = new VisualizerSettings
                {
                    Mode = s.VizMode,
                    Left = double.IsFinite(s.VizLeft) ? s.VizLeft : 100,
                    Top = double.IsFinite(s.VizTop) ? s.VizTop : 100,
                    Width = double.IsFinite(s.VizWidth) && s.VizWidth > 0 ? s.VizWidth : 760,
                    Height = double.IsFinite(s.VizHeight) && s.VizHeight > 0 ? s.VizHeight : 430,
                };

                if (double.IsFinite(s.MiniPlayerWidth) && s.MiniPlayerWidth >= 260)
                    _miniPlayerWidth = s.MiniPlayerWidth;

                // ── Микшер ───────────────────────────────────────────────────
                _mixMode = Enum.IsDefined(typeof(MixMode), s.MixMode)
                    ? (MixMode)s.MixMode
                    : MixMode.Passthrough;
                _mixWidth = float.IsFinite(s.MixWidth) ? Math.Clamp(s.MixWidth, 0.0f, 2.0f) : 1.0f;
                _mixLfeWeight = float.IsFinite(s.MixLfeWeight) ? Math.Clamp(s.MixLfeWeight, 0.0f, 1.0f) : 0.0f;

                if (_channelMixer != null)
                {
                    _channelMixer.Mode = _mixMode;
                    _channelMixer.Width = _mixWidth;
                    _channelMixer.LfeWeight = _mixLfeWeight;
                }
                BuildMixerPanel();

                // ── Аудио-устройство ─────────────────────────────────────────
                if (!string.IsNullOrWhiteSpace(s.AudioDeviceName))
                {
                    _audioDeviceName = s.AudioDeviceName;
                    var savedDevice = AudioOutputEngine.FindDevice(_audioDeviceName);
                    if (savedDevice != null && _audioOutput != null)
                    {
                        try
                        {
                            _audioOutput.SwitchDevice(savedDevice);
                            _activeAudioDeviceNumber = savedDevice.DeviceNumber;
                        }
                        catch (Exception devEx)
                        {
                            // Устройство занято/недоступно: движок откатился на системное,
                            // остальные настройки (цвета, окно, плейлисты) продолжаем грузить.
                            Debug.WriteLine($"[AudioDevice] Сохранённое устройство недоступно: {devEx.Message}");
                            _activeAudioDeviceNumber = -1;
                        }
                    }
                }

                // ── Цвета темы ───────────────────────────────────────────────
                LoadColorsFromSettings(s);

                // ── Позиция окна ─────────────────────────────────────────────
                double vsLeft = SystemParameters.VirtualScreenLeft;
                double vsTop = SystemParameters.VirtualScreenTop;
                double vsRight = vsLeft + SystemParameters.VirtualScreenWidth;
                double vsBottom = vsTop + SystemParameters.VirtualScreenHeight;

                bool hasValidPos =
                    double.IsFinite(s.WindowLeft) && double.IsFinite(s.WindowTop) &&
                    s.WindowLeft >= vsLeft - 100 && s.WindowLeft < vsRight - 40 &&
                    s.WindowTop >= vsTop - 40 && s.WindowTop < vsBottom - 40;

                if (double.IsFinite(s.WindowHeight) && s.WindowHeight >= 300)
                    _fullPlayerHeight = s.WindowHeight;

                if (s.IsMini)
                {
                    if (hasValidPos)
                    {
                        _miniPlayerLeft = s.WindowLeft;
                        _miniPlayerTop = s.WindowTop;
                        Left = s.WindowLeft;
                        Top = s.WindowTop;
                    }

                    if (!_isMini)
                        MiniMode_Click(this, new RoutedEventArgs());
                }
                else
                {
                    if (double.IsFinite(s.WindowWidth) && s.WindowWidth >= 420)
                        Width = s.WindowWidth;
                    if (double.IsFinite(s.WindowHeight) && s.WindowHeight >= 300)
                        Height = s.WindowHeight;

                    if (hasValidPos)
                    {
                        Left = s.WindowLeft;
                        Top = s.WindowTop;
                        ClampWindowToWorkArea();
                    }
                }

                // ── Восстановление вкладок и треков ──────────────────────────
                int savedIndex = s.LastIndex;
                double savedPos = double.IsFinite(s.LastPosition) && s.LastPosition > 0 ? s.LastPosition : 0;
                _lastFolder = s.LastFolder;

                if (s.SavedTabs != null && s.SavedTabs.Count > 0)
                {
                    FfmpegService.AppendDecodeLog($"LOAD from SavedTabs count={s.SavedTabs.Count}");
                    restoreTask = RestoreTabsAsync(s, savedIndex, savedPos);
                }
                else if (!string.IsNullOrEmpty(s.LastFolder) && Directory.Exists(s.LastFolder))
                {
                    // Обратная совместимость для старых настроек с одной папкой
                    restoreTask = RestoreLastFolderAsync(s.LastFolder, savedIndex, savedPos);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadSettings error: {ex}");
            }
            finally
            {
                _isLoadingSettings = false;
            }

            return restoreTask;
        }

        private async Task RestoreLastFolderAsync(string folder, int savedIndex, double savedPos)
        {
            try
            {
                if (_isClosingHandled) return;
                await AddFolderAsync(folder,
                    initialIndex: savedIndex >= 0 ? savedIndex : 0,
                    initialSeek: savedPos);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadSettings folder restore error: {ex}");
            }
        }

        /// <summary>
        /// Восстанавливает вкладки. Проверка файлов и (для старого формата) чтение тегов идут в фоне,
        /// в интерфейс списки попадают одним Reset на вкладку.
        /// </summary>
        private async Task RestoreTabsAsync(AppSettings s, int savedIndex, double savedPos)
        {
            _isRestoringTabs = true;
            try
            {
                var saved = s.SavedTabs!;
                var service = new PlaylistService();

                var built = await Task.Run(() =>
                {
                    var result = new List<(string Title, string? Source, List<TrackItem> Items, bool ShowFolders)>();
                    foreach (var st in saved)
                    {
                        var items = new List<TrackItem>();

                        if (st.Tracks != null && st.Tracks.Count > 0)
                        {
                            foreach (var d in st.Tracks)
                            {
                                if (!string.IsNullOrWhiteSpace(d.Path) && File.Exists(d.Path))
                                    items.Add(PlaylistService.FromSaved(d, items.Count));
                            }
                        }
                        else if (st.Paths != null)
                        {
                            // Старый формат: только пути — теги читаем один раз, при следующем выходе сохранится новый формат
                            foreach (var path in st.Paths)
                            {
                                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                                try { items.Add(service.BuildTrackItem(path, items.Count)); }
                                catch (Exception ex) { Debug.WriteLine($"Restore track error ({path}): {ex.Message}"); }
                            }
                        }

                        result.Add((st.Title, st.SourceFolder, items, st.ShowFolders));
                    }
                    return result;
                });

                if (_isClosingHandled) return;

                Tabs.Clear();
                foreach (var (title, source, items, showFolders) in built)
                {
                    var tab = new PlaylistTab { Title = title, SourceFolder = source, ShowFolders = showFolders };
                    tab.Tracks.AddRange(items);
                    PlaylistService.RefreshGroups(tab.Tracks, tab.ShowFolders);
                    Tabs.Add(tab);
                }

                // Если по какой-то причине вкладок нет, создаём дефолтную
                if (Tabs.Count == 0)
                    Tabs.Add(new PlaylistTab { Title = "Плейлист 1" });

                int activeIdx = s.ActiveTabIndex >= 0 && s.ActiveTabIndex < Tabs.Count ? s.ActiveTabIndex : 0;
                ActiveTab = Tabs[activeIdx];

                if (Playlist.Count > 0)
                {
                    int idx = savedIndex >= 0 && savedIndex < Playlist.Count ? savedIndex : 0;
                    _sessionRestoreDone = true;
                    LoadTrackFromView(idx, autoPlay: false, seekSeconds: savedPos);
                    RestoreListSelection();
                }
                UpdatePlaylistHeader();

                // Обложки сохранённых треков догружаем в фоне — окно уже отзывчиво
                _ = LoadCoversInBackgroundAsync(Tabs.SelectMany(t => t.Tracks).ToList());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadSettings SavedTabs restore error: {ex}");
            }
            finally
            {
                _isRestoringTabs = false;
            }
        }

        private async Task LoadCoversInBackgroundAsync(IReadOnlyList<TrackItem> items)
        {
            try
            {
                await new PlaylistService().LoadMissingCoversAsync(items);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LoadCovers error: {ex.Message}");
            }
        }
    }
}
#nullable restore
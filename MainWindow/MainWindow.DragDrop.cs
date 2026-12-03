// MainWindow.DragDrop.cs — drag-and-drop и открытие файлов/папок.
// Добавление/замена НЕ запускает воспроизведение.
// Режимы загрузки в непустой плейлист: «Добавить», «Заменить», «В новую вкладку».
//   • обычный бросок           → спрашиваем (маленькое окно выбора);
//   • бросок с зажатым Shift   → сразу «Заменить»;
//   • бросок с зажатым Ctrl    → сразу «Добавить».
// Пустой плейлист выбора не требует — файлы просто загружаются.
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AuroraPlayer
{
    /// <summary>Что делать с содержимым плейлиста при загрузке новых файлов.</summary>
    internal enum LoadMode
    {
        Add,       // добавить к существующим трекам
        Replace,   // очистить плейлист и загрузить новое
        NewTab,    // создать новую вкладку
    }

    public partial class MainWindow
    {
        // ─── Диагностика drag-and-drop (лог: %AppData%\AuroraPlayer\aurora_dragdrop.log) ───

        private static readonly object DndLogLock = new();
        private static bool _dndLogStarted;

        private static bool IsProcessElevated()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private static void DndLog(string message)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AuroraPlayer");
                Directory.CreateDirectory(dir);

                lock (DndLogLock)
                {
                    string text = "";
                    if (!_dndLogStarted)
                    {
                        _dndLogStarted = true;
                        text += $"[{DateTime.Now:HH:mm:ss}] ===== запуск, от администратора: {IsProcessElevated()} =====\n";
                    }
                    text += $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n";
                    File.AppendAllText(System.IO.Path.Combine(dir, "aurora_dragdrop.log"), text);
                }
            }
            catch { }
        }

        // Самые ранние точки входа события: если здесь тихо — перетаскивание не доходит до WPF вообще
        protected override void OnPreviewDragEnter(DragEventArgs e)
        {
            DndLog($"PreviewDragEnter: файлы={HasDroppedFiles(e)}, форматы=[{string.Join(", ", e.Data.GetFormats())}], " +
                   $"над={e.OriginalSource?.GetType().Name}");
            base.OnPreviewDragEnter(e);
        }

        protected override void OnPreviewDrop(DragEventArgs e)
        {
            DndLog($"PreviewDrop: файлы={HasDroppedFiles(e)}, над={e.OriginalSource?.GetType().Name}");
            base.OnPreviewDrop(e);
        }

        // ─── Общие помощники ──────────────────────────────────────────────────────

        private static bool HasDroppedFiles(DragEventArgs e) =>
            e.Data.GetDataPresent(DataFormats.FileDrop);

        private static string[] ReadDroppedItems(DragEventArgs e)
        {
            try
            {
                return e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ReadDroppedItems error: {ex.Message}");
                return Array.Empty<string>();
            }
        }

        private static void AcceptFileDrop(DragEventArgs e)
        {
            e.Effects = HasDroppedFiles(e) ? PickDropEffect(e) : DragDropEffects.None;
            e.Handled = true;
        }

        private static DragDropEffects PickDropEffect(DragEventArgs e)
        {
            var allowed = e.AllowedEffects;
            if (allowed.HasFlag(DragDropEffects.Copy)) return DragDropEffects.Copy;
            if (allowed.HasFlag(DragDropEffects.Link)) return DragDropEffects.Link;
            if (allowed.HasFlag(DragDropEffects.Move)) return DragDropEffects.Move;
            return DragDropEffects.None;
        }

        private static bool IsAudioOrCue(string path)
        {
            string ext = System.IO.Path.GetExtension(path);
            return ext.Equals(".cue", StringComparison.OrdinalIgnoreCase)
                || PlaylistService.SupportedExtSet.Contains(ext);
        }

        /// <summary>Оставляет только папки, аудиофайлы и CUE — всё остальное (txt, jpg…) игнорируется.</summary>
        private static string[] FilterItems(IEnumerable<string>? items)
        {
            if (items == null) return Array.Empty<string>();
            return items
                .Where(i => !string.IsNullOrWhiteSpace(i) && (Directory.Exists(i) || IsAudioOrCue(i)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static string DescribeItems(string[] items)
        {
            if (items.Length == 1)
            {
                string p = items[0];
                return Directory.Exists(p)
                    ? $"Папка «{FolderDisplayName(p)}»"
                    : System.IO.Path.GetFileName(p);
            }

            int dirs = items.Count(Directory.Exists);
            int files = items.Length - dirs;
            var parts = new List<string>();
            if (dirs > 0) parts.Add($"папок: {dirs}");
            if (files > 0) parts.Add($"файлов: {files}");
            return string.Join(", ", parts);
        }

        private static string DescribeTarget(PlaylistTab tab) =>
            tab.Tracks.Count > 0
                ? $"В «{tab.Title}» уже {tab.Tracks.Count} {TrackWord(tab.Tracks.Count)}"
                : $"Плейлист «{tab.Title}» ещё загружается";

        // ─── Главный вход: файлы/папки → плейлист (drag-and-drop и диалоги открытия) ─

        /// <summary>
        /// Загружает файлы и папки в плейлист с учётом выбора пользователя.
        /// target == null — активная вкладка. allowNewTab — предлагать ли «В новую вкладку».
        /// </summary>
        private async Task ImportItemsAsync(IEnumerable<string>? rawItems, DragDropKeyStates keys,
                                            PlaylistTab? target, bool allowNewTab)
        {
            var items = FilterItems(rawItems);
            DndLog($"Import: после фильтра элементов={items.Length}");
            if (items.Length == 0) return;

            // Окно выбора нельзя показывать прямо из обработчика Drop: пока он не вернулся,
            // Проводник (источник перетаскивания) «висит». Возвращаем управление и продолжаем уже потом.
            await Task.Yield();

            if (_isClosingHandled) return;

            var tab = target ?? ActiveTab;
            if (tab == null) return;

            var mode = ResolveLoadMode(tab, items, keys, allowNewTab);
            DndLog($"Import: выбран режим={(mode?.ToString() ?? "Отмена")}");
            if (mode == null) return;   // «Отмена»

            if (mode.Value != LoadMode.NewTab && !ReferenceEquals(ActiveTab, tab))
                ActiveTab = tab;

            await LoadItemsAsync(items, tab, mode.Value);
        }

        private LoadMode? ResolveLoadMode(PlaylistTab tab, string[] items, DragDropKeyStates keys, bool allowNewTab)
        {
            // Пустой плейлист: «заменить» и «добавить» — одно и то же, спрашивать нечего
            if (tab.Tracks.Count == 0 && !tab.IsLoading)
                return LoadMode.Add;

            if (keys.HasFlag(DragDropKeyStates.ShiftKey)) return LoadMode.Replace;
            if (keys.HasFlag(DragDropKeyStates.ControlKey)) return LoadMode.Add;

            var dlg = new LoadModeDialog(this, DescribeTarget(tab), DescribeItems(items), allowNewTab);
            dlg.ShowDialog();
            return dlg.Result;
        }

        private async Task LoadItemsAsync(string[] items, PlaylistTab tab, LoadMode mode)
        {
            var folders = items.Where(Directory.Exists).ToList();
            var files = items.Where(i => !Directory.Exists(i)).ToList();

            if (mode == LoadMode.NewTab)
            {
                tab = OpenInNewTabIfNotEmpty($"Плейлист {Tabs.Count + 1}");
                mode = LoadMode.Add;
            }

            bool replace = mode == LoadMode.Replace;
            bool tabWasEmpty = tab.Tracks.Count == 0 && !tab.IsLoading;

            bool clear = replace;                    // очищаем только перед самой первой порцией
            bool nameFromFolder = tabWasEmpty;       // пустую вкладку называем по папке

            foreach (var folder in folders)
            {
                if (_isClosingHandled || !Tabs.Contains(tab)) return;

                if (nameFromFolder)
                {
                    tab.Title = FolderDisplayName(folder);
                    tab.SourceFolder = folder;
                    nameFromFolder = false;
                }
                else if (replace && clear)
                {
                    tab.SourceFolder = folder;
                }

                // Добавление музыки не запускает воспроизведение — Play жмёт сам пользователь
                await AddFolderAsync(folder, clearFirst: clear, autoPlayFirst: false, targetTab: tab);
                clear = false;
            }

            if (files.Count > 0)
            {
                if (_isClosingHandled || !Tabs.Contains(tab)) return;

                // Все отдельные файлы — одной загрузкой, а не по одному
                await AddFilesAsync(files, tab, clearFirst: clear, autoPlayFirst: false);
            }
        }

        /// <summary>Общий разбор события Drop: данные читаем сразу, до первого await.</summary>
        private async Task DropIntoAsync(DragEventArgs e, PlaylistTab? target, bool allowNewTab)
        {
            if (!HasDroppedFiles(e)) return;

            var items = ReadDroppedItems(e);
            var keys = e.KeyStates;

            try
            {
                await ImportItemsAsync(items, keys, target, allowNewTab);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Drop error: {ex}");
            }
        }

        // ─── Всё окно (подписано в конструкторе MainWindow) ───────────────────────

        private void Window_DragOver(object s, DragEventArgs e) => AcceptFileDrop(e);

        private async void Window_Drop(object s, DragEventArgs e)
        {
            e.Handled = true;   // Drop приходит и от списка, и от окна — обрабатываем один раз
            await DropIntoAsync(e, null, allowNewTab: true);
        }

        // ─── Список треков и пустая область плейлиста ─────────────────────────────

        private void TrackList_DragEnter(object s, DragEventArgs e)
        {
            AcceptFileDrop(e);
            if (HasDroppedFiles(e))
                TrackList.Opacity = 0.85;   // лёгкая подсветка «сюда можно бросить»
        }

        private void TrackList_DragOver(object s, DragEventArgs e) => AcceptFileDrop(e);

        private void TrackList_DragLeave(object s, DragEventArgs e) => TrackList.Opacity = 1.0;

        private async void TrackList_Drop(object s, DragEventArgs e)
        {
            e.Handled = true;
            TrackList.Opacity = 1.0;
            await DropIntoAsync(e, null, allowNewTab: true);
        }

        private void PlaylistArea_DragOver(object s, DragEventArgs e) => AcceptFileDrop(e);

        private async void PlaylistArea_Drop(object s, DragEventArgs e)
        {
            e.Handled = true;
            TrackList.Opacity = 1.0;
            await DropIntoAsync(e, null, allowNewTab: true);
        }

        // ─── Вкладка: бросок прямо на заголовок вкладки ───────────────────────────

        private void TabItem_DragOver(object s, DragEventArgs e) => AcceptFileDrop(e);

        private async void TabItem_Drop(object s, DragEventArgs e)
        {
            e.Handled = true;

            var tab = (s as FrameworkElement)?.DataContext as PlaylistTab;
            if (tab == null) return;

            await DropIntoAsync(e, tab, allowNewTab: false);
        }
    }

    /// <summary>
    /// Небольшое окно выбора «Добавить / Заменить / В новую вкладку». Строится кодом,
    /// чтобы не требовать отдельного XAML-файла.
    /// </summary>
    internal sealed class LoadModeDialog : Window
    {
        private static readonly Brush SurfaceBrush = Frozen(Color.FromRgb(0x14, 0x12, 0x2B));
        private static readonly Brush AccentBrush = Frozen(Color.FromRgb(0x7C, 0x6B, 0xFF));
        private static readonly Brush ButtonBrush = Frozen(Color.FromRgb(0x24, 0x20, 0x4A));
        private static readonly Brush ButtonHoverBrush = Frozen(Color.FromRgb(0x3A, 0x32, 0x78));
        private static readonly Brush MutedBrush = Frozen(Color.FromRgb(0xA8, 0x9F, 0xFF));

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>Выбранный режим; null — «Отмена» / закрыли окно.</summary>
        public LoadMode? Result { get; private set; }

        public LoadModeDialog(Window owner, string header, string summary, bool allowNewTab)
        {
            Title = "Aurora Player";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            Topmost = owner.Topmost;

            if (owner.IsVisible)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            var panel = new StackPanel { Width = 300 };

            panel.Children.Add(new TextBlock
            {
                Text = header,
                Foreground = Brushes.White,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });

            panel.Children.Add(new TextBlock
            {
                Text = "Загружаем: " + summary,
                Foreground = MutedBrush,
                FontSize = 11,
                Margin = new Thickness(0, 3, 0, 12),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var addButton = MakeButton("➕  Добавить к текущим трекам", LoadMode.Add, isDefault: true, isCancel: false);
            panel.Children.Add(addButton);
            panel.Children.Add(MakeButton("♻  Заменить плейлист", LoadMode.Replace, isDefault: false, isCancel: false));
            if (allowNewTab)
                panel.Children.Add(MakeButton("🗂  В новую вкладку", LoadMode.NewTab, isDefault: false, isCancel: false));
            panel.Children.Add(MakeButton("Отмена", null, isDefault: false, isCancel: true));

            Content = new Border
            {
                Background = SurfaceBrush,
                BorderBrush = AccentBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16),
                Child = panel,
            };

            Loaded += (_, _) => addButton.Focus();
        }

        private Button MakeButton(string text, LoadMode? mode, bool isDefault, bool isCancel)
        {
            var button = new Button
            {
                Content = text,
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(12, 8, 12, 8),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Foreground = Brushes.White,
                Background = isCancel ? Brushes.Transparent : ButtonBrush,
                BorderBrush = isDefault ? AccentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                FontSize = 12,
                Cursor = Cursors.Hand,
                IsDefault = isDefault,
                IsCancel = isCancel,
                Template = CreateButtonTemplate(),
            };

            button.Click += (_, _) =>
            {
                Result = mode;
                DialogResult = mode.HasValue;
            };

            return button;
        }

        // Свой шаблон кнопки: стандартный подсвечивает кнопку светло-голубым и ломает тёмную тему
        private static ControlTemplate CreateButtonTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border)) { Name = "bd" };
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, ButtonHoverBrush, "bd"));
            template.Triggers.Add(hover);

            return template;
        }
    }
}
#nullable restore

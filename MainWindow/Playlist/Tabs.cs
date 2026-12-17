// MainWindow.Tabs.cs — обработчики вкладок плейлиста
#nullable enable

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        private void AddTab_Click(object s, RoutedEventArgs e)
        {
            var tab = new PlaylistTab { Title = $"Плейлист {Tabs.Count + 1}" };
            Tabs.Add(tab);
            ActiveTab = tab;
            Dispatcher.BeginInvoke(new Action(() => TabsScroll.ScrollToRightEnd()),
                DispatcherPriority.Loaded);
        }

        private void Tab_Click(object s, RoutedEventArgs e)
        {
            if (s is FrameworkElement fe && fe.Tag is PlaylistTab tab)
                ActiveTab = tab;
        }

        private void CloseTab_Click(object s, RoutedEventArgs e)
        {
            if (s is not FrameworkElement fe || fe.Tag is not PlaylistTab tab) return;

            int idx = Tabs.IndexOf(tab);
            if (idx < 0) return;

            // Последняя вкладка: приложению нужна хотя бы одна, поэтому она не исчезает, а полностью
            // очищается и возвращается к исходному виду («Плейлист 1»). Раньше «×» на ней просто не работал —
            // чтобы избавиться от старого плейлиста, приходилось сначала создавать новую вкладку.
            if (Tabs.Count <= 1)
            {
                ClearPlaylist_Click(s, e);
                tab.Title = "Плейлист 1";
                tab.SourceFolder = null;
                tab.IsShellTab = false;
                tab.ShowFolders = true;
                tab.FolderExpanded.Clear();
                UpdatePlaylistHeader();
                return;
            }

            bool wasActive = tab == ActiveTab;

            // Закрываем вкладку, из которой играет музыка, пока открыта другая — останавливаем воспроизведение
            if (!wasActive && ReferenceEquals(tab, _playingTab))
            {
                _timer.Stop();
                StopEngine();
                DisposeCachedReader();
                SetPlaying(false);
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
                UpdatePlayingTabMarker();
            }

            tab.CancelScans();   // загрузка закрытой вкладки не должна продолжаться и попадать в другую
            Tabs.Remove(tab);

            if (wasActive)
                ActiveTab = Tabs[Math.Min(idx, Tabs.Count - 1)];
        }

        // ─── Прокрутка вкладок колёсиком (скроллбар скрыт) ───────────────────────
        private void TabsScroll_PreviewMouseWheel(object s, MouseWheelEventArgs e)
        {
            TabsScroll.ScrollToHorizontalOffset(TabsScroll.HorizontalOffset - e.Delta);
            e.Handled = true;
        }

        // ─── Переименование вкладки (двойной клик по названию) ───────────────────
        private void TabTitle_PreviewMouseLeftButtonDown(object s, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;
            if (s is FrameworkElement fe && fe.Tag is PlaylistTab tab)
            {
                tab.IsEditing = true;
                e.Handled = true;
            }
        }

        private void TabEditBox_IsVisibleChanged(object s, DependencyPropertyChangedEventArgs e)
        {
            if (s is TextBox tb && tb.IsVisible)
            {
                tb.Dispatcher.BeginInvoke(new Action(() =>
                {
                    tb.Focus();
                    tb.SelectAll();
                }), DispatcherPriority.Input);
            }
        }

        private void TabEditBox_LostFocus(object s, RoutedEventArgs e)
        {
            if (s is TextBox tb && tb.DataContext is PlaylistTab tab)
                tab.IsEditing = false;
        }

        private void TabEditBox_KeyDown(object s, KeyEventArgs e)
        {
            if (s is not TextBox tb || tb.DataContext is not PlaylistTab tab) return;

            if (e.Key == Key.Enter)
            {
                tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                tab.IsEditing = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                tb.Text = tab.Title; // отмена — возвращаем старое название
                tab.IsEditing = false;
                e.Handled = true;
            }
        }
    }
}
#nullable restore

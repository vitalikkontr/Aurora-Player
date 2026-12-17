// MainWindow.ContextMenu — меню трека по правой кнопке: свойства файла и удаление из списка
#nullable enable

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        private const uint SHOP_FILEPATH = 0x2;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SHObjectProperties(IntPtr hwnd, uint objectType, string objectName, string? propertyPage);

        // Правую кнопку гасим, иначе ListBox выделит строку и SelectionChanged запустит этот трек
        private void TrackList_PreviewMouseRightButtonDown(object s, MouseButtonEventArgs e)
        {
            if (TrackFromClick(e.OriginalSource) != null)
                e.Handled = true;
        }

        private void TrackList_PreviewMouseRightButtonUp(object s, MouseButtonEventArgs e)
        {
            var track = TrackFromClick(e.OriginalSource);
            var tab = ActiveTab;
            if (track == null || tab == null) return;
            e.Handled = true;

            var properties = new MenuItem { Header = "Свойства файла" };
            properties.Click += (_, _) => ShowFileProperties(track.Path);

            var remove = new MenuItem { Header = "Удалить из списка" };
            remove.Click += (_, _) => RemoveTrack(tab, track);

            var menu = new ContextMenu { PlacementTarget = TrackList, Placement = PlacementMode.MousePoint };
            menu.Items.Add(properties);
            menu.Items.Add(remove);
            menu.IsOpen = true;
        }

        /// <summary>Трек под курсором; null — клик мимо строк или по заголовку папки.</summary>
        private static TrackItem? TrackFromClick(object source)
        {
            for (var d = source as DependencyObject; d != null;
                 d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (d is FrameworkElement { Tag: "GroupHeader" }) return null;
                if (d is ListBoxItem item) return item.DataContext as TrackItem;
            }
            return null;
        }

        /// <summary>Стандартное окно свойств Windows.</summary>
        private void ShowFileProperties(string path)
        {
            if (!File.Exists(path))
            {
                MessageBox.Show(this, $"Файл не найден:\n{path}", "Aurora Player", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!SHObjectProperties(new WindowInteropHelper(this).Handle, SHOP_FILEPATH, path, null))
                MessageBox.Show(this, $"Не удалось открыть свойства:\n{path}", "Aurora Player", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>Убирает трек только из плейлиста — файл на диске не трогается.</summary>
        private void RemoveTrack(PlaylistTab tab, TrackItem track)
        {
            int index = tab.Tracks.IndexOf(track);
            if (index < 0) return;

            // _currentIndex указывает в список играющей вкладки
            if (ReferenceEquals(tab, PlayingTabEffective) && _currentIndex >= 0)
            {
                if (index == _currentIndex)
                {
                    StopPlaybackEngine();
                    ResetNowPlaying();
                }
                else if (index < _currentIndex)
                {
                    _currentIndex--;
                }
            }

            _isProgrammaticSelection = true;
            try
            {
                tab.Tracks.RemoveAt(index);
            }
            finally
            {
                _isProgrammaticSelection = false;
            }

            PlaylistService.Renumber(tab.Tracks, index);
            PlaylistService.RefreshGroups(tab.Tracks, tab.ShowFolders);

            if (ReferenceEquals(tab, ActiveTab))
            {
                RestoreListSelection();
                UpdatePlaylistHeader();
            }
            else
            {
                UpdatePlayingTabMarker();
            }
        }
    }
}
#nullable restore

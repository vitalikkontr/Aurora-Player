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
    }
}

#nullable restore

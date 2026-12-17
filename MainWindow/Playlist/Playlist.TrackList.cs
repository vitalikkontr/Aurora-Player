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

            StopPlaybackEngine();
            Playlist.Clear();
            ResetNowPlaying();
            UpdatePlaylistHeader();
        }

        private void StopPlaybackEngine()
        {
            _timer.Stop();
            _vizTimer.Stop();
            _eqTimer.Stop();
            StopEngine();
            DisposeCachedReader();
            SetPlaying(false);
        }

        /// <summary>Возвращает плеер к виду «трек не выбран».</summary>
        private void ResetNowPlaying()
        {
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
    }
}

#nullable restore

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

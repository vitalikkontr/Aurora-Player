// MainWindow.UI.cs — таймеры, прогресс, громкость, surround, shuffle/repeat, chrome
#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        // ─── Window Chrome ────────────────────────────────────────────────────────

        private void TitleBar_MouseDown(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;

            if (_isPseudoMaximized)
            {
                _isPseudoMaximized = false;
                if (PresentationSource.FromVisual(this) is PresentationSource src &&
                    src.CompositionTarget != null)
                {
                    Point cursorDip = src.CompositionTarget.TransformFromDevice
                        .Transform(PointToScreen(e.GetPosition(this)));
                    Width = _preMaxWidth;
                    Height = _preMaxHeight;
                    Left = cursorDip.X - _preMaxWidth / 2.0;
                    Top = cursorDip.Y - 20.0;
                    ClampWindowToWorkArea(_preMaxWidth, _preMaxHeight);
                }
            }

            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); }
                catch (InvalidOperationException) { }
            }
        }

        private void Close_Click(object s, RoutedEventArgs e) => Close();
        private void Minimize_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void About_Click(object s, RoutedEventArgs e)
        {
            var w = new AboutWindow { Owner = this };
            w.ApplyColors(_accent1, _accent2, _cyan);
            w.ShowDialog();
        }

        // ─── Win32: ограничение максимизации рабочей зоной ───────────────────────

        private const int WM_GETMINMAXINFO = 0x0024;

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
        }
    }
}

#nullable restore

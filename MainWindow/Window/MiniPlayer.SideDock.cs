// MainWindow.MiniPlayer.cs — мини-плеер, side dock, resize grip
#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        // ─── Side Dock ────────────────────────────────────────────────────────────

        private void SideDockLeft_Click(object s, RoutedEventArgs e) { /* docking disabled */ }
        private void SideDockRight_Click(object s, RoutedEventArgs e) { /* docking disabled */ }

        private void SideDock(bool leftSide)
        {
            if (_isSideDocked) SideUndock();

            _isSideDocked = true;
            var sc = GetCurrentMonitorWorkAreaDip();
            double w = ActualWidth > 0 ? ActualWidth : (!double.IsNaN(Width) ? Width : _miniPlayerWidth);
            if (leftSide)
            {
                _sideVisibleLeft = sc.Left;
                _sideHiddenLeft = sc.Left - w + 6;
            }
            else
            {
                _sideVisibleLeft = sc.Right - w;
                _sideHiddenLeft = sc.Right - 6;
            }
            MouseEnter += SideDock_MouseEnter;
            MouseLeave += SideDock_MouseLeave;
        }

        private void SideUndock()
        {
            _isSideDocked = false;
            _sideVisible = true;
            _sideHideTimer.Stop();
            _sideSlideTimer.Stop();
            MouseEnter -= SideDock_MouseEnter;
            MouseLeave -= SideDock_MouseLeave;
        }

        private void SideHide()
        {
            if (!_isSideDocked || !_sideVisible) return;
            _sideVisible = false;
            SideSlideStart(hide: true);
        }

        private void SideShow()
        {
            if (!_isSideDocked || _sideVisible) return;
            _sideVisible = true;
            SideSlideStart(hide: false);
        }

        private void SideSlideStart(bool hide)
        {
            _sideSlideTarget = hide ? _sideHiddenLeft : _sideVisibleLeft;
            _sideSlideTimer.Start();
        }

        private void SideSlide_Tick(object? s, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !_isSideDocked || _isClosingHandled)
            {
                _sideSlideTimer.Stop();
                return;
            }

            var src = PresentationSource.FromVisual(this);
            double dpi = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            if (dpi <= 0) dpi = 1.0;

            if (!GetWindowRect(hwnd, out RECT rc))
            {
                _sideSlideTimer.Stop();
                return;
            }

            double curLeft = rc.Left / dpi;
            double diff = _sideSlideTarget - curLeft;
            if (Math.Abs(diff) < 0.8)
            {
                SetWindowLeft(_sideSlideTarget);
                _sideSlideTimer.Stop();
                return;
            }
            SetWindowLeft(curLeft + diff * 0.28);
        }

        private void SideDock_MouseEnter(object s, MouseEventArgs e) { _sideHideTimer.Stop(); SideShow(); }
        private void SideDock_MouseLeave(object s, MouseEventArgs e) { _sideHideTimer.Stop(); _sideHideTimer.Start(); }

        // ─── Win32 / DPI helpers ─────────────────────────────────────────────────

        private Rect GetCurrentMonitorWorkAreaDip()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                IntPtr mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(mon, ref info))
                {
                    var src = PresentationSource.FromVisual(this);
                    var matrix = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                    Point tl = matrix.Transform(new Point(info.rcWork.Left, info.rcWork.Top));
                    Point br = matrix.Transform(new Point(info.rcWork.Right, info.rcWork.Bottom));
                    return new Rect(tl, br);
                }
            }
            return SystemParameters.WorkArea;
        }

        private void SetWindowLeft(double logicalLeft)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            var src = PresentationSource.FromVisual(this);
            double dpi = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            if (dpi <= 0) dpi = 1.0;

            double topDip = !double.IsNaN(Top) ? Top : 0.0;
            SetWindowPos(hwnd, IntPtr.Zero,
                (int)Math.Round(logicalLeft * dpi),
                (int)Math.Round(topDip * dpi),
                0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        private void ClampWindowToWorkArea(double? targetW = null, double? targetH = null)
        {
            if (double.IsNaN(Left) || double.IsNaN(Top))
                return;

            var wa = GetCurrentMonitorWorkAreaDip();
            double w = targetW ?? (!double.IsNaN(Width) && Width > 0 ? Width : ActualWidth);
            double h = targetH ?? (!double.IsNaN(Height) && Height > 0 ? Height : ActualHeight);

            if (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0)
                return;

            double newLeft = Left, newTop = Top;

            if (newLeft + w > wa.Right) newLeft = wa.Right - w;
            if (newTop + h > wa.Bottom) newTop = wa.Bottom - h;
            if (newLeft < wa.Left) newLeft = wa.Left;
            if (newTop < wa.Top) newTop = wa.Top;

            if (newLeft != Left) Left = newLeft;
            if (newTop != Top) Top = newTop;
        }

        // ─── WS_MINIMIZEBOX helper ───────────────────────────────────────────────

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        private const int GWL_STYLE = -16;
        private const int WS_MINIMIZEBOX = 0x00020000;

        private void RestoreMinimizeBox()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int style = GetWindowLong(hwnd, GWL_STYLE);
            if ((style & WS_MINIMIZEBOX) == 0)
                SetWindowLong(hwnd, GWL_STYLE, style | WS_MINIMIZEBOX);
        }
    }
}

#nullable restore

// MainWindow.Tray.cs — значок Aurora Player в области уведомлений (трей, справа у часов)
#nullable enable

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        private Forms.NotifyIcon? _tray;
        private Drawing.Icon? _trayIcon;
        private Forms.ToolStripMenuItem? _trayMinimizeItem;
        private bool _minimizeToTray = true;

        // ─── Кнопка на панели задач ───────────────────────────────────────────────
        // Значок плеера уже есть в трее (справа, рядом со звуком и часами), поэтому отдельная кнопка окна
        // на панели задач слева не нужна — ни в полном режиме, ни в мини-режиме. Пока включено
        // «Сворачивать в трей», кнопку убираем штатным интерфейсом ITaskbarList — без пересоздания окна
        // и без миганий. Если «Сворачивать в трей» выключено — кнопка возвращается.

        [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
        }

        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
        private class TaskbarListCom { }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        // Windows присылает это сообщение, когда (пере)создаёт кнопку окна на панели задач — состояние надо применить заново
        private static readonly uint WmTaskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");
        private bool _taskbarTabRemoved;

        private void UpdateTaskbarButtonForMode()
        {
            if (_isClosingHandled) return;

            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            bool hide = _minimizeToTray && _tray != null;
            if (!hide && !_taskbarTabRemoved) return;                 // скрывать нечего и ничего не скрывали
            if (!hide && !IsVisible) { _taskbarTabRemoved = false; return; }   // окно в трее: кнопку вернёт Show()

            ITaskbarList? list = null;
            try
            {
                list = (ITaskbarList)new TaskbarListCom();
                list.HrInit();
                if (hide) list.DeleteTab(hwnd);
                else list.AddTab(hwnd);
                _taskbarTabRemoved = hide;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"UpdateTaskbarButtonForMode error: {ex.Message}");
            }
            finally
            {
                if (list != null) Marshal.ReleaseComObject(list);
            }
        }

        /// <summary>Вызывается из WndProc при сообщении TaskbarButtonCreated.</summary>
        private void OnTaskbarButtonCreated()
        {
            _taskbarTabRemoved = false;   // кнопка создана заново — прежнего удаления как не бывало
            UpdateTaskbarButtonForMode();
        }

        private void InitTray()
        {
            try
            {
                _trayIcon = LoadTrayIcon();

                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("Показать Aurora Player", null, (_, _) => RestoreFromTray());
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("Играть / Пауза", null, (_, _) => RunOnUi(() => PlayPause_Click(this, new RoutedEventArgs())));
                menu.Items.Add("Предыдущий трек", null, (_, _) => RunOnUi(() => Prev_Click(this, new RoutedEventArgs())));
                menu.Items.Add("Следующий трек", null, (_, _) => RunOnUi(() => Next_Click(this, new RoutedEventArgs())));
                menu.Items.Add(new Forms.ToolStripSeparator());

                _trayMinimizeItem = new Forms.ToolStripMenuItem("Сворачивать в трей")
                {
                    CheckOnClick = true,
                    Checked = _minimizeToTray,
                };
                _trayMinimizeItem.CheckedChanged += (_, _) =>
                {
                    _minimizeToTray = _trayMinimizeItem!.Checked;
                    RunOnUi(UpdateTaskbarButtonForMode);
                };
                menu.Items.Add(_trayMinimizeItem);

                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("Выход", null, (_, _) => RunOnUi(Close));

                _tray = new Forms.NotifyIcon
                {
                    Icon = _trayIcon,
                    Text = "Aurora Player",
                    ContextMenuStrip = menu,
                    Visible = true,
                };

                // Левый клик — показать/скрыть окно (правый открывает меню)
                _tray.MouseClick += (_, e) =>
                {
                    if (e.Button == Forms.MouseButtons.Left) RunOnUi(ToggleFromTray);
                };
                // Всплывающая подсказка — текущий трек
                _tray.MouseMove += (_, _) => RunOnUi(UpdateTrayTooltip);

                StateChanged += TrayStateChanged;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"InitTray error: {ex.Message}");
            }
        }

        private static Drawing.Icon? LoadTrayIcon()
        {
            try
            {
                var res = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
                if (res != null)
                {
                    using var stream = res.Stream;
                    return new Drawing.Icon(stream);   // сам выберет подходящий размер
                }
            }
            catch { }

            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe)) return Drawing.Icon.ExtractAssociatedIcon(exe);
            }
            catch { }

            return null;
        }

        private void RunOnUi(Action action)
        {
            if (_isClosingHandled) return;
            Dispatcher.BeginInvoke(action, DispatcherPriority.Normal);
        }

        // «Свернуть» — окно уходит с панели задач, остаётся значок в трее
        private void TrayStateChanged(object? sender, EventArgs e)
        {
            if (!_minimizeToTray || _tray == null || WindowState != WindowState.Minimized) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isClosingHandled || !_minimizeToTray || WindowState != WindowState.Minimized) return;
                Hide();
            }), DispatcherPriority.Normal);
        }

        /// <summary>Показывает окно из трея / из свёрнутого состояния и выводит его на передний план.</summary>
        public void RestoreFromTray()
        {
            if (_isClosingHandled) return;

            // Окно прячется в свёрнутом состоянии: обычный Show() вернул бы его свёрнутым (кнопка на панели задач).
            // Поэтому сначала восстанавливаем окно средствами Win32, затем синхронизируем состояние WPF.
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                ShowWindow(hwnd, SW_RESTORE);

            if (!IsVisible)
                Show();
            if (WindowState != WindowState.Normal)
                WindowState = WindowState.Normal;

            Activate();
            Dispatcher.BeginInvoke(new Action(UpdateTaskbarButtonForMode), DispatcherPriority.Background);
        }

        private void ToggleFromTray()
        {
            if (!IsVisible || WindowState == WindowState.Minimized)
                RestoreFromTray();
            else
                Hide();
        }

        private void SetMinimizeToTray(bool on)
        {
            _minimizeToTray = on;
            if (_trayMinimizeItem != null && _trayMinimizeItem.Checked != on)
                _trayMinimizeItem.Checked = on;
            UpdateTaskbarButtonForMode();
        }

        private void UpdateTrayTooltip()
        {
            if (_tray == null) return;

            string title = SongTitle?.Text ?? "";
            string artist = SongArtist?.Text ?? "";
            string text = _currentIndex >= 0 && title.Length > 0
                ? (artist.Length > 0 ? $"{artist} — {title}" : title)
                : "Aurora Player";

            if (text.Length > 63) text = text.Substring(0, 62) + "…";   // лимит NotifyIcon.Text
            if (_tray.Text != text) _tray.Text = text;
        }

        private void DisposeTray()
        {
            try { StateChanged -= TrayStateChanged; } catch { }

            if (_tray != null)
            {
                try { _tray.Visible = false; } catch { }   // иначе значок «зависает» в трее до наведения мыши
                try { _tray.ContextMenuStrip?.Dispose(); } catch { }
                try { _tray.Dispose(); } catch { }
                _tray = null;
            }
            try { _trayIcon?.Dispose(); } catch { }
            _trayIcon = null;
        }
    }
}
#nullable restore

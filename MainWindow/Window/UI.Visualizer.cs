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
        // ─── Visualizer (внешнее окно) ───────────────────────────────────────────

        public void ToggleVisualizer()
        {
            if (_visualizerWindow == null || !_visualizerWindow.IsLoaded)
            {
                if (_visualizerWindow != null)
                    CleanupVisualizerWindow(_visualizerWindow);

                var viz = new VisualizerWindow(this)
                {
                    Owner = this,
                    CurrentMode = (VisualizerMode)Math.Clamp(_vizSettings.Mode, 0, 10),
                    Width = double.IsFinite(_vizSettings.Width) && _vizSettings.Width > 0 ? _vizSettings.Width : 760,
                    Height = double.IsFinite(_vizSettings.Height) && _vizSettings.Height > 0 ? _vizSettings.Height : 430,
                };

                double vsLeft = SystemParameters.VirtualScreenLeft;
                double vsTop = SystemParameters.VirtualScreenTop;
                double vsRight = vsLeft + SystemParameters.VirtualScreenWidth;
                double vsBottom = vsTop + SystemParameters.VirtualScreenHeight;

                if (double.IsFinite(_vizSettings.Left) && double.IsFinite(_vizSettings.Top) &&
                    _vizSettings.Left >= vsLeft - 100 && _vizSettings.Left < vsRight - 40 &&
                    _vizSettings.Top >= vsTop - 40 && _vizSettings.Top < vsBottom - 40)
                {
                    viz.Left = _vizSettings.Left;
                    viz.Top = _vizSettings.Top;
                }

                viz.LocationChanged += OnVisualizerLocationChanged;
                viz.SizeChanged += OnVisualizerSizeChanged;
                viz.ModeChanged += OnVisualizerModeChanged;
                viz.Closed += OnVisualizerClosed;

                _visualizerWindow = viz;
            }

            if (_visualizerWindow.IsVisible)
            {
                _visualizerWindow.Hide();
            }
            else
            {
                if (_visualizerWindow.WindowState == WindowState.Minimized)
                    _visualizerWindow.WindowState = WindowState.Normal;
                _visualizerWindow.Show();
                _visualizerWindow.Activate();
            }
        }

        private void OnVisualizerLocationChanged(object? sender, EventArgs e)
        {
            if (sender is VisualizerWindow viz &&
                viz.WindowState == WindowState.Normal &&
                double.IsFinite(viz.Left) && double.IsFinite(viz.Top))
            {
                _vizSettings.Left = viz.Left;
                _vizSettings.Top = viz.Top;
            }
        }

        private void OnVisualizerSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is VisualizerWindow viz &&
                viz.WindowState == WindowState.Normal &&
                double.IsFinite(viz.Width) && viz.Width > 0 &&
                double.IsFinite(viz.Height) && viz.Height > 0)
            {
                _vizSettings.Width = viz.Width;
                _vizSettings.Height = viz.Height;
            }
        }

        private void OnVisualizerModeChanged(VisualizerMode mode)
        {
            _vizSettings.Mode = (int)mode;
        }

        private void OnVisualizerClosed(object? sender, EventArgs e)
        {
            if (sender is VisualizerWindow viz)
                CleanupVisualizerWindow(viz);
        }

        private void CleanupVisualizerWindow(VisualizerWindow viz)
        {
            viz.LocationChanged -= OnVisualizerLocationChanged;
            viz.SizeChanged -= OnVisualizerSizeChanged;
            viz.ModeChanged -= OnVisualizerModeChanged;
            viz.Closed -= OnVisualizerClosed;

            if (ReferenceEquals(_visualizerWindow, viz))
                _visualizerWindow = null;
        }

        private void VizBtn_Click(object s, RoutedEventArgs e) => ToggleVisualizer();
    }
}

#nullable restore

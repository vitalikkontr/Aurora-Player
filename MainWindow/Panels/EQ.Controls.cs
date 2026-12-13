// MainWindow.EQ.cs — панель эквалайзера: построение, пресеты, drag-бары
#nullable enable

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        private static double YToDb(double y, double height)
        {
            if (height <= 0 || double.IsNaN(height) || double.IsInfinity(height))
                return 0.0;
            return Math.Clamp(12.0 - (y / height) * 24.0, -12.0, 12.0);
        }

        private static void RedrawEqBar(int band, double dB,
            Canvas canvas, Rectangle fill, Ellipse thumb, TextBlock valLabel)
        {
            double h = canvas.Height > 0 ? canvas.Height : 100.0;
            double zero = h / 2.0;
            double pixels = (Math.Clamp(dB, -12.0, 12.0) / 12.0) * (h / 2.0);

            double thumbY = zero - pixels - 7.0;
            double fillTop, fillH;
            if (dB >= 0) { fillTop = zero - pixels; fillH = pixels; }
            else { fillTop = zero; fillH = -pixels; }

            Canvas.SetTop(fill, fillTop);
            fill.Height = Math.Max(0, fillH);

            double clampedThumbTop = Math.Clamp(thumbY, 0, h - 14.0);
            Canvas.SetTop(thumb, clampedThumbTop);

            int rounded = (int)Math.Round(dB, MidpointRounding.AwayFromZero);
            valLabel.Text = rounded > 0 ? $"+{rounded}" : rounded.ToString();

            double labelTop = clampedThumbTop >= 14.0
                ? clampedThumbTop - 13.0
                : Math.Clamp(clampedThumbTop + 15.0, 0, h - 12.0);
            Canvas.SetTop(valLabel, labelTop);
        }

        private void RedrawEqBarByIndex(int band, double dB)
        {
            var canvas = _eqBars[band];
            if (canvas != null && canvas.Children.Count >= 5 &&
                canvas.Children[1] is Rectangle fill &&
                canvas.Children[3] is Ellipse thumb &&
                canvas.Children[4] is TextBlock valLabel)
            {
                RedrawEqBar(band, dB, canvas, fill, thumb, valLabel);
            }
        }

        // ─── Пресеты ─────────────────────────────────────────────────────────────

        private void ApplyPreset(int presetIndex)
        {
            if (presetIndex < 0 || presetIndex >= EqPresets.Length)
                return;

            _currentPreset = presetIndex;
            UpdateAllPresetChips();

            var gains = EqPresets[presetIndex].Gains;
            var eq = _equalizer;
            for (int b = 0; b < 5; b++)
            {
                _eqValues[b] = gains[b];
                eq?.SetGain(b, gains[b]);
                RedrawEqBarByIndex(b, gains[b]);
            }
        }

        private void EnsureActiveEqChipResources()
        {
            _eqChipActiveBg ??= FreezeEq(new LinearGradientBrush(
                Color.FromArgb(0x60, _accent1.R, _accent1.G, _accent1.B),
                Color.FromArgb(0x60, _accent2.R, _accent2.G, _accent2.B), 0));

            _eqChipActiveBorder ??= FreezeEq(new SolidColorBrush(
                Color.FromArgb(0xCC, _accent1.R, _accent1.G, _accent1.B)));

            _eqChipActiveEffect ??= FreezeEq(new DropShadowEffect
            {
                Color = _accent1,
                BlurRadius = 10,
                ShadowDepth = 0,
                Opacity = 0.7
            });
        }

        private void UpdateChipStyle(Border chip, TextBlock text, bool active)
        {
            if (active)
            {
                EnsureActiveEqChipResources();
                chip.Background = _eqChipActiveBg;
                chip.BorderBrush = _eqChipActiveBorder;
                chip.Effect = _eqChipActiveEffect;
                text.Foreground = Brushes.White;
            }
            else
            {
                chip.Background = EqChipNormalBg;
                chip.BorderBrush = EqChipNormalBorder;
                chip.Effect = null;
                text.Foreground = EqChipInactiveFg;
            }
        }

        private void UpdateAllPresetChips()
        {
            if (EqContainer == null || EqContainer.Children.Count == 0)
                return;

            if (EqContainer.Children[0] is WrapPanel row)
            {
                foreach (var child in row.Children)
                {
                    if (child is Border chip && chip.Child is TextBlock txt && chip.Tag is int idx)
                        UpdateChipStyle(chip, txt, idx == _currentPreset);
                }
            }
        }

        // ─── Toggle EQ panel ─────────────────────────────────────────────────────

        private void DetachEqLayoutHandler()
        {
            if (_eqLayoutHandler != null)
            {
                LayoutUpdated -= _eqLayoutHandler;
                _eqLayoutHandler = null;
            }
        }

        private void EqToggle_Click(object s, RoutedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => EqToggle_Click(s, e)));
                return;
            }
            if (EqContainer == null) return;

            _eqPanelOpen = !_eqPanelOpen;
            if (_eqPanelOpen && EqContainer.Children.Count == 0)
                BuildEqPanel();

            EqContainer.Visibility = _eqPanelOpen ? Visibility.Visible : Visibility.Collapsed;
            if (EqToggleText != null)
                EqToggleText.Text = _eqPanelOpen ? "EQ ▲" : "EQ ▼";

            DetachEqLayoutHandler();

            if (_eqPanelOpen)
            {
                if (WindowState == WindowState.Normal)
                {
                    int attempts = 0;
                    _eqLayoutHandler = (_, _) =>
                    {
                        if (!_eqPanelOpen || EqContainer == null || EqContainer.Visibility != Visibility.Visible)
                        {
                            DetachEqLayoutHandler();
                            return;
                        }

                        double eqH = EqContainer.ActualHeight;
                        if (eqH <= 1.0)
                        {
                            if (++attempts >= 5) DetachEqLayoutHandler();
                            return;
                        }

                        DetachEqLayoutHandler();
                        if (WindowState == WindowState.Normal && _addedEqHeight <= 0.0)
                        {
                            // Окно не может стать выше рабочей области (WM_GETMINMAXINFO),
                            // поэтому запоминаем только то, что реально добавится,
                            // иначе при закрытии панели окно укоротится сильнее, чем выросло.
                            double room = GetCurrentMonitorWorkAreaDip().Height - ActualHeight;
                            _addedEqHeight = Math.Max(0.0, Math.Min(eqH, room));
                            Height = ActualHeight + _addedEqHeight;
                        }
                    };
                    LayoutUpdated += _eqLayoutHandler;
                }
            }
            else
            {
                if (_addedEqHeight > 0.0 && WindowState == WindowState.Normal)
                {
                    double targetHeight = Height - _addedEqHeight;
                    if (targetHeight >= MinHeight && targetHeight > 0.0)
                        Height = targetHeight;
                }
                _addedEqHeight = 0.0;
            }
        }

        private void EqPanel_MouseDown(object s, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is Border || e.OriginalSource is StackPanel || e.OriginalSource is Grid)
                e.Handled = true;
        }

        private void EqPanel_MouseMove(object s, MouseEventArgs e) { }

        private void EqPanel_MouseUp(object s, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is Border || e.OriginalSource is StackPanel || e.OriginalSource is Grid)
                e.Handled = true;
        }
    }
}

#nullable restore

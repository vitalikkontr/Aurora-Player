// MainWindow.ChannelMixer.cs — панель микширования каналов
#nullable enable

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AuroraPlayer
{
    public partial class MainWindow
    {
        private void EnsureActiveChipResources()
        {
            _chipActiveBg ??= Freeze(new LinearGradientBrush(
                Color.FromArgb(0x60, _cyan.R, _cyan.G, _cyan.B),
                Color.FromArgb(0x60, _accent1.R, _accent1.G, _accent1.B), 0));

            _chipActiveBorder ??= Freeze(new SolidColorBrush(
                Color.FromArgb(0xCC, _cyan.R, _cyan.G, _cyan.B)));

            _chipActiveEffect ??= Freeze(new DropShadowEffect
            {
                Color = _cyan,
                BlurRadius = 10,
                ShadowDepth = 0,
                Opacity = 0.7
            });
        }

        private void UpdateMixChipStyle(Border chip, TextBlock txt, bool active)
        {
            if (active)
            {
                EnsureActiveChipResources();
                chip.Background = _chipActiveBg;
                chip.BorderBrush = _chipActiveBorder;
                chip.Effect = _chipActiveEffect;
                txt.Foreground = Brushes.White;
            }
            else
            {
                chip.Background = ChipNormalBg;
                chip.BorderBrush = ChipNormalBorder;
                chip.Effect = null;
                txt.Foreground = ChipInactiveFg;
            }
        }

        private void RefreshMixerChips()
        {
            foreach (var (chip, txt, mode) in _mixChips)
                UpdateMixChipStyle(chip, txt, mode == _mixMode);
        }

        private void UpdateMixInfoLabel()
        {
            if (_mixInfoLabel != null)
            {
                _mixInfoLabel.Text = BuildMixInfoText();
                return;
            }

            if (MixerContainer == null) return;
            foreach (var child in MixerContainer.Children)
                if (child is TextBlock tb && tb.Name == "MixInfoLabel")
                { tb.Text = BuildMixInfoText(); break; }
        }

        private string BuildMixInfoText()
        {
            int inCh = _channelMixer?.InputChannels ?? 0;
            string inLabel = inCh switch
            {
                0 => "—",
                1 => "Mono",
                2 => "Stereo",
                6 => "5.1",
                8 => "7.1",
                _ => $"{inCh}ch"
            };
            string modeLabel = _mixMode switch
            {
                MixMode.Passthrough => "без изменений",
                MixMode.ForceStereo => "→ Stereo",
                MixMode.ForceMono => "→ Mono",
                MixMode.WideStero => $"Wide ×{_mixWidth:0.0}",
                MixMode.NarrowStereo => $"Narrow ×{_mixWidth:0.0}",
                _ => ""
            };
            return $"Источник: {inLabel}  ·  {modeLabel}  ·  LFE {(int)Math.Round(_mixLfeWeight * 100.0)}%";
        }

        // ── Toggle панели ─────────────────────────────────────────────────────

        private void DetachMixLayoutHandler()
        {
            if (_mixLayoutHandler != null)
            {
                LayoutUpdated -= _mixLayoutHandler;
                _mixLayoutHandler = null;
            }
        }

        private void MixerToggle_Click(object s, RoutedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => MixerToggle_Click(s, e)));
                return;
            }
            if (MixerContainer == null) return;

            _mixPanelOpen = !_mixPanelOpen;
            if (_mixPanelOpen && MixerContainer.Children.Count == 0)
                BuildMixerPanel();

            MixerContainer.Visibility = _mixPanelOpen ? Visibility.Visible : Visibility.Collapsed;
            if (MixerToggleText != null)
                MixerToggleText.Text = _mixPanelOpen ? "MIX ▲" : "MIX ▼";

            DetachMixLayoutHandler();

            if (_mixPanelOpen)
            {
                if (WindowState == WindowState.Normal)
                {
                    int attempts = 0;
                    _mixLayoutHandler = (_, _) =>
                    {
                        if (!_mixPanelOpen || MixerContainer == null || MixerContainer.Visibility != Visibility.Visible)
                        {
                            DetachMixLayoutHandler();
                            return;
                        }

                        double h = MixerContainer.ActualHeight;
                        if (h <= 1.0)
                        {
                            if (++attempts >= 5) DetachMixLayoutHandler();
                            return;
                        }

                        DetachMixLayoutHandler();
                        if (WindowState == WindowState.Normal && _addedMixHeight <= 0.0)
                        {
                            // Окно не может стать выше рабочей области (WM_GETMINMAXINFO),
                            // поэтому запоминаем только то, что реально добавится,
                            // иначе при закрытии панели окно укоротится сильнее, чем выросло.
                            double room = GetCurrentMonitorWorkAreaDip().Height - ActualHeight;
                            _addedMixHeight = Math.Max(0.0, Math.Min(h, room));
                            Height = ActualHeight + _addedMixHeight;
                        }
                    };
                    LayoutUpdated += _mixLayoutHandler;
                }
            }
            else
            {
                if (_addedMixHeight > 0.0 && WindowState == WindowState.Normal)
                {
                    double targetHeight = Height - _addedMixHeight;
                    if (targetHeight >= MinHeight && targetHeight > 0.0)
                        Height = targetHeight;
                }
                _addedMixHeight = 0.0;
            }
        }
    }
}

#nullable restore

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
        // ─── Громкость ────────────────────────────────────────────────────────────

        private void Volume_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (VolumeSlider == null || VolumeText == null) return;

            _volume = VolumeSlider.Value / 100.0;
            if (_volumeProvider != null)
                _volumeProvider.Volume = (float)_volume;

            VolumeText.Text = $"{(int)Math.Round(VolumeSlider.Value)}%";
            if (_isMuted && VolumeSlider.Value > 0)
            {
                _isMuted = false;
                UpdateVolumeIcon();
            }
        }

        private void VolumeIcon_Click(object s, MouseButtonEventArgs e)
        {
            if (_isMuted)
            {
                _isMuted = false;
                VolumeSlider.Value = Math.Clamp(_volumeBeforeMute * 100.0, 0.0, 100.0);
            }
            else
            {
                _volumeBeforeMute = _volume > 0 ? _volume : 0.75;
                _isMuted = true;
                VolumeSlider.Value = 0;
            }
            UpdateVolumeIcon();
        }

        private void UpdateVolumeIcon()
        {
            if (VolumeIcon == null) return;
            if (_isMuted)
            {
                VolumeIcon.Data = VolMutedGeometry;
                VolumeIcon.Stroke = VolMutedStroke;
            }
            else
            {
                VolumeIcon.Data = VolActiveGeometry;
                VolumeIcon.Stroke = VolActiveStroke;
            }
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Handled) return;
            if (TrackList != null && TrackList.IsMouseOver) return;
            if (LibraryPanel != null && LibraryPanel.IsMouseOver) return;   // колесо над деревом папок — прокрутка, не громкость

            VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + (e.Delta > 0 ? 2 : -2), 0, 100);
            e.Handled = true;
        }

        // ─── Surround ────────────────────────────────────────────────────────────

        private void Surround_Click(object s, RoutedEventArgs e)
        {
            _surroundEnabled = !_surroundEnabled;
            if (_surround != null) _surround.Enabled = _surroundEnabled;
            UpdateSurroundButton();
            UpdateChannelInfo();
        }

        private void UpdateSurroundButton()
        {
            if (SurroundPath == null) return;

            var iconGlow = SurroundIconGlow;
            var textGlow = SurroundGlow;
            var sb = TryFindResource("NeonPulseCyan") as Storyboard;

            SurroundPath.Stroke = FreezeUi(new SolidColorBrush(_cyan));

            if (_surroundEnabled)
            {
                SurroundPath.Opacity = 1.0;
                if (iconGlow != null)
                {
                    iconGlow.BlurRadius = 8;
                    iconGlow.Opacity = 0.85;
                }
                if (textGlow != null)
                {
                    textGlow.BlurRadius = 10;
                    textGlow.Opacity = 1.0;
                    if (sb != null && Surround3DText != null)
                        sb.Begin(Surround3DText, true);
                }
            }
            else
            {
                SurroundPath.Opacity = 0.28;
                if (iconGlow != null)
                {
                    iconGlow.BlurRadius = 0;
                    iconGlow.Opacity = 0.0;
                }
                if (textGlow != null)
                {
                    if (sb != null && Surround3DText != null)
                        sb.Stop(Surround3DText);
                    textGlow.BlurRadius = 6;
                    textGlow.Opacity = 0.9;
                }
            }
        }

        private void UpdateChannelInfo()
        {
            var fmt = _audioReader?.WaveFormat ?? _mfReader?.WaveFormat;
            UpdateChannelInfo(fmt);
        }

        private void UpdateChannelInfo(NAudio.Wave.WaveFormat? fmt)
        {
            if (fmt == null || TagGenre == null) return;
            string label = fmt.Channels switch
            {
                1 => "MONO",
                2 => "STEREO",
                3 => "2.1",
                4 => "4.0",
                5 => "5.0",
                6 => "5.1",
                7 => "6.1",
                8 => "7.1",
                9 => "7.1 + SUB",
                10 => "9.1",
                var ch => ch > 0 ? $"{ch}CH" : "UNKNOWN",
            };

            string mixLabel = _mixMode switch
            {
                MixMode.ForceMono => " → MONO",
                MixMode.WideStero => " · WIDE",
                MixMode.NarrowStereo => " · NARROW",
                _ => ""
            };

            TagGenre.Text = _surroundEnabled
                ? $"3D · {label}{mixLabel}"
                : $"{label}{mixLabel}";
        }

        // ─── Shuffle / Repeat / Heart ─────────────────────────────────────────────

        private void Shuffle_Click(object s, RoutedEventArgs e)
        {
            _shuffle = !_shuffle;
            if (ShufflePath != null)
            {
                ShufflePath.Stroke = _shuffle
                    ? FreezeUi(new SolidColorBrush(_cyan))
                    : FreezeUi(new SolidColorBrush(Color.FromArgb(0x45, _cyan.R, _cyan.G, _cyan.B)));
            }
        }

        private void Repeat_Click(object s, RoutedEventArgs e)
        {
            _repeat = !_repeat;
            if (RepeatPath != null)
            {
                RepeatPath.Stroke = _repeat
                    ? FreezeUi(new SolidColorBrush(_accent1))
                    : FreezeUi(new SolidColorBrush(Color.FromArgb(0x40, _accent1.R, _accent1.G, _accent1.B)));
            }
        }

        private void Heart_Click(object s, RoutedEventArgs e)
        {
            _liked = !_liked;
            if (HeartIcon != null)
            {
                HeartIcon.Text = _liked ? "\u2665" : "\u2661";
                HeartIcon.Foreground = _liked
                    ? FreezeUi(new SolidColorBrush(_accent2))
                    : HeartInactiveFg;
            }
        }
    }
}

#nullable restore

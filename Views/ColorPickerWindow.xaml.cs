using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace AuroraPlayer
{
    public partial class ColorPickerWindow : Window
    {
        private string _activeSlot = "accent1";
        private Color _accent1, _accent2, _cyan;
        private double _brightness = 1.0;
        private Color _wheelColor = Colors.White;
        private bool _draggingWheel;

        private const double R = 100.0;

        private WriteableBitmap? _wheelBitmap;
        private bool _wheelDrawn;

        public event Action<Color, Color, Color>? ColorsConfirmed;

        public ColorPickerWindow(Color accent1, Color accent2, Color cyan)
        {
            InitializeComponent();
            _accent1 = accent1;
            _accent2 = accent2;
            _cyan = cyan;

            WheelCanvas.LostMouseCapture += (_, _) => _draggingWheel = false;
            WheelCanvas.LostKeyboardFocus += (_, _) => _draggingWheel = false;

            BrightnessTrack.SizeChanged += (_, _) => PositionCursorForColor(GetActiveColor());

            Loaded += (_, _) =>
            {
                DrawWheel();
                SelectSlot("accent1");
                UpdateAllPreviews();
            };
        }

        private Color GetActiveColor() => _activeSlot switch
        {
            "accent1" => _accent1,
            "accent2" => _accent2,
            _ => _cyan
        };

        private void DrawWheel()
        {
            if (_wheelDrawn) return;
            _wheelDrawn = true;

            int size = (int)(R * 2);
            _wheelBitmap = new WriteableBitmap(size, size, 96, 96, PixelFormats.Bgra32, null);
            int stride = size * 4;
            byte[] pixels = new byte[size * size * 4];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    double dx = x - R;
                    double dy = y - R;
                    double dist = Math.Sqrt(dx * dx + dy * dy);

                    if (dist > R)
                    {
                        int idx0 = (y * size + x) * 4;
                        pixels[idx0 + 3] = 0;
                        continue;
                    }

                    double hue = (Math.Atan2(dy, dx) + Math.PI) / (2 * Math.PI) * 360.0;
                    double saturation = dist / R;
                    var c = HsvToRgb(hue, saturation, 1.0);
                    int i = (y * size + x) * 4;
                    pixels[i] = c.B;
                    pixels[i + 1] = c.G;
                    pixels[i + 2] = c.R;
                    pixels[i + 3] = 255;
                }
            }

            _wheelBitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, stride, 0);

            var img = new Image
            {
                Width = size,
                Height = size,
                Source = _wheelBitmap,
                Stretch = Stretch.None,
            };
            WheelCanvas.Children.Insert(0, img);

            var cursor = new Ellipse
            {
                Width = 14,
                Height = 14,
                Stroke = new SolidColorBrush(Colors.White),
                StrokeThickness = 2,
                Fill = Brushes.Transparent,
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 4, ShadowDepth = 0, Opacity = 0.7 },
            };
            Canvas.SetLeft(cursor, R - 7);
            Canvas.SetTop(cursor, R - 7);
            WheelCanvas.Children.Add(cursor);
            WheelCanvas.Tag = cursor;
        }

        private void PickColorAtPoint(Point p)
        {
            double dx = p.X - R;
            double dy = p.Y - R;
            double dist = Math.Sqrt(dx * dx + dy * dy);

            if (dist > R)
            {
                if (dist < 1e-6) dist = 1e-6;
                dx = dx / dist * (R - 1);
                dy = dy / dist * (R - 1);
                dist = R - 1;
            }

            double hue = (Math.Atan2(dy, dx) + Math.PI) / (2 * Math.PI) * 360.0;
            double sat = Math.Clamp(dist / R, 0.0, 1.0);

            _wheelColor = HsvToRgb(hue, sat, 1.0);

            if (WheelCanvas.Tag is Ellipse cur)
            {
                Canvas.SetLeft(cur, R + dx - 7);
                Canvas.SetTop(cur, R + dy - 7);
            }

            BrightnessColor.Color = _wheelColor;
            ApplyCurrentColor();
        }

        private void ApplyCurrentColor()
        {
            var c = ApplyBrightness(_wheelColor, _brightness);
            switch (_activeSlot)
            {
                case "accent1": _accent1 = c; break;
                case "accent2": _accent2 = c; break;
                case "cyan": _cyan = c; break;
            }
            UpdateAllPreviews();
        }

        private void Wheel_MouseDown(object s, MouseButtonEventArgs e)
        {
            _draggingWheel = true;
            WheelCanvas.CaptureMouse();
            PickColorAtPoint(e.GetPosition(WheelCanvas));
        }

        private void Wheel_MouseMove(object s, MouseEventArgs e)
        {
            if (!_draggingWheel) return;
            PickColorAtPoint(e.GetPosition(WheelCanvas));
        }

        private void Wheel_MouseUp(object s, MouseButtonEventArgs e)
        {
            _draggingWheel = false;
            if (WheelCanvas.IsMouseCaptured)
                WheelCanvas.ReleaseMouseCapture();
        }

        private void Wheel_MouseLeave(object s, MouseEventArgs e)
        {
            if (_draggingWheel) return;
            _draggingWheel = false;
        }

        private void Brightness_DragDelta(object s, DragDeltaEventArgs e)
        {
            double trackWidth = BrightnessTrack.ActualWidth;
            if (trackWidth <= 0) return;

            double current = _brightness * trackWidth;
            double newPos = Math.Clamp(current + e.HorizontalChange, 0, trackWidth);
            _brightness = newPos / trackWidth;

            BrightnessThumb.Margin = new Thickness(_brightness * trackWidth - 9, 0, 0, 0);
            ApplyCurrentColor();
        }

        private void SlotClick(object s, MouseButtonEventArgs e)
        {
            if (s is FrameworkElement fe && fe.Tag is string slot)
                SelectSlot(slot);
        }

        private void SelectSlot(string slot)
        {
            _activeSlot = slot;

            var dimBg = new SolidColorBrush(Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF));
            var activeBg = new SolidColorBrush(Color.FromArgb(0x35, 0xFF, 0xFF, 0xFF));
            SlotA1.Background = slot == "accent1" ? activeBg : dimBg;
            SlotA2.Background = slot == "accent2" ? activeBg : dimBg;
            SlotCyan.Background = slot == "cyan" ? activeBg : dimBg;

            PositionCursorForColor(GetActiveColor());
        }

        private void PositionCursorForColor(Color c)
        {
            RgbToHsv(c, out double h, out double s, out double v);
            _brightness = v;
            _wheelColor = HsvToRgb(h, s, 1.0);
            BrightnessColor.Color = _wheelColor;

            double angle = h * Math.PI / 180.0;
            double dx = Math.Cos(angle) * s * (R - 1);
            double dy = Math.Sin(angle) * s * (R - 1);

            if (WheelCanvas.Tag is Ellipse cur)
            {
                Canvas.SetLeft(cur, R + dx - 7);
                Canvas.SetTop(cur, R + dy - 7);
            }

            double trackWidth = BrightnessTrack.ActualWidth > 0
                ? BrightnessTrack.ActualWidth
                : Math.Max(1, ActualWidth - 28);
            BrightnessThumb.Margin = new Thickness(_brightness * trackWidth - 9, 0, 0, 0);
        }

        private void UpdateAllPreviews()
        {
            SetPreview(PreviewA1, P1Glow, _accent1);
            SetPreview(PreviewA2, P2Glow, _accent2);
            SetPreview(PreviewCyan, P3Glow, _cyan);

            var cur = GetActiveColor();
            CurrentColorPreview.Background = new SolidColorBrush(cur);
            HexLabel.Text = $"#{cur.R:X2}{cur.G:X2}{cur.B:X2}";
        }

        private static void SetPreview(Border b, DropShadowEffect glow, Color c)
        {
            b.Background = new SolidColorBrush(c);
            glow.Color = c;
        }

        private void Ok_Click(object s, MouseButtonEventArgs e)
        {
            try { ColorsConfirmed?.Invoke(_accent1, _accent2, _cyan); }
            finally { Close(); }
        }

        private void Reset_Click(object s, MouseButtonEventArgs e)
        {
            _accent1 = MainWindow.DefaultAccent1;
            _accent2 = MainWindow.DefaultAccent2;
            _cyan = MainWindow.DefaultCyan;
            SelectSlot(_activeSlot);
            UpdateAllPreviews();
        }

        private void Close_Click(object s, RoutedEventArgs e) => Close();

        private void TitleBar_MouseDown(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        }

        private static Color HsvToRgb(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s;
            double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
            double m = v - c;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromRgb(
                (byte)Math.Round((r + m) * 255),
                (byte)Math.Round((g + m) * 255),
                (byte)Math.Round((b + m) * 255));
        }

        private static void RgbToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double delta = max - min;
            v = max;
            s = max < 1e-6 ? 0 : delta / max;
            if (delta < 1e-6) { h = 0; return; }
            if (max == r) h = 60 * (((g - b) / delta) % 6);
            else if (max == g) h = 60 * ((b - r) / delta + 2);
            else h = 60 * ((r - g) / delta + 4);
            if (h < 0) h += 360;
        }

        private static Color ApplyBrightness(Color c, double v)
        {
            v = Math.Clamp(v, 0.0, 1.0);
            return Color.FromRgb(
                (byte)Math.Clamp(Math.Round(c.R * v), 0, 255),
                (byte)Math.Clamp(Math.Round(c.G * v), 0, 255),
                (byte)Math.Clamp(Math.Round(c.B * v), 0, 255));
        }
    }
}
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AuroraPlayer
{
    /// <summary>
    /// Бегущая строка: если текст не помещается — бесконечно ползёт слева направо по кругу.
    /// Если помещается — рисуется статично. Рисуется через DrawingContext (без лишних визуалов),
    /// анимация 30 FPS и останавливается, когда элемент не виден.
    /// </summary>
    public class MarqueeText : FrameworkElement
    {
        // ── свойства ────────────────────────────────────────────────────────────
        public static readonly DependencyProperty TextProperty =
            DependencyProperty.Register(nameof(Text), typeof(string), typeof(MarqueeText),
                new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure |
                                                   FrameworkPropertyMetadataOptions.AffectsRender, OnTextStyleChanged));

        public static readonly DependencyProperty ForegroundProperty =
            TextElement.ForegroundProperty.AddOwner(typeof(MarqueeText),
                new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits |
                                                             FrameworkPropertyMetadataOptions.AffectsRender, OnTextStyleChanged));

        public static readonly DependencyProperty FontSizeProperty =
            TextElement.FontSizeProperty.AddOwner(typeof(MarqueeText),
                new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.Inherits |
                                                    FrameworkPropertyMetadataOptions.AffectsMeasure |
                                                    FrameworkPropertyMetadataOptions.AffectsRender, OnTextStyleChanged));

        public static readonly DependencyProperty FontFamilyProperty =
            TextElement.FontFamilyProperty.AddOwner(typeof(MarqueeText),
                new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits |
                                                    FrameworkPropertyMetadataOptions.AffectsMeasure |
                                                    FrameworkPropertyMetadataOptions.AffectsRender, OnTextStyleChanged));

        public static readonly DependencyProperty FontWeightProperty =
            TextElement.FontWeightProperty.AddOwner(typeof(MarqueeText),
                new FrameworkPropertyMetadata(FontWeights.Normal, FrameworkPropertyMetadataOptions.Inherits |
                                                    FrameworkPropertyMetadataOptions.AffectsMeasure |
                                                    FrameworkPropertyMetadataOptions.AffectsRender, OnTextStyleChanged));

        /// <summary>Скорость, px/сек.</summary>
        public static readonly DependencyProperty SpeedProperty =
            DependencyProperty.Register(nameof(Speed), typeof(double), typeof(MarqueeText),
                new PropertyMetadata(28.0, OnTextStyleChanged));

        /// <summary>Пауза между повторами текста, px.</summary>
        public static readonly DependencyProperty GapProperty =
            DependencyProperty.Register(nameof(Gap), typeof(double), typeof(MarqueeText),
                new FrameworkPropertyMetadata(28.0, FrameworkPropertyMetadataOptions.AffectsArrange, OnTextStyleChanged));

        /// <summary>Бежать всегда, даже если текст помещается.</summary>
        public static readonly DependencyProperty AlwaysScrollProperty =
            DependencyProperty.Register(nameof(AlwaysScroll), typeof(bool), typeof(MarqueeText),
                new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure |
                                                    FrameworkPropertyMetadataOptions.AffectsArrange, OnTextStyleChanged));

        /// <summary>Ширина «окна» бегущей строки, px (0 — по ширине текста, но не больше доступной).</summary>
        public static readonly DependencyProperty ViewportWidthProperty =
            DependencyProperty.Register(nameof(ViewportWidth), typeof(double), typeof(MarqueeText),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure, OnTextStyleChanged));

        private static readonly DependencyProperty OffsetProperty =
            DependencyProperty.Register(nameof(Offset), typeof(double), typeof(MarqueeText),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
        public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
        public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
        public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
        public double Speed { get => (double)GetValue(SpeedProperty); set => SetValue(SpeedProperty, value); }
        public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }
        public bool AlwaysScroll { get => (bool)GetValue(AlwaysScrollProperty); set => SetValue(AlwaysScrollProperty, value); }
        public double ViewportWidth { get => (double)GetValue(ViewportWidthProperty); set => SetValue(ViewportWidthProperty, value); }
        private double Offset { get => (double)GetValue(OffsetProperty); set => SetValue(OffsetProperty, value); }

        // ── состояние ───────────────────────────────────────────────────────────
        private FormattedText? _ft;
        private bool _scrolling;
        private double _period;
        private double _animWidth = -1;
        private string? _animKey;
        private Brush? _fade;
        private double _fadeWidth = -1;

        public MarqueeText()
        {
            ClipToBounds = true;
            IsVisibleChanged += (s, e) => { _animKey = null; InvalidateArrange(); };
        }

        private static void OnTextStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var m = (MarqueeText)d;
            m._ft = null;
            m._animKey = null;
            m.InvalidateMeasure();
            m.InvalidateArrange();
            m.InvalidateVisual();
        }

        private FormattedText GetFormatted()
        {
            if (_ft != null) return _ft;
            var text = Text ?? "";
            _ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal),
                FontSize,
                Foreground ?? Brushes.White,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return _ft;
        }

        // ── layout ──────────────────────────────────────────────────────────────
        protected override Size MeasureOverride(Size availableSize)
        {
            var ft = GetFormatted();
            if (string.IsNullOrEmpty(Text)) return new Size(0, ft.Height);

            double w = ViewportWidth > 0 ? ViewportWidth : ft.WidthIncludingTrailingWhitespace;
            if (!double.IsInfinity(availableSize.Width))
                w = Math.Min(w, availableSize.Width);
            return new Size(w, ft.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var ft = GetFormatted();
            double textW = ft.WidthIncludingTrailingWhitespace;
            bool scrolling = !string.IsNullOrEmpty(Text) && finalSize.Width > 0 &&
                             (AlwaysScroll || textW > finalSize.Width + 0.5);
            _period = textW + Gap;

            if (scrolling != _scrolling || Math.Abs(_animWidth - finalSize.Width) > 0.01)
            {
                _scrolling = scrolling;
                _animWidth = finalSize.Width;
                _fade = null;
                InvalidateVisual();
            }

            UpdateAnimation();
            return finalSize;
        }

        private void UpdateAnimation()
        {
            bool run = _scrolling && IsVisible && Speed > 0;
            string key = run ? $"{_period:F1}|{Speed:F1}" : "stop";
            if (key == _animKey) return;
            _animKey = key;

            if (run)
            {
                // слева направо: сдвиг от -period до 0, копия текста идёт следом — шов незаметен
                var anim = new DoubleAnimation(-_period, 0, TimeSpan.FromSeconds(_period / Speed))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                Timeline.SetDesiredFrameRate(anim, 30);
                BeginAnimation(OffsetProperty, anim);
            }
            else
            {
                BeginAnimation(OffsetProperty, null);
                Offset = 0;
            }
        }

        // ── рендер ──────────────────────────────────────────────────────────────
        protected override void OnRender(DrawingContext dc)
        {
            var ft = GetFormatted();
            if (string.IsNullOrEmpty(Text)) return;

            if (!_scrolling)
            {
                dc.DrawText(ft, new Point(0, 0));
                return;
            }

            double w = ActualWidth;
            if (_fade == null || Math.Abs(_fadeWidth - w) > 0.01)
            {
                double f = Math.Min(8.0, w / 4.0) / w;
                var b = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(w, 0)
                };
                b.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
                b.GradientStops.Add(new GradientStop(Colors.Black, f));
                b.GradientStops.Add(new GradientStop(Colors.Black, 1 - f));
                b.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
                b.Freeze();
                _fade = b;
                _fadeWidth = w;
            }

            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, ActualHeight)));
            dc.PushOpacityMask(_fade);
            for (double x = Offset; x < w; x += _period)
                dc.DrawText(ft, new Point(x, 0));
            dc.Pop();
            dc.Pop();
        }
    }
}

// MainWindow.DragDrop.cs — drag-and-drop и открытие файлов/папок.
// Добавление/замена НЕ запускает воспроизведение.
// Режимы загрузки в непустой плейлист: «Добавить», «Заменить», «В новую вкладку».
//   • обычный бросок           → спрашиваем (маленькое окно выбора);
//   • бросок с зажатым Shift   → сразу «Заменить»;
//   • бросок с зажатым Ctrl    → сразу «Добавить».
// Пустой плейлист выбора не требует — файлы просто загружаются.
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AuroraPlayer
{

    /// <summary>
    /// Небольшое окно выбора «Добавить / Заменить / В новую вкладку». Строится кодом,
    /// чтобы не требовать отдельного XAML-файла.
    /// </summary>
    internal sealed class LoadModeDialog : Window
    {
        private static readonly Brush SurfaceBrush = Frozen(Color.FromRgb(0x14, 0x12, 0x2B));
        private static readonly Brush AccentBrush = Frozen(Color.FromRgb(0x7C, 0x6B, 0xFF));
        private static readonly Brush ButtonBrush = Frozen(Color.FromRgb(0x24, 0x20, 0x4A));
        private static readonly Brush ButtonHoverBrush = Frozen(Color.FromRgb(0x3A, 0x32, 0x78));
        private static readonly Brush MutedBrush = Frozen(Color.FromRgb(0xA8, 0x9F, 0xFF));

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>Выбранный режим; null — «Отмена» / закрыли окно.</summary>
        public LoadMode? Result { get; private set; }

        public LoadModeDialog(Window owner, string header, string summary, bool allowNewTab)
        {
            Title = "Aurora Player";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            Topmost = owner.Topmost;

            if (owner.IsVisible)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            var panel = new StackPanel { Width = 300 };

            panel.Children.Add(new TextBlock
            {
                Text = header,
                Foreground = Brushes.White,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });

            panel.Children.Add(new TextBlock
            {
                Text = "Загружаем: " + summary,
                Foreground = MutedBrush,
                FontSize = 11,
                Margin = new Thickness(0, 3, 0, 12),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var addButton = MakeButton("➕  Добавить к текущим трекам", LoadMode.Add, isDefault: true, isCancel: false);
            panel.Children.Add(addButton);
            panel.Children.Add(MakeButton("♻  Заменить плейлист", LoadMode.Replace, isDefault: false, isCancel: false));
            if (allowNewTab)
                panel.Children.Add(MakeButton("🗂  В новую вкладку", LoadMode.NewTab, isDefault: false, isCancel: false));
            panel.Children.Add(MakeButton("Отмена", null, isDefault: false, isCancel: true));

            Content = new Border
            {
                Background = SurfaceBrush,
                BorderBrush = AccentBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16),
                Child = panel,
            };

            Loaded += (_, _) => addButton.Focus();
        }

        private Button MakeButton(string text, LoadMode? mode, bool isDefault, bool isCancel)
        {
            var button = new Button
            {
                Content = text,
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(12, 8, 12, 8),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Foreground = Brushes.White,
                Background = isCancel ? Brushes.Transparent : ButtonBrush,
                BorderBrush = isDefault ? AccentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                FontSize = 12,
                Cursor = Cursors.Hand,
                IsDefault = isDefault,
                IsCancel = isCancel,
                Template = CreateButtonTemplate(),
            };

            button.Click += (_, _) =>
            {
                Result = mode;
                DialogResult = mode.HasValue;
            };

            return button;
        }

        // Свой шаблон кнопки: стандартный подсвечивает кнопку светло-голубым и ломает тёмную тему
        private static ControlTemplate CreateButtonTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border)) { Name = "bd" };
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, ButtonHoverBrush, "bd"));
            template.Triggers.Add(hover);

            return template;
        }
    }
}
#nullable restore

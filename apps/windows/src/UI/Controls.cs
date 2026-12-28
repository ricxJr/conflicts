using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Conflictz.UI
{
    public enum ButtonKind { Plain, Primary, Quiet, Danger, Tinted }

    /// <summary>
    /// A button that paints itself. Skipping WPF's control templates keeps
    /// startup fast and lets one class cover every button in the app.
    /// </summary>
    public class FlatButton : Button
    {
        static readonly Typeface Icons = new Typeface("Segoe Fluent Icons, Segoe MDL2 Assets");
        string text = "", icon, hint;
        bool active, tight;
        ButtonKind kind;

        /// <summary>Less air around the text, for when words would be cut otherwise.</summary>
        public bool Tight { get => tight; set { if (tight == value) return; tight = value; InvalidateMeasure(); InvalidateVisual(); } }

        public ButtonKind Kind { get => kind; set { if (kind == value) return; kind = value; InvalidateMeasure(); InvalidateVisual(); } }
        /// <summary>Color for <see cref="ButtonKind.Tinted"/>, read at paint time so it follows the theme.</summary>
        public Func<Color> Tone;
        public bool Small, LeftAligned, Chevron, IconAfter, Stretch;
        /// <summary>Draws a pictogram instead of a font icon (layout buttons).</summary>
        public Action<DrawingContext, Rect, Color> Picture;

        public string Text { get => text; set { if (text == value) return; text = value ?? ""; Name2(); InvalidateMeasure(); InvalidateVisual(); } }
        public string Icon { get => icon; set { if (icon == value) return; icon = value; InvalidateMeasure(); InvalidateVisual(); } }
        /// <summary>Dim text at the right edge, used for shortcuts.</summary>
        public string Hint { get => hint; set { hint = value; InvalidateMeasure(); InvalidateVisual(); } }
        public bool Active { get => active; set { if (active == value) return; active = value; InvalidateVisual(); } }

        public FlatButton(string text = "", string icon = null, ButtonKind kind = ButtonKind.Plain, Action click = null, string tip = null, string id = null)
        {
            OverridesDefaultStyle = true;
            FocusVisualStyle = null;
            Template = null;
            SnapsToDevicePixels = true;
            Kind = kind;
            this.icon = icon;
            Text = text;
            if (tip != null) Tip(tip);
            if (id != null) AutomationProperties.SetAutomationId(this, id);
            if (click != null) Click += (s, e) => click();
            VerticalAlignment = VerticalAlignment.Center;
            IsEnabledChanged += (s, e) => InvalidateVisual();
            Ui.OnTheme(this, t => { InvalidateMeasure(); InvalidateVisual(); });
        }

        public FlatButton Tip(string tip)
        {
            ToolTip = tip.Length == 0 ? null : Ui.Tooltip(tip);
            if (text.Length == 0) AutomationProperties.SetName(this, tip);
            return this;
        }

        void Name2() => AutomationProperties.SetName(this, text);

        double FontPixels => Theme.Current.UiSize - (Small ? 1 : 0);
        double Pad => tight ? 5 : Small ? 8 : 12;

        FormattedText Label(string value, Color color, bool strong = false) => Ui.Text(this, value, FontPixels, color, strong);
        FormattedText Glyph(string value, Color color) => new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Icons, FontPixels + 1, Theme.Current.Brush(color), Ui.Scale(this));

        double ContentWidth()
        {
            double width = 0;
            if (Picture != null) width += 20;
            if (icon != null) width += FontPixels + 2;
            if (text.Length > 0) width += (width > 0 ? 7 : 0) + Label(text, Colors.Black, Kind == ButtonKind.Primary).WidthIncludingTrailingWhitespace;
            if (hint != null) width += 24 + Label(hint, Colors.Black).WidthIncludingTrailingWhitespace;
            if (Chevron) width += 16;
            return width;
        }

        double NaturalHeight => Math.Round(FontPixels * (Small ? 1.85 : 2.3));

        /// <summary>Width that shows everything, without going through a layout pass.</summary>
        public double NaturalWidth => Math.Ceiling(ContentWidth() + (text.Length == 0 ? NaturalHeight - FontPixels : Pad * 2));

        protected override Size MeasureOverride(Size available)
        {
            double width = NaturalWidth, height = NaturalHeight;
            return new Size(Math.Min(width, available.Width), Math.Min(height, available.Height));
        }

        protected override Size ArrangeOverride(Size size) => size;

        protected override void OnRender(DrawingContext dc)
        {
            var theme = Theme.Current;
            var box = new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1));
            Color fill = theme.Surface, line = theme.Border, ink = theme.Text;
            bool hot = IsEnabled && (IsMouseOver || IsPressed);
            double push = IsPressed ? 0.24 : 0.12;
            var tone = Kind == ButtonKind.Primary ? theme.Accent : Kind == ButtonKind.Danger ? theme.Danger : Tone?.Invoke() ?? theme.Accent;

            switch (Kind)
            {
                case ButtonKind.Primary:
                case ButtonKind.Danger:
                    fill = hot ? Theme.Mix(theme.Dark ? Colors.White : Colors.Black, tone, push) : tone;
                    line = fill;
                    ink = Theme.On(fill);
                    break;
                case ButtonKind.Tinted:
                    fill = Theme.Mix(tone, theme.Surface, hot ? 0.24 + push : 0.12);
                    line = Theme.Mix(tone, theme.Surface, 0.55);
                    ink = Theme.Contrast(tone, fill) >= 4.5 ? tone : Theme.Mix(theme.Text, tone, 0.55);
                    break;
                case ButtonKind.Quiet:
                    line = Colors.Transparent;
                    fill = active ? Theme.Mix(theme.Accent, theme.Surface, 0.16) : hot ? Theme.Mix(theme.Dim, theme.Surface, push) : Colors.Transparent;
                    break;
                default:
                    if (active) { fill = Theme.Mix(theme.Accent, theme.Surface, 0.16); line = Theme.Mix(theme.Accent, theme.Surface, 0.6); }
                    else if (hot) fill = Theme.Mix(theme.Dim, theme.Surface, push);
                    break;
            }
            if (!IsEnabled) dc.PushOpacity(0.45);
            dc.DrawRoundedRectangle(theme.Brush(fill), line == Colors.Transparent ? null : Ui.Pen(line), box, 5, 5);
            if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, Ui.Pen(theme.Accent, 2), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)), 5, 5);

            double room = ActualWidth - (text.Length == 0 ? 0 : Pad * 2), needed = Math.Min(room, ContentWidth());
            double x = LeftAligned ? Pad : text.Length == 0 && !Chevron ? (ActualWidth - ContentWidth()) / 2 : (ActualWidth - needed) / 2, right = LeftAligned ? ActualWidth - Pad : x + needed;
            if (Picture != null)
            {
                Picture(dc, new Rect(x, Math.Round(ActualHeight / 2 - 7), 20, 14), active ? theme.Accent : ink);
                x += 27;
            }
            if (Chevron) { var down = Glyph("\uE70D", theme.Dim); dc.PushTransform(new ScaleTransform(0.7, 0.7, right - 5, ActualHeight / 2)); dc.DrawText(down, new Point(right - 12, (ActualHeight - down.Height) / 2)); dc.Pop(); right -= 16; }
            if (hint != null) { var keys = Label(hint, Kind == ButtonKind.Quiet ? theme.Dim : ink); dc.DrawText(keys, new Point(right - keys.WidthIncludingTrailingWhitespace, (ActualHeight - keys.Height) / 2)); right -= keys.WidthIncludingTrailingWhitespace + 16; }
            if (icon != null && IconAfter) { var mark = Glyph(icon, ink); dc.DrawText(mark, new Point(right - mark.Width, (ActualHeight - mark.Height) / 2)); right -= FontPixels + 9; }
            else if (icon != null) { var mark = Glyph(icon, active ? theme.Accent : ink); dc.DrawText(mark, new Point(x, (ActualHeight - mark.Height) / 2)); x += FontPixels + 9; }
            if (text.Length > 0 && right > x)
            {
                var label = Label(text, ink, Kind == ButtonKind.Primary);
                label.MaxTextWidth = Math.Max(1, right - x + 1);
                label.MaxLineCount = 1;
                label.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(label, new Point(x, (ActualHeight - label.Height) / 2));
            }
            if (!IsEnabled) dc.Pop();
        }

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }
        protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e) { base.OnIsPressedChanged(e); InvalidateVisual(); }
        protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e) { base.OnIsKeyboardFocusedChanged(e); InvalidateVisual(); }
    }

    /// <summary>Small helpers that build themed elements in code.</summary>
    public static class Ui
    {
        static readonly Dictionary<(Color, double), Pen> pens = new Dictionary<(Color, double), Pen>();

        public static double Scale(Visual visual) => VisualTreeHelper.GetDpi(visual).PixelsPerDip;

        public static Pen Pen(Color color, double width = 1)
        {
            if (!pens.TryGetValue((color, width), out var pen))
            {
                pen = new Pen(Theme.Current.Brush(color), width);
                pen.Freeze();
                pens[(color, width)] = pen;
            }
            return pen;
        }

        static ResourceDictionary scrollBars;

        /// <summary>A scroll area whose bar is thin and follows the theme; WPF's own is always light.</summary>
        public static ScrollViewer Scroll(UIElement content)
        {
            if (scrollBars == null)
                scrollBars = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='12'/><Setter Property='MinWidth' Value='12'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
      <Border Background='Transparent'><Track x:Name='PART_Track' IsDirectionReversed='True'>
        <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>
        <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>
        <Track.Thumb><Thumb MinHeight='24'><Thumb.Template><ControlTemplate TargetType='Thumb'>
          <Border Margin='3,1' CornerRadius='3' Background='{DynamicResource ScrollThumb}'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
      </Track></Border></ControlTemplate></Setter.Value></Setter>
  </Style>
</ResourceDictionary>");
            var viewer = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            viewer.Resources.MergedDictionaries.Add(scrollBars);
            OnTheme(viewer, t => viewer.Resources["ScrollThumb"] = t.Brush(Theme.Mix(t.Dim, t.Surface, 0.45)));
            return viewer;
        }

        public static FormattedText Text(Visual owner, string text, double size, Color color, bool strong = false) => new FormattedText(
            text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Theme.Current.UiFont, FontStyles.Normal, strong ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, Theme.Current.Brush(color), null, TextFormattingMode.Display, Scale(owner));

        /// <summary>Text whose color and size follow the theme.</summary>
        public static TextBlock Label(string text, Func<Theme, Color> color = null, double size = 0, bool strong = false, bool wrap = false)
        {
            var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal };
            if (wrap) block.TextWrapping = TextWrapping.Wrap; else block.TextTrimming = TextTrimming.CharacterEllipsis;
            OnTheme(block, theme =>
            {
                block.Foreground = theme.Brush(color == null ? theme.Text : color(theme));
                block.FontFamily = theme.UiFont;
                block.FontSize = theme.UiSize + size;
            });
            return block;
        }

        public static Color Dim(Theme theme) => theme.Dim;

        /// <summary>Applies a theme-dependent setup now and again whenever the theme changes, while the element is in use.</summary>
        public static void OnTheme(FrameworkElement element, Action<Theme> apply)
        {
            Action handler = () => apply(Theme.Current);
            handler();
            bool attached = false;
            element.Loaded += (s, e) => { if (attached) return; attached = true; Theme.Changed += handler; handler(); };
            element.Unloaded += (s, e) => { if (!attached) return; attached = false; Theme.Changed -= handler; };
        }

        public static Border Box(UIElement child, Func<Theme, Color> background, Func<Theme, Color> border = null, Thickness? lines = null, double radius = 0, Thickness? padding = null)
        {
            var box = new Border { Child = child, CornerRadius = new CornerRadius(radius), Padding = padding ?? new Thickness(), SnapsToDevicePixels = true };
            if (border != null) box.BorderThickness = lines ?? new Thickness(1);
            OnTheme(box, theme =>
            {
                box.Background = theme.Brush(background(theme));
                if (border != null) box.BorderBrush = theme.Brush(border(theme));
            });
            return box;
        }

        public static StackPanel Row(double gap, params UIElement[] children) => Stack(Orientation.Horizontal, gap, children);
        public static StackPanel Column(double gap, params UIElement[] children) => Stack(Orientation.Vertical, gap, children);

        static StackPanel Stack(Orientation orientation, double gap, UIElement[] children)
        {
            var panel = new StackPanel { Orientation = orientation };
            foreach (var child in children)
            {
                if (child == null) continue;
                if (panel.Children.Count > 0 && child is FrameworkElement element)
                    element.Margin = orientation == Orientation.Horizontal
                        ? new Thickness(element.Margin.Left + gap, element.Margin.Top, element.Margin.Right, element.Margin.Bottom)
                        : new Thickness(element.Margin.Left, element.Margin.Top + gap, element.Margin.Right, element.Margin.Bottom);
                panel.Children.Add(child);
            }
            return panel;
        }

        /// <summary>One row grid. Widths: "auto", "*", "2*" or pixels.</summary>
        public static Grid Columns(string widths, params UIElement[] children)
        {
            var grid = new Grid();
            var converter = new GridLengthConverter();
            foreach (string width in widths.Split(' ')) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = (GridLength)converter.ConvertFromInvariantString(width) });
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i] == null) continue;
                Grid.SetColumn(children[i], i);
                grid.Children.Add(children[i]);
            }
            return grid;
        }

        public static ToolTip Tooltip(string text)
        {
            var theme = Theme.Current;
            return new ToolTip
            {
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, FontFamily = theme.UiFont, FontSize = 12, Foreground = theme.Brush(theme.Text) },
                Background = theme.Brush(theme.Surface), BorderBrush = theme.Brush(theme.Border), Padding = new Thickness(8, 5, 8, 6), HasDropShadow = false,
            };
        }

        /// <summary>Checkbox row: the box and its text form a single target.</summary>
        public static FlatButton Check(string text, bool value, Action<bool> changed, string id = null)
        {
            var button = new FlatButton(text, null, ButtonKind.Quiet, null, null, id) { LeftAligned = true, HorizontalAlignment = HorizontalAlignment.Stretch };
            bool on = value;
            button.Picture = (dc, area, ink) => DrawCheck(dc, new Rect(area.X, area.Y - 1, 16, 16), on, Theme.Current.Accent);
            void Sync() => AutomationProperties.SetItemStatus(button, on ? "on" : "off");
            Sync();
            button.Click += (s, e) => { on = !on; Sync(); button.InvalidateVisual(); changed(on); };
            return button;
        }

        public static void DrawCheck(DrawingContext dc, Rect box, bool on, Color tone, bool hot = false)
        {
            var theme = Theme.Current;
            box = new Rect(box.X + 0.5, box.Y + 0.5, box.Width - 1, box.Height - 1);
            dc.DrawRoundedRectangle(theme.Brush(on ? tone : hot ? Theme.Mix(tone, theme.Editor, 0.25) : theme.Editor), Pen(on || hot ? tone : Theme.Mix(theme.Dim, theme.Editor, 0.85), 1.2), box, 3, 3);
            if (!on) return;
            var mark = new StreamGeometry();
            using (var g = mark.Open())
            {
                g.BeginFigure(new Point(box.X + box.Width * 0.22, box.Y + box.Height * 0.52), false, false);
                g.LineTo(new Point(box.X + box.Width * 0.42, box.Y + box.Height * 0.72), true, true);
                g.LineTo(new Point(box.X + box.Width * 0.78, box.Y + box.Height * 0.28), true, true);
            }
            mark.Freeze();
            dc.DrawGeometry(null, Pen(Theme.On(tone), 1.8), mark);
        }

        // ---- Menus ----

        static Popup open;
        /// <summary>Content of the menu on screen, for the tests.</summary>
        public static FrameworkElement MenuContent => open?.Child as FrameworkElement;
        /// <summary>Windows closes a menu when any other window gets activated. The tests open many at once and turn that off.</summary>
        public static bool MenusStayOpen;

        public static void CloseMenu()
        {
            if (open != null) open.IsOpen = false;
        }

        /// <summary>Shows content under an element (or at the mouse) and closes it on any click outside or Esc.</summary>
        public static Popup Drop(UIElement anchor, FrameworkElement content, bool atMouse = false, bool alignRight = false)
        {
            CloseMenu();
            var frame = Box(content, t => t.Surface, t => Theme.Mix(t.Dim, t.Surface, 0.45), null, 8, new Thickness(6));
            var popup = new Popup
            {
                Child = frame, PlacementTarget = anchor, StaysOpen = MenusStayOpen, AllowsTransparency = true, Focusable = false,
                Placement = atMouse ? PlacementMode.MousePoint : PlacementMode.Bottom, VerticalOffset = atMouse ? 0 : 4,
            };
            if (alignRight) popup.Opened += (s, e) => popup.HorizontalOffset = anchor.RenderSize.Width - frame.ActualWidth;
            frame.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; }
                if (e.Key == Key.Down || e.Key == Key.Up)
                {
                    (Keyboard.FocusedElement as UIElement)?.MoveFocus(new TraversalRequest(e.Key == Key.Down ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous));
                    e.Handled = true;
                }
            };
            var before = Keyboard.FocusedElement;
            popup.Closed += (s, e) => { if (open == popup) open = null; if (frame.IsKeyboardFocusWithin) Keyboard.Focus(before); };
            open = popup;
            popup.IsOpen = true;
            frame.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            return popup;
        }

        public static FlatButton MenuItem(string text, Action click, string hint = null, bool active = false, bool enabled = true, string id = null)
        {
            var item = new FlatButton(text, active ? "\uE73E" : null, ButtonKind.Quiet, null, null, id) { LeftAligned = true, Hint = hint, IsEnabled = enabled, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 190 };
            item.Click += (s, e) => { CloseMenu(); click(); };
            return item;
        }

        /// <summary>A button that shows the current option and offers the others.</summary>
        public static FlatButton Choice(IList<KeyValuePair<string, string>> options, string value, Action<string> changed, string id = null, double width = 230)
        {
            string current = value;
            string Shown() => options.FirstOrDefault(o => o.Key == current).Value ?? current;
            var button = new FlatButton(Shown(), null, ButtonKind.Plain, null, null, id) { Chevron = true, LeftAligned = true, Width = width };
            button.Click += (s, e) =>
            {
                var items = Column(0, options.Select(o => (UIElement)MenuItem(o.Value, () => { current = o.Key; button.Text = Shown(); changed(o.Key); }, null, o.Key == current)).ToArray());
                var list = Scroll(items);
                list.MaxHeight = 320;
                list.MinWidth = width - 14;
                Drop(button, list);
            };
            return button;
        }

        public static FrameworkElement Number(int value, int min, int max, Action<int> changed, string id = null)
        {
            int current = value;
            var shown = Label(value.ToString());
            shown.Width = 34;
            shown.TextAlignment = TextAlignment.Center;
            void Step(int delta)
            {
                int next = Math.Max(min, Math.Min(max, current + delta));
                if (next == current) return;
                current = next;
                shown.Text = next.ToString();
                changed(next);
            }
            return Row(4, new FlatButton("", "\uE738", ButtonKind.Plain, () => Step(-1), "-", id + "-less"), shown, new FlatButton("", "\uE710", ButtonKind.Plain, () => Step(1), "+", id + "-more"));
        }

        public static TextBox Input(string value, double width, string id = null)
        {
            var box = new TextBox { Text = value, Width = width, Padding = new Thickness(6, 4, 6, 4), VerticalContentAlignment = VerticalAlignment.Center };
            if (id != null) AutomationProperties.SetAutomationId(box, id);
            OnTheme(box, t =>
            {
                box.Background = t.Brush(t.Editor);
                box.Foreground = box.CaretBrush = t.Brush(t.Text);
                box.BorderBrush = t.Brush(Theme.Mix(t.Dim, t.Surface, 0.6));
                box.FontFamily = t.UiFont;
                box.FontSize = t.UiSize;
            });
            return box;
        }
    }

    /// <summary>Lays children side by side (or stacked) by weight, with draggable gaps between them.</summary>
    public sealed class SplitPanel : Panel
    {
        public Orientation Orientation = Orientation.Horizontal;
        public double[] Weights = new double[0];
        public double Minimum = 120;
        public event Action<double[]> Resized;
        const double Gap = 6;
        int dragging = -1;

        bool Wide => Orientation == Orientation.Horizontal;
        double Along(Size size) => Wide ? size.Width : size.Height;
        double[] sizes = new double[0];

        void Share(double total)
        {
            int count = InternalChildren.Count;
            if (Weights.Length != count) Weights = Enumerable.Repeat(1.0, count).ToArray();
            double room = Math.Max(0, total - Gap * (count - 1)), sum = Weights.Sum();
            sizes = Weights.Select(w => Math.Round(room * w / sum)).ToArray();
            if (count > 0) sizes[count - 1] = Math.Max(0, room - sizes.Take(count - 1).Sum());
        }

        protected override Size MeasureOverride(Size available)
        {
            var size = new Size(double.IsInfinity(available.Width) ? 800 : available.Width, double.IsInfinity(available.Height) ? 600 : available.Height);
            Share(Along(size));
            for (int i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Measure(Wide ? new Size(sizes[i], size.Height) : new Size(size.Width, sizes[i]));
            return size;
        }

        protected override Size ArrangeOverride(Size size)
        {
            Share(Along(size));
            double at = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                InternalChildren[i].Arrange(Wide ? new Rect(at, 0, sizes[i], size.Height) : new Rect(0, at, size.Width, sizes[i]));
                at += sizes[i] + Gap;
            }
            return size;
        }

        // The gaps must be hit-testable even though nothing is drawn in them.
        protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        int GapAt(Point point)
        {
            double at = 0, value = Wide ? point.X : point.Y;
            for (int i = 0; i < sizes.Length - 1; i++)
            {
                at += sizes[i];
                if (value >= at && value <= at + Gap) return i;
                at += Gap;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var point = e.GetPosition(this);
            if (dragging < 0) { Cursor = GapAt(point) >= 0 ? (Wide ? Cursors.SizeWE : Cursors.SizeNS) : null; return; }
            double start = sizes.Take(dragging).Sum() + Gap * dragging, pair = sizes[dragging] + sizes[dragging + 1];
            double first = Math.Max(Minimum, Math.Min(pair - Minimum, (Wide ? point.X : point.Y) - start - Gap / 2));
            if (pair < Minimum * 2) return;
            double weight = Weights[dragging] + Weights[dragging + 1];
            Weights[dragging] = weight * first / pair;
            Weights[dragging + 1] = weight - Weights[dragging];
            InvalidateMeasure();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            dragging = GapAt(e.GetPosition(this));
            if (dragging < 0) return;
            if (e.ClickCount == 2) { dragging = -1; Reset(); }
            else CaptureMouse();
            e.Handled = true;
        }

        /// <summary>Back to the default proportions. Listeners get an empty array and may set their own.</summary>
        public void Reset()
        {
            Weights = new double[0];
            InvalidateMeasure();
            Resized?.Invoke(new double[0]);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (dragging >= 0) ReleaseMouseCapture();
        }

        // Also reached when something else takes the mouse away in the middle of a drag.
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (dragging < 0) return;
            dragging = -1;
            Resized?.Invoke(Weights);
        }

        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); if (dragging < 0) Cursor = null; }
    }
}

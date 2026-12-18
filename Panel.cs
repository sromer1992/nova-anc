using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NovaANC
{
    // Shown in the window's status chip.
    internal enum LinkState { Checking, Connected, Disconnected, Unavailable }

    // Left-to-right order and button names, shared by the window and the tray menu.
    internal static class Modes
    {
        internal static readonly Mode[] Order = { Mode.Transparency, Mode.Off, Mode.Anc };

        internal static string Label(Mode mode)
        {
            return mode == Mode.Anc ? "ANC" : mode == Mode.Off ? "Off" : "Transparency";
        }

        internal static int Slot(Mode mode) { return Array.IndexOf(Order, mode); }
    }

    internal sealed class Reading
    {
        internal readonly Mode Mode;
        internal readonly string Caption, Word, Detail, Footer;
        internal readonly LinkState Link;
        internal readonly bool Warning;
        internal readonly int? Headset, Spare;

        private Reading(Mode mode, string caption, string word, string detail, LinkState link, string footer, bool warning,
            int? headset = null, int? spare = null)
        {
            Mode = mode;
            Caption = caption;
            Word = word;
            Detail = detail;
            Link = link;
            Footer = footer;
            Warning = warning;
            Headset = headset;
            Spare = spare;
        }

        internal static Reading Unavailable(string caption, string detail, LinkState link = LinkState.Unavailable)
        {
            string word = link == LinkState.Disconnected ? "Offline" : link == LinkState.Checking ? "Checking" : "Waiting";
            return new Reading(Mode.Unknown, caption, word, detail, link, "Checking automatically", false);
        }

        internal static Reading From(Result result)
        {
            Mode mode = result.Mode;
            if (mode == Mode.Disconnected)
                return Unavailable("Headset offline", "Turn on the headset near its base.", LinkState.Disconnected);
            if (!Protocol.Known(mode))
                return Unavailable("Mode unknown", "The base reported an unknown mode.");

            string title = mode == Mode.Anc ? "ANC on" : mode == Mode.Off ? "ANC off" : "Transparency";
            string word = mode == Mode.Anc ? "Quiet" : mode == Mode.Off ? "Off" : "Aware";
            string detail = mode == Mode.Anc ? "Background noise is reduced." :
                mode == Mode.Off ? "No cancellation or pass-through." :
                "You can hear your surroundings.";
            string footer = "Last checked  " + DateTime.Now.ToString("HH:mm:ss");
            bool warning = false;
            if (result.Outcome == Outcome.NotConfirmed)
            {
                footer = "Change unconfirmed";
                warning = true;
            }
            else if (result.Outcome == Outcome.Stale)
            {
                footer = "Mode changed. Try again.";
                warning = true;
            }
            return new Reading(mode, title, word, detail, LinkState.Connected, footer, warning, result.Headset, result.Spare);
        }

        internal static string Level(int? value) { return value.HasValue ? value + "%" : "—"; }

        internal string Tip
        {
            get
            {
                return "Nova ANC · " + Caption + (Protocol.Known(Mode) ?
                    "\nHeadset " + Level(Headset) + " · Spare " + Level(Spare) : "");
            }
        }
    }

    // What a theme's bindings can read: {Binding Mode} is Anc, Off, Transparency or Unknown.
    public sealed class SkinState
    {
        public string Mode { get; set; }
        public bool Connected { get; set; }
        public bool Warning { get; set; }
    }

    internal sealed class Theme
    {
        internal readonly string Id, Name;

        private Theme(string id, string name)
        {
            Id = id;
            Name = name;
        }

        // Each one is themes\<Id>.xaml, embedded as <Id>.xaml.
        internal static readonly Theme[] All =
        {
            new Theme("Nova", "Nova"), new Theme("Material", "Material"), new Theme("Fluent", "Fluent"),
            new Theme("Mac", "Mac"), new Theme("Tiles", "Control tiles"), new Theme("Soft", "Soft UI"),
            new Theme("Bold", "Neo-brutalist"), new Theme("HiFi", "Hi-fi"), new Theme("Terminal", "Terminal"),
            new Theme("Swiss", "Swiss"), new Theme("Dots", "Dot matrix")
        };

        internal static Theme Find(string id)
        {
            foreach (Theme theme in All)
                if (string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase)) return theme;
            return All[0];
        }

        internal static FrameworkElement Load(string resource)
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                if (stream == null) throw new InvalidDataException("Missing " + resource + ".");
                return (FrameworkElement)XamlReader.Load(stream);
            }
        }
    }

    // One loaded theme. Themes find their parts by name:
    // Off, Transparency and Anc buttons (required); Word, Headline, Detail, Connection,
    // Checked, HeadsetValue and SpareValue text; HeadsetBar and SpareBar, which are scaled to
    // the charge; Refresh, Settings, ToTray, Quit and Next buttons; Backdrop and Reveal
    // borders for the colour reveal. Everything but the mode buttons is optional.
    internal sealed class Skin
    {
        internal readonly Theme Theme;
        internal readonly FrameworkElement Root;
        internal readonly Button[] Options;

        internal Skin(Theme theme)
        {
            Theme = theme;
            Root = Theme.Load(theme.Id + ".xaml");
            Options = new[] { Need<Button>("Off"), Need<Button>("Transparency"), Need<Button>("Anc") };
        }

        internal T Find<T>(string name) where T : class { return Root.FindName(name) as T; }

        private T Need<T>(string name) where T : class
        {
            T found = Find<T>(name);
            if (found == null) throw new InvalidDataException(Theme.Id + " theme has no " + name + ".");
            return found;
        }

        // A text element's Tag can ask for "upper", "lower", "dot" (adds a full stop) or "prompt" ("> " first).
        internal static string Shape(string text, object tag)
        {
            string style = tag as string;
            if (string.IsNullOrEmpty(style) || text == null) return text;
            if (style.Contains("upper")) text = text.ToUpperInvariant();
            if (style.Contains("lower")) text = text.ToLowerInvariant();
            if (style.Contains("dot")) text += ".";
            if (style.Contains("prompt")) text = "> " + text;
            return text;
        }

        private void SetText(string name, string text)
        {
            var block = Find<TextBlock>(name);
            if (block != null) block.Text = Shape(text, block.Tag);
        }

        internal void SetWord(string word) { SetText("Word", word); }

        // A bar is as wide as the charge's share of the element it sits in, from the left.
        private void Fill(string name, int? percent)
        {
            var bar = Find<FrameworkElement>(name);
            var track = bar == null ? null : bar.Parent as FrameworkElement;
            if (track == null) return;
            bar.HorizontalAlignment = HorizontalAlignment.Left;
            bar.SetBinding(FrameworkElement.WidthProperty, new Binding("ActualWidth")
            {
                Source = track, Converter = new Share(Math.Max(0, Math.Min(100, percent ?? 0)) / 100.0)
            });
        }

        private sealed class Share : IValueConverter
        {
            private readonly double part;
            internal Share(double part) { this.part = part; }
            public object Convert(object value, Type type, object parameter, CultureInfo culture) { return (double)value * part; }
            public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
        }

        // Everything but the big word, which Panel animates.
        internal void Apply(Reading state, bool changing, Mode? target)
        {
            bool known = Protocol.Known(state.Mode);
            Root.DataContext = new SkinState
            {
                Mode = known ? state.Mode.ToString() : "Unknown",
                Connected = known,
                Warning = state.Warning && !changing
            };
            SetText("Headline", state.Caption);
            SetText("Detail", state.Detail);
            SetText("Connection", state.Link.ToString());
            SetText("Checked", changing ? "Checking new mode…" : state.Footer);
            SetText("HeadsetValue", Reading.Level(state.Headset));
            SetText("SpareValue", Reading.Level(state.Spare));
            Fill("HeadsetBar", state.Headset);
            Fill("SpareBar", state.Spare);
            for (int i = 0; i < Options.Length; i++)
            {
                bool selected = state.Mode == (Mode)i;
                bool waiting = changing && target.HasValue && (int)target.Value == i;
                Options[i].IsEnabled = !changing && known;
                Options[i].Tag = waiting ? "pending" : selected ? "on" : null;
                AutomationProperties.SetItemStatus(Options[i], selected ? "Selected" : "");
            }
            var refresh = Find<Button>("Refresh");
            if (refresh != null) refresh.IsEnabled = !changing;
            var next = Find<Button>("Next");
            if (next != null) next.IsEnabled = !changing && known;
        }
    }

    internal sealed class Panel
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal readonly Window Window;
        internal event Action RefreshRequested, SettingsRequested;
        internal event Action<Mode> ModeRequested;
        internal event Action<Theme> ThemeChosen;
        internal Skin Skin { get; private set; }
        // A page shown in place of the controls (settings or the theme picker), or null.
        internal FrameworkElement Page { get; private set; }
        private FrameworkElement picker, pickerReturn;
        private TranslateTransform wordShift;
        private Reading lastState;
        private bool lastChanging;
        private Mode? lastTarget, lastMode;
        private string shownWord;
        private int revealToken, wordToken;

        internal Panel(Theme theme = null)
        {
            Window = new Window
            {
                Title = "Nova ANC", Width = 400, Height = 600,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true,
                Background = new SolidColorBrush(Color.FromRgb(0x22, 0x26, 0x2E)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 14
            };
            TextOptions.SetTextFormattingMode(Window, TextFormattingMode.Ideal);
            // Native rounded corners and shadow on Windows 11; ignored elsewhere.
            Window.SourceInitialized += delegate
            {
                try
                {
                    int round = 2;
                    DwmSetWindowAttribute(new WindowInteropHelper(Window).Handle, 33, ref round, sizeof(int));
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
            };
            Use(theme ?? Theme.All[0]);
        }

        internal Theme Current { get { return Skin.Theme; } }

        internal void Use(Theme theme)
        {
            var skin = new Skin(theme);
            Skin = skin;
            Wire(skin);
            wordShift = new TranslateTransform();
            var word = skin.Find<TextBlock>("Word");
            if (word != null) word.RenderTransform = wordShift;
            Window.Content = Page ?? skin.Root;
            lastMode = null;
            shownWord = null;
            ++revealToken;
            ++wordToken;
            if (lastState != null) Display(lastState, lastChanging, lastTarget);
        }

        private void Wire(Skin skin)
        {
            skin.Root.MouseLeftButtonDown += delegate
            {
                if (Mouse.LeftButton == MouseButtonState.Pressed) Window.DragMove();
            };
            On(skin, "Quit", delegate { Window.Close(); });
            On(skin, "ToTray", delegate { Window.Hide(); });
            On(skin, "Settings", delegate { if (SettingsRequested != null) SettingsRequested(); });
            On(skin, "Refresh", delegate { if (RefreshRequested != null) RefreshRequested(); });
            On(skin, "Next", delegate
            {
                if (lastState == null || !Protocol.Known(lastState.Mode)) return;
                Request(Modes.Order[(Modes.Slot(lastState.Mode) + 1) % Modes.Order.Length]);
            });
            for (int i = 0; i < skin.Options.Length; i++)
            {
                Mode mode = (Mode)i;
                skin.Options[i].Click += delegate { Request(mode); };
            }
        }

        private static void On(Skin skin, string name, RoutedEventHandler handler)
        {
            var button = skin.Find<Button>(name);
            if (button != null) button.Click += handler;
        }

        private void Request(Mode mode)
        {
            if (ModeRequested != null) ModeRequested(mode);
        }

        internal void ShowPage(FrameworkElement page)
        {
            Page = page;
            Window.Content = page ?? Skin.Root;
        }

        // The theme picker: a live preview of every theme in the current state.
        // It goes back to the page it was opened from.
        internal void ShowThemes()
        {
            if (picker != null && Page == picker) return;
            var page = Theme.Load("Themes.xaml");
            var tiles = (WrapPanel)page.FindName("Tiles");
            var tileStyle = (Style)page.FindResource("Tile");
            foreach (Theme theme in Theme.All)
            {
                var preview = new Skin(theme);
                preview.Root.Width = 400;
                preview.Root.Height = 600;
                if (lastState != null)
                {
                    preview.Apply(lastState, false, null);
                    preview.SetWord(lastState.Word);
                }
                var view = new Viewbox
                {
                    Width = 142, Height = 213, Child = preview.Root, IsHitTestVisible = false, Focusable = false,
                    Clip = new RectangleGeometry(new Rect(0, 0, 142, 213), 8, 8)
                };
                KeyboardNavigation.SetTabNavigation(view, KeyboardNavigationMode.None);
                var stack = new StackPanel();
                stack.Children.Add(view);
                stack.Children.Add(new TextBlock
                {
                    Text = theme.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 8, 0, 0)
                });
                bool current = theme == Current;
                var tile = new Button { Style = tileStyle, Content = stack, Tag = current ? "on" : null };
                AutomationProperties.SetName(tile, theme.Name + " theme");
                AutomationProperties.SetItemStatus(tile, current ? "Selected" : "");
                Theme chosen = theme;
                tile.Click += delegate
                {
                    Use(chosen);
                    if (ThemeChosen != null) ThemeChosen(chosen);
                    CloseThemes();
                };
                tiles.Children.Add(tile);
            }
            var back = page.FindName("Back") as Button;
            if (back != null) back.Click += delegate { CloseThemes(); };
            page.MouseLeftButtonDown += delegate
            {
                if (Mouse.LeftButton == MouseButtonState.Pressed) Window.DragMove();
            };
            pickerReturn = Page;
            picker = page;
            ShowPage(page);
            var first = tiles.Children.Count > 0 ? tiles.Children[0] as UIElement : null;
            if (first != null) first.Focus();
        }

        internal bool CloseThemes()
        {
            if (picker == null || Page != picker) return false;
            picker = null;
            ShowPage(pickerReturn);
            pickerReturn = null;
            return true;
        }

        private static Duration Ms(int ms) { return new Duration(TimeSpan.FromMilliseconds(ms)); }

        private static Color? Backdrop(Skin skin)
        {
            var border = skin.Find<Border>("Backdrop");
            var brush = border == null ? null : border.Background as SolidColorBrush;
            return brush == null ? (Color?)null : brush.Color;
        }

        // Covers the window in the old colour and opens a growing hole at the chosen
        // button, so the new colour spreads out from it.
        private void Reveal(Skin skin, Color from, Mode mode)
        {
            var cover = skin.Find<Border>("Reveal");
            if (cover == null) return;
            int token = ++revealToken;
            double w = skin.Root.ActualWidth, h = skin.Root.ActualHeight;
            Point origin = new Point(w / 2, h / 3);
            if (Protocol.Known(mode))
            {
                Button button = skin.Options[(int)mode];
                origin = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), skin.Root);
            }
            double reach = Math.Sqrt(Math.Pow(Math.Max(origin.X, w - origin.X), 2) +
                Math.Pow(Math.Max(origin.Y, h - origin.Y), 2));
            var hole = new EllipseGeometry(origin, 0, 0);
            cover.Background = new SolidColorBrush(from);
            cover.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, w, h)), hole);
            cover.Visibility = Visibility.Visible;
            var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            var grow = new DoubleAnimation(0, reach, Ms(640)) { EasingFunction = ease };
            grow.Completed += delegate
            {
                if (token == revealToken) cover.Visibility = Visibility.Collapsed;
            };
            hole.BeginAnimation(EllipseGeometry.RadiusXProperty, grow);
            hole.BeginAnimation(EllipseGeometry.RadiusYProperty, new DoubleAnimation(0, reach, Ms(640)) { EasingFunction = ease });
        }

        private void StopReveal(Skin skin)
        {
            ++revealToken;
            var cover = skin.Find<Border>("Reveal");
            if (cover != null) cover.Visibility = Visibility.Collapsed;
        }

        // The big word leaves in the direction of travel and springs in from the other side.
        private void SwapWord(Skin skin, string text, bool animate, int direction)
        {
            int token = ++wordToken;
            shownWord = text;
            var word = skin.Find<TextBlock>("Word");
            if (word == null) return;
            if (!animate)
            {
                skin.SetWord(text);
                wordShift.BeginAnimation(TranslateTransform.XProperty, null);
                word.BeginAnimation(UIElement.OpacityProperty, null);
                wordShift.X = 0;
                word.Opacity = 1;
                return;
            }
            var leave = new DoubleAnimation(-48 * direction, Ms(150)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            var fade = new DoubleAnimation(0, Ms(150));
            fade.Completed += delegate
            {
                if (token != wordToken) return;
                skin.SetWord(text);
                wordShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(72 * direction, 0, Ms(560))
                    { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } });
                word.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Ms(260)));
            };
            wordShift.BeginAnimation(TranslateTransform.XProperty, leave);
            word.BeginAnimation(UIElement.OpacityProperty, fade);
            FadeIn(skin.Find<UIElement>("Headline"), 120);
            FadeIn(skin.Find<UIElement>("Detail"), 200);
        }

        private static void FadeIn(UIElement element, int delay)
        {
            if (element == null) return;
            var frames = new DoubleAnimationUsingKeyFrames();
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
            frames.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + 320))));
            element.BeginAnimation(UIElement.OpacityProperty, frames);
        }

        private static void Pop(Button button)
        {
            var scale = button.RenderTransform as ScaleTransform;
            if (scale == null)
            {
                scale = new ScaleTransform(1, 1);
                button.RenderTransform = scale;
                button.RenderTransformOrigin = new Point(0.5, 0.5);
            }
            var spring = new ElasticEase { Oscillations = 1, Springiness = 5, EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.8, 1, Ms(620)) { EasingFunction = spring });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.8, 1, Ms(620)) { EasingFunction = spring });
        }

        internal void Display(Reading state, bool changing, Mode? target = null)
        {
            lastState = state;
            lastChanging = changing;
            lastTarget = target;
            Skin skin = Skin;
            bool motion = SystemParameters.ClientAreaAnimation;
            bool animate = motion && Window.IsVisible && Page == null && lastMode.HasValue;
            int direction = 1;
            if (lastMode.HasValue && Protocol.Known(lastMode.Value) && Protocol.Known(state.Mode))
                direction = Modes.Slot(state.Mode) >= Modes.Slot(lastMode.Value) ? 1 : -1;
            bool modeChanged = lastMode != state.Mode;
            Color? before = modeChanged && animate ? Backdrop(skin) : null;
            skin.Apply(state, changing, target);
            if (modeChanged)
            {
                if (before.HasValue) Reveal(skin, before.Value, state.Mode);
                else StopReveal(skin);
                // The spring is part of the reveal, so only themes with one get it.
                if (before.HasValue && Protocol.Known(state.Mode) && skin.Find<Border>("Reveal") != null)
                    Pop(skin.Options[(int)state.Mode]);
                lastMode = state.Mode;
            }
            if (shownWord != state.Word) SwapWord(skin, state.Word, animate && shownWord != null, direction);
            for (int i = 0; i < skin.Options.Length; i++)
            {
                // Pulse the button that was picked while the base confirms it.
                bool waiting = changing && target.HasValue && (int)target.Value == i;
                skin.Options[i].BeginAnimation(UIElement.OpacityProperty, waiting && motion ?
                    new DoubleAnimation(1, 0.55, Ms(420)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null);
            }
        }
    }
}

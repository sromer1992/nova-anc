using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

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

    internal sealed class Panel
    {
        // Each live mode paints the whole window; dark ink sits on top.
        private sealed class Look
        {
            internal Color Back, Ink, Muted, Rule, Warn, Idle, IdleRing;
        }

        private static readonly Color Dark = Hex("#0B0C10");

        private static Look For(Mode mode)
        {
            if (!Protocol.Known(mode))
                return new Look { Back = Hex("#22262E"), Ink = Hex("#F2F4F8"), Muted = Hex("#B3F2F4F8"),
                    Rule = Hex("#26FFFFFF"), Warn = Hex("#FFD58A"), Idle = Hex("#14FFFFFF"), IdleRing = Hex("#33FFFFFF") };
            return new Look { Back = Hex(mode == Mode.Anc ? "#5BE2BE" : mode == Mode.Transparency ? "#82BDFF" : "#E6E9EE"),
                Ink = Dark, Muted = Hex("#B80B0C10"), Rule = Hex("#240B0C10"), Warn = Hex("#6B3A00"),
                Idle = Hex("#47FFFFFF"), IdleRing = Hex("#380B0C10") };
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal readonly Window Window;
        internal readonly Button Refresh;
        internal readonly Button[] Options;
        private readonly Grid surface;
        private readonly Ellipse ripple;
        private readonly ScaleTransform rippleScale;
        private readonly TextBlock word, detail, headline, footer;
        private readonly TranslateTransform wordShift;
        private readonly SolidColorBrush back = new SolidColorBrush(), ink = new SolidColorBrush(),
            muted = new SolidColorBrush(), chip = new SolidColorBrush(), rule = new SolidColorBrush(), warn = new SolidColorBrush();
        private Mode? lastMode;
        private Brush[] rings = new Brush[3];
        private string shownWord;
        private Color backTarget;
        private int rippleToken, wordToken;

        internal Panel()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
                Window = (Window)XamlReader.Load(stream);
            Options = new[] { Find<Button>("Off"), Find<Button>("Transparency"), Find<Button>("Anc") };
            foreach (var option in Options) option.RenderTransform = new ScaleTransform(1, 1);
            foreach (Mode mode in Modes.Order) Find<TextBlock>(mode + "Label").Text = Modes.Label(mode);
            Refresh = Find<Button>("Refresh");
            surface = Find<Grid>("Surface");
            ripple = Find<Ellipse>("Ripple");
            rippleScale = Find<ScaleTransform>("RippleScale");
            word = Find<TextBlock>("Word");
            wordShift = Find<TranslateTransform>("WordShift");
            detail = Find<TextBlock>("Detail");
            headline = Find<TextBlock>("Headline");
            footer = Find<TextBlock>("Checked");

            Window.Foreground = ink;
            Find<Border>("Backdrop").Background = back;
            detail.Foreground = muted;
            Find<Border>("Rule").BorderBrush = rule;
            Find<Border>("Chip").Background = chip;

            Find<StackPanel>("Grip").MouseLeftButtonDown += delegate { Window.DragMove(); };
            Find<Button>("Quit").Click += delegate { Window.Close(); };
            Find<Button>("ToTray").Click += delegate { Window.Hide(); };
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
        }

        internal T Find<T>(string name) { return (T)Window.FindName(name); }

        private static Color Hex(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }

        private static Duration Ms(int ms) { return new Duration(TimeSpan.FromMilliseconds(ms)); }

        private static void Tint(SolidColorBrush brush, Color to, bool animate, int ms = 380)
        {
            if (animate)
            {
                brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, Ms(ms))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
                return;
            }
            brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            brush.Color = to;
        }

        // Grows a circle of the new colour out of the chosen button until it covers the window.
        private void Reveal(Color to, Point origin)
        {
            int token = ++rippleToken;
            Tint(back, backTarget, false);
            backTarget = to;
            double w = surface.ActualWidth, h = surface.ActualHeight;
            double reach = Math.Sqrt(Math.Pow(Math.Max(origin.X, w - origin.X), 2) +
                Math.Pow(Math.Max(origin.Y, h - origin.Y), 2));
            ripple.Fill = new SolidColorBrush(to);
            ripple.Width = ripple.Height = reach * 2;
            ripple.RenderTransformOrigin = new Point(0.5, 0.5);
            Canvas.SetLeft(ripple, origin.X - reach);
            Canvas.SetTop(ripple, origin.Y - reach);
            ripple.Visibility = Visibility.Visible;
            var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            var grow = new DoubleAnimation(0, 1, Ms(640)) { EasingFunction = ease };
            grow.Completed += delegate
            {
                if (token != rippleToken) return;
                Tint(back, to, false);
                ripple.Visibility = Visibility.Collapsed;
            };
            rippleScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            rippleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0, 1, Ms(640)) { EasingFunction = ease });
        }

        private void Paint(Color to)
        {
            ++rippleToken;
            backTarget = to;
            ripple.Visibility = Visibility.Collapsed;
            rippleScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            rippleScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            Tint(back, to, false);
        }

        // The big word leaves in the direction of travel and springs in from the other side.
        private void SwapWord(string text, bool animate, int direction)
        {
            int token = ++wordToken;
            shownWord = text;
            if (!animate)
            {
                word.Text = text;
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
                word.Text = text;
                wordShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(72 * direction, 0, Ms(560))
                    { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } });
                word.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Ms(260)));
            };
            wordShift.BeginAnimation(TranslateTransform.XProperty, leave);
            word.BeginAnimation(UIElement.OpacityProperty, fade);
            FadeIn(headline, 120);
            FadeIn(detail, 200);
        }

        private static void FadeIn(UIElement element, int delay)
        {
            var frames = new DoubleAnimationUsingKeyFrames();
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
            frames.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + 320))));
            element.BeginAnimation(UIElement.OpacityProperty, frames);
        }

        private static void Pop(Button button)
        {
            var scale = (ScaleTransform)button.RenderTransform;
            var spring = new ElasticEase { Oscillations = 1, Springiness = 5, EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.8, 1, Ms(620)) { EasingFunction = spring });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.8, 1, Ms(620)) { EasingFunction = spring });
        }

        private static int Slot(Mode mode) { return Array.IndexOf(Modes.Order, mode); }

        private void Draw(Mode mode, bool animate)
        {
            Look look = For(mode);
            bool known = Protocol.Known(mode);
            if (animate && look.Back != backTarget)
            {
                Point origin = known ? Options[(int)mode].TranslatePoint(new Point(42, 42), surface) :
                    new Point(surface.ActualWidth / 2, surface.ActualHeight / 3);
                Reveal(look.Back, origin);
            }
            else if (!animate) Paint(look.Back);
            Tint(ink, look.Ink, animate);
            Tint(muted, look.Muted, animate);
            Tint(rule, look.Rule, animate);
            Tint(chip, look.Idle, animate);
            Tint(warn, look.Warn, false);
            for (int i = 0; i < Options.Length; i++)
            {
                bool selected = mode == (Mode)i;
                Options[i].Background = new SolidColorBrush(selected ? Dark : look.Idle);
                Options[i].BorderBrush = rings[i] = new SolidColorBrush(selected ? Colors.Transparent : look.IdleRing);
                Options[i].Foreground = selected ? (Brush)new SolidColorBrush(look.Back) : ink;
                AutomationProperties.SetItemStatus(Options[i], selected ? "Selected" : "");
                if (selected && animate) Pop(Options[i]);
            }
        }

        internal void Display(Reading state, bool changing, Mode? target = null)
        {
            bool animate = Window.IsVisible && lastMode.HasValue && SystemParameters.ClientAreaAnimation;
            int direction = 1;
            if (lastMode.HasValue && Protocol.Known(lastMode.Value) && Protocol.Known(state.Mode))
                direction = Slot(state.Mode) >= Slot(lastMode.Value) ? 1 : -1;
            if (lastMode != state.Mode)
            {
                Draw(state.Mode, animate);
                lastMode = state.Mode;
            }
            if (shownWord != state.Word) SwapWord(state.Word, animate && shownWord != null, direction);
            headline.Text = state.Caption;
            detail.Text = state.Detail;
            Find<TextBlock>("Connection").Text = state.Link.ToString();
            Find<Ellipse>("Dot").Fill = state.Link == LinkState.Connected ? ink : muted;
            footer.Foreground = state.Warning ? warn : muted;
            footer.Text = changing ? "Checking new mode…" : state.Footer;
            Find<TextBlock>("HeadsetValue").Text = Reading.Level(state.Headset);
            Find<TextBlock>("SpareValue").Text = Reading.Level(state.Spare);
            Find<Border>("HeadsetBar").Width = 1.32 * (state.Headset ?? 0);
            Find<Border>("SpareBar").Width = 1.32 * (state.Spare ?? 0);
            for (int i = 0; i < Options.Length; i++)
            {
                Options[i].IsEnabled = !changing && Protocol.Known(state.Mode);
                bool waiting = changing && target.HasValue && (int)target.Value == i;
                // Ring the button that was picked while the base confirms it.
                Options[i].BorderBrush = waiting ? ink : rings[i];
                Options[i].BeginAnimation(UIElement.OpacityProperty, waiting && SystemParameters.ClientAreaAnimation ?
                    new DoubleAnimation(1, 0.55, Ms(420)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null);
            }
            Refresh.IsEnabled = !changing;
        }
    }
}

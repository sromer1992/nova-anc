using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaANC
{
    internal static class Tests
    {
        private static int count;

        private static void Assert(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            count++;
        }

        private static void Throws<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { count++; return; }
            throw new Exception(name);
        }

        private static byte[] Status(int mode, byte radio = 8, byte power = 8)
        {
            var frame = Protocol.Request();
            frame[10] = (byte)mode;
            frame[14] = radio;
            frame[15] = power;
            return frame;
        }

        private sealed class Fake : IReports
        {
            private readonly Queue<byte[]> queue;
            internal readonly List<Mode> Writes = new List<Mode>();

            internal Fake(params byte[][] reports) { queue = new Queue<byte[]>(reports); }
            public void Change(Mode target) { Writes.Add(target); }
            public byte[] Query()
            {
                if (queue.Count == 0) throw new TimeoutException();
                return queue.Dequeue();
            }
        }

        private static void Codec()
        {
            Assert(Device.IsCandidate(@"\\?\HID#VID_1038&PID_12e0&Mi_04&Col01#x"), "Nova");
            Assert(!Device.IsCandidate(@"\\?\HID#VID_1038&PID_1290&MI_04&Col01#x"), "original Pro");
            Assert(!Device.IsCandidate(@"\\?\HID#VID_1038&PID_12e0&Mi_03&Col01#x"), "multimedia keys");
            Assert(!Device.IsCandidate(@"\\?\HID#VID_1038&PID_12E5&MI_04&Col01#x"), "other variant");
            var request = Protocol.Request();
            Assert(request.Length == 64 && request[0] == 6 && request[1] == 0xb0 &&
                request.Skip(2).All(x => x == 0), "status command");
            foreach (Mode mode in new[] { Mode.Off, Mode.Transparency, Mode.Anc })
            {
                var cmd = Protocol.Select(mode);
                Assert(cmd.Length == 64 && cmd[0] == 6 && cmd[1] == 0xbd && cmd[2] == (int)mode &&
                    cmd.Skip(3).All(x => x == 0), "mode command");
                foreach (byte charging in new byte[] { 2, 4, 8 })
                    Assert(Protocol.Parse(Status((int)mode, 8, charging)) == mode, "mode read");
            }
            foreach (byte link in new byte[] { 1, 2, 4 })
                Assert(Protocol.Parse(Status(2, link)) == Mode.Disconnected, "ignore last mode");
            Assert(Protocol.Parse(Status(0, 8, 1)) == Mode.Disconnected, "power disconnected");
            Assert(Protocol.Parse(Status(3)) == Mode.Unknown, "unknown mode");
            Assert(Protocol.Parse(Status(2, 0)) == Mode.Unknown, "unknown link");
            Assert(Protocol.Parse(Status(2, 8, 16)) == Mode.Unknown, "unknown power");
            Throws<InvalidDataException>(() => Protocol.Parse(null), "missing reply");
            Throws<InvalidDataException>(() => Protocol.Parse(new byte[16]), "short reply");
            Throws<InvalidDataException>(() => Protocol.Parse(Protocol.Select(Mode.Off)), "wrong command");
            var notification = Status(2);
            notification[0] = 7;
            Throws<InvalidDataException>(() => Protocol.Parse(notification), "not a status reply");
            Throws<ArgumentOutOfRangeException>(() => Protocol.Select(Mode.Unknown), "no unknown mode");
            Throws<ArgumentOutOfRangeException>(() => Protocol.Select((Mode)(-1)), "no illegal mode");
        }

        private static void Controller()
        {
            var fake = new Fake(Status(2), Status(2), Status(0));
            var result = Protocol.Apply(fake, Mode.Anc, Mode.Off);
            Assert(result.Mode == Mode.Off && result.Outcome == Outcome.Changed &&
                fake.Writes.SequenceEqual(new[] { Mode.Off }), "late confirmation, one write");
            fake = new Fake(Status(0), Status(2));
            Assert(Protocol.Apply(fake, Mode.Off, Mode.Anc).Outcome == Outcome.Changed &&
                fake.Writes.SequenceEqual(new[] { Mode.Anc }), "ANC on");
            fake = new Fake(Status(2), Status(1));
            Assert(Protocol.Apply(fake, Mode.Anc, Mode.Transparency).Mode == Mode.Transparency &&
                fake.Writes.SequenceEqual(new[] { Mode.Transparency }), "transparency");
            fake = new Fake(Status(2));
            Assert(Protocol.Apply(fake, Mode.Off, Mode.Anc).Outcome == Outcome.AlreadySet &&
                fake.Writes.Count == 0, "already set");
            foreach (byte[] before in new[] { Status(1), Status(0, 4), Status(255) })
            {
                fake = new Fake(before);
                Assert(Protocol.Apply(fake, Mode.Off, Mode.Anc).Outcome == Outcome.Stale &&
                    fake.Writes.Count == 0, "stale click makes no change");
            }
            fake = new Fake(Status(2), Status(2), Status(2), Status(2), Status(2));
            result = Protocol.Apply(fake, Mode.Anc, Mode.Off);
            Assert(result.Outcome == Outcome.NotConfirmed && result.Mode == Mode.Anc &&
                fake.Writes.Count == 1 && Reading.From(result).Warning, "failed write reported");
            fake = new Fake(Status(2), Status(0, 4));
            result = Protocol.Apply(fake, Mode.Anc, Mode.Off);
            Assert(result.Outcome == Outcome.NotConfirmed && !Protocol.Known(result.Mode), "lost link");
            fake = new Fake();
            Throws<TimeoutException>(() => Protocol.Apply(fake, Mode.Off, Mode.Anc), "no initial reply");
            Assert(fake.Writes.Count == 0, "no blind write");
            fake = new Fake(Status(0));
            Throws<TimeoutException>(() => Protocol.Apply(fake, Mode.Off, Mode.Anc), "no confirmation");
            Assert(fake.Writes.Count == 1, "no resend");
        }

        private static void Snapshot(Panel panel, string name, double scale)
        {
            var root = (FrameworkElement)panel.Window.Content;
            var size = new Size(panel.Window.Width, panel.Window.Height);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)(size.Width*scale), (int)(size.Height*scale),
                96*scale, 96*scale, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Create("obj/" + name + ".png")) png.Save(output);
        }

        private static int Selected(Skin skin)
        {
            return skin.Options.Count(b => AutomationProperties.GetItemStatus(b) == "Selected");
        }

        private static void Interface()
        {
            Assert(Theme.Find("swiss").Id == "Swiss" && Theme.Find("nope") == Theme.All[0] &&
                Theme.Find(null) == Theme.All[0], "theme lookup");
            Assert(Theme.All.Select(t => t.Id).Distinct().Count() == Theme.All.Length, "theme ids unique");
            Assert(Skin.Shape("Off", "upper prompt") == "> OFF" && Skin.Shape("Off", "dot") == "Off." &&
                Skin.Shape("Off", null) == "Off", "text shaping");
            foreach (Mode mode in Enum.GetValues(typeof(Mode)))
                using (var icon = Icons.Make(mode, 32)) Assert(icon.Width == 32, "tray icon");
            var panel = new Panel();
            Directory.CreateDirectory("obj/themes");
            foreach (Theme theme in Theme.All)
            {
                panel.Use(theme);
                var skin = panel.Skin;
                Assert(panel.Window.Content == skin.Root && panel.Current == theme, theme.Id + " in use");
                foreach (Mode mode in Enum.GetValues(typeof(Mode)))
                {
                    var state = Reading.From(new Result(mode));
                    panel.Display(state, false);
                    string where = theme.Id + " " + mode + ": ";
                    Assert(skin.Options.All(b => b.IsEnabled == Protocol.Known(mode)), where + "button availability");
                    Assert(Selected(skin) == (Protocol.Known(mode) ? 1 : 0), where + "selection");
                    var word = skin.Find<TextBlock>("Word");
                    Assert(word == null || word.Text == Skin.Shape(state.Word, word.Tag), where + "word");
                    var headline = skin.Find<TextBlock>("Headline");
                    Assert(headline == null || headline.Text == Skin.Shape(state.Caption, headline.Tag), where + "headline");
                    Snapshot(panel, "themes/" + theme.Id + "-" + mode, 1);
                    panel.Display(state, true, Protocol.Known(mode) ? (Mode?)mode : null);
                    var refresh = skin.Find<Button>("Refresh");
                    Assert(!skin.Options.Any(b => b.IsEnabled) && (refresh == null || !refresh.IsEnabled),
                        where + "no overlap");
                }
                panel.Display(Reading.From(new Result(Mode.Off, Outcome.NotConfirmed)), false);
                Snapshot(panel, "themes/" + theme.Id + "-Warning", 1);
            }
            panel.Use(Theme.All[0]);
            panel.Display(Reading.From(new Result(Mode.Anc)), false);
            Snapshot(panel, "Anc150", 1.5);
            panel.ShowSettings();
            Assert(panel.Window.Content != panel.Skin.Root, "theme page open");
            Snapshot(panel, "Settings", 1);
            Assert(panel.CloseSettings() && panel.Window.Content == panel.Skin.Root && !panel.CloseSettings(),
                "theme page closes");
            panel.Window.Close();
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                Codec();
                Controller();
                Interface();
                Console.WriteLine("{0} checks passed. No hardware opened.", count);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

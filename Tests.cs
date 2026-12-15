using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Windows.Threading;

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
            Assert(!Device.IsCandidate(@"\\?\HID#VID_1038&PID_225D&MI_04&Col01#x"), "unverified Xbox base");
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

        private static void Batteries()
        {
            var s = Status(2);
            int[] percent = { 0, 12, 25, 37, 50, 62, 75, 87, 100 };
            for (int i = 0; i < percent.Length; i++)
            {
                s[6] = s[7] = (byte)i;
                Result state = Protocol.Decode(s);
                Assert(state.Headset == percent[i], "headset scale");
                Assert(state.Spare == (i == 0 ? (int?)null : percent[i]), "spare scale and empty slot");
            }
            s[6] = 255;
            s[7] = 9;
            var unavailable = Protocol.Decode(s);
            Assert(unavailable.Mode == Mode.Anc && !unavailable.Headset.HasValue && !unavailable.Spare.HasValue,
                "unknown levels do not corrupt the mode");
            s[6] = 7;
            s[7] = 8;
            s[14] = 4;
            Assert(Protocol.Decode(s).Headset == null && Protocol.Decode(s).Spare == null, "no stale battery");
            s[14] = 8;
            var after = Protocol.Apply(new Fake(Status(0), s), Mode.Off, Mode.Anc);
            Assert(after.Headset == 87 && after.Spare == 100, "use the confirmation values");
            Assert(Protocol.Apply(new Fake(s), Mode.Anc, Mode.Anc).Headset == 87, "already set");
            string tip = Reading.From(after).Tip;
            Assert(tip.Contains("87%") && tip.Contains("100%") && tip.Length < 64, "tray battery text");
        }

        private static void Settings()
        {
            var blank = Preferences.Decode(false, null);
            Assert(!blank.Startup && !blank.Notify && blank.Shortcut == "", "opt-in defaults");
            Assert(Preferences.Decode(false, -1).Shortcut == "" &&
                Preferences.Decode(false, "1").Shortcut == "", "bad saved values");
            foreach (int i in new[] { 0, 1, 2, 3, 4 })
            {
                var original = new Preferences(true, true, i, '9');
                var decoded = Preferences.Decode(true, original.Encoded);
                Assert(decoded.Modifier == i && decoded.Key == '9' && decoded.Startup && decoded.Notify, "preference round trip");
            }
            Throws<ArgumentOutOfRangeException>(() => new Preferences(false, false, 9), "bad modifiers");
            Throws<ArgumentOutOfRangeException>(() => new Preferences(false, false, 1, '!'), "bad key");
            Assert(UserPreferences.CanWriteStartup(null, "my command") &&
                !UserPreferences.CanWriteStartup("other command", "my command"), "protect existing entry");
            var active = new HashSet<int>();
            bool conflict = false;
            int saves = 0;
            var ctrlAlt = new Preferences(false, true, 1);
            var ctrlShift = new Preferences(false, true, 2);
            using (var keys = new Shortcuts((id,p) => !conflict && active.Add(id), id => active.Remove(id)))
            {
                Assert(keys.Change(ctrlAlt, () => saves++) && active.SetEquals(new[] {1}), "enable shortcut");
                conflict = true;
                Assert(!keys.Change(ctrlShift, () => saves++) && saves == 1 && active.SetEquals(new[] {1}),
                    "conflict retains previous registration");
                conflict = false;
                Throws<IOException>(() => keys.Change(ctrlShift, () => { throw new IOException(); }), "failed persistence");
                Assert(active.SetEquals(new[] {1}), "roll back reservation");
                Assert(keys.Change(ctrlShift, () => saves++) && active.SetEquals(new[] {2}), "replace shortcut");
                Assert(keys.Change(blank, () => saves++) && active.Count == 0, "turn off shortcut");
                keys.Change(ctrlAlt, delegate { });
            }
            Assert(active.Count == 0, "release shortcut on exit");
            Assert(Program.ToggleTarget(Mode.Anc) == Mode.Off && Program.ToggleTarget(Mode.Off) == Mode.Anc &&
                Program.ToggleTarget(Mode.Transparency) == Mode.Anc, "ANC shortcut");
            Assert(!Protocol.Known(Program.ToggleTarget(Mode.Unknown)), "no shortcut while offline");
            Assert(Program.ShouldNotify(true, Mode.Off, Mode.Anc, true) &&
                !Program.ShouldNotify(false, Mode.Off, Mode.Anc, true) &&
                !Program.ShouldNotify(true, Mode.Off, Mode.Off, true) &&
                !Program.ShouldNotify(true, Mode.Off, Mode.Unknown, true) &&
                !Program.ShouldNotify(true, Mode.Unknown, Mode.Anc, true) &&
                !Program.ShouldNotify(true, Mode.Off, Mode.Anc, false), "only notify a confirmed mode transition");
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

        // Exercise real window events and the async controller, including the
        // interval after a write when a second write would be unsafe.
        private sealed class SlowBase : IConnection
        {
            internal bool Timeout;
            internal int Writes, Confirmations;
            internal readonly ManualResetEvent Reply = new ManualResetEvent(false);
            public byte[] Query()
            {
                if (Writes == 0) return Status(2);
                Confirmations++;
                if (!Reply.WaitOne(3000) || Timeout) throw new TimeoutException();
                return Status(0);
            }
            public void Change(Mode target) { Writes++; }
            public void Dispose() { }
        }

        private static void PumpUntil(Func<bool> ready)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            timer.Tick += delegate
            {
                if (ready() || DateTime.UtcNow > deadline) frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Assert(ready(), "timed out waiting for window");
        }

        private sealed class PollBase : IConnection
        {
            internal int Reads;
            public byte[] Query()
            {
                var report = Status(++Reads == 1 ? 2 : 1);
                report[6] = Reads == 1 ? (byte)7 : (byte)6;
                report[7] = 8;
                return report;
            }
            public void Change(Mode target) { throw new Exception("Polling cannot write"); }
            public void Dispose() { }
        }

        private static void PollAndCancel()
        {
            var station = new PollBase();
            var panel = new Panel();
            var window = panel.Window;
            window.ShowInTaskbar = window.ShowActivated = false;
            window.Opacity = 0;
            new Program(panel, () => "test", path => station);
            window.Show();
            PumpUntil(() => panel.Find<TextBlock>("HeadsetValue").Text == "87%");
            string first = panel.Find<TextBlock>("Checked").Text;
            PumpUntil(() => panel.Find<TextBlock>("HeadsetValue").Text == "75%");
            Assert(station.Reads >= 2 && panel.Find<TextBlock>("Headline").Text == "Transparency" &&
                panel.Find<TextBlock>("Checked").Text != first, "poll reloads mode, battery and clock");
            panel.Find<Button>("Settings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(panel.Find<Grid>("PreferencesView").IsVisible, "settings from dashboard");
            panel.Find<Button>("Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(panel.Find<Grid>("Dashboard").IsVisible, "cancel returns to dashboard");
            window.Close();
        }

        private static void QuitDuringChange(bool timeout)
        {
            var station = new SlowBase { Timeout = timeout };
            var panel = new Panel();
            var window = panel.Window;
            bool closed = false;
            window.ShowInTaskbar = window.ShowActivated = false;
            window.Opacity = 0;
            window.Closed += delegate { closed = true; };
            new Program(panel, () => "test", path => station);
            window.Show();
            PumpUntil(() => panel.Options[0].IsEnabled);
            panel.Options[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => Volatile.Read(ref station.Confirmations) == 1);
            window.Close();
            Assert(!closed && !window.IsVisible, "quit waits for confirmation in background");
            station.Reply.Set();
            PumpUntil(() => closed);
            Assert(station.Writes == 1 && station.Confirmations == 1, "quit does not repeat a write");
            station.Reply.Dispose();
        }

        private static void Interface()
        {
            var panel = new Panel();
            Assert(panel.Find<TextBlock>("OffLabel").Text == "Off" && panel.Find<TextBlock>("AncLabel").Text == "ANC" &&
                panel.Find<TextBlock>("TransparencyLabel").Text == "Transparency", "button labels");
            foreach (Mode mode in Enum.GetValues(typeof(Mode)))
            {
                var state = Reading.From(new Result(mode, Outcome.Status, 87, 100));
                panel.Display(state, false);
                Assert(panel.Options.All(b => b.IsEnabled == Protocol.Known(mode)), "button availability");
                Assert(panel.Find<TextBlock>("Headline").Text == state.Caption, "headline");
                Assert(panel.Options.Count(b => System.Windows.Automation.AutomationProperties.GetItemStatus(b)
                    == "Selected") == (Protocol.Known(mode) ? 1 : 0), "selection");
                using (var icon = Icons.Make(mode, 32)) Assert(icon.Width == 32, "tray icon");
                Snapshot(panel, mode.ToString(), 1);
                if (mode == Mode.Anc) Snapshot(panel, "Anc150", 1.5);
                panel.Display(state, true);
                Assert(!panel.Options.Any(b => b.IsEnabled) && !panel.Refresh.IsEnabled, "no overlap");
            }
            panel.Display(Reading.From(new Result(Mode.Off, Outcome.NotConfirmed)), false);
            Snapshot(panel, "Warning", 1);
            Preferences saved = null;
            var page = new SettingsPage(panel, p => { saved = p; return ""; });
            page.Show(new Preferences(), "");
            Snapshot(panel, "Settings", 1);
            Assert(!panel.Find<ComboBox>("Letter").IsEnabled, "key disabled until shortcut selected");
            panel.Find<Button>("Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!page.Open && saved == null, "cancel is read-only");
            page.Show(new Preferences(true, true, 1), "Shortcut unavailable. Choose a different combination.");
            Snapshot(panel, "SettingsOn", 1);
            Assert(panel.Find<ComboBox>("Letter").IsEnabled, "key enabled");
            panel.Find<Button>("Save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!page.Open && saved.Shortcut == "Ctrl + Alt + N" && saved.Startup && saved.Notify, "saved settings");
            panel.Window.Close();
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                Codec();
                Batteries();
                Settings();
                Controller();
                Interface();
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                QuitDuringChange(false);
                QuitDuringChange(true);
                PollAndCancel();
                Console.WriteLine("{0} checks passed. No hardware opened.", count);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

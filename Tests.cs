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
                var state = Reading.From(new Result(mode));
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
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                QuitDuringChange(false);
                QuitDuringChange(true);
                Console.WriteLine("{0} checks passed. No hardware opened.", count);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

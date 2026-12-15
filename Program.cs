using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Nova ANC")]
[assembly: AssemblyProduct("Nova ANC")]
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace NovaANC
{
    internal sealed class Tray : IDisposable
    {
        private readonly Forms.NotifyIcon icon = new Forms.NotifyIcon();
        private readonly Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        private readonly Forms.ToolStripMenuItem[] choices = new Forms.ToolStripMenuItem[3];
        private Mode? lastMode;

        internal Tray(Action show, Action close, Action refresh, Action<Mode> select)
        {
            menu.Items.Add("Open Nova ANC", null, delegate { show(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            foreach (Mode mode in Modes.Order)
            {
                choices[(int)mode] = new Forms.ToolStripMenuItem(Modes.Label(mode), null, delegate { select(mode); });
                menu.Items.Add(choices[(int)mode]);
            }
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Refresh", null, delegate { refresh(); });
            menu.Items.Add("Quit", null, delegate { close(); });
            icon.ContextMenuStrip = menu;
            icon.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left) show();
            };
        }

        internal void Display(Reading state, bool changing)
        {
            icon.Text = "Nova ANC  ·  " + (changing ? "Checking change…" : state.Caption);
            if (lastMode != state.Mode)
            {
                var old = icon.Icon;
                icon.Icon = Icons.Make(state.Mode, 32);
                if (old != null) old.Dispose();
                lastMode = state.Mode;
                icon.Visible = true;
            }
            for (int i = 0; i < choices.Length; i++)
            {
                choices[i].Checked = state.Mode == (Mode)i;
                choices[i].Enabled = !changing && Protocol.Known(state.Mode);
            }
        }

        public void Dispose()
        {
            icon.Visible = false;
            if (icon.Icon != null) icon.Icon.Dispose();
            icon.Dispose();
            menu.Dispose();
        }
    }

    internal sealed class Program
    {
        private readonly Panel panel;
        private readonly Func<string> find;
        private readonly Func<string, IConnection> open;
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private Tray tray;
        private Reading state = Reading.Unavailable("Checking…", "Looking for your USB base station.", LinkState.Checking);
        private string currentPath;
        private bool busy, changing, closed, quitting;
        private Mode? queued, sending;
        private DateTime warningUntil;

        [STAThread]
        public static void Main()
        {
            bool first;
            using (var raise = new EventWaitHandle(false, EventResetMode.AutoReset,
                       @"Local\NovaANC.12E0.Open.v1", out first))
            {
                if (!first) { raise.Set(); return; }
                var app = new Application();
                var main = new Program(new Panel(), Device.Find, path => new Device(path));
                main.tray = new Tray(main.Show, main.panel.Window.Close, main.Refresh, main.Select);
                main.Render();
                var waiter = ThreadPool.RegisterWaitForSingleObject(raise, delegate
                {
                    app.Dispatcher.BeginInvoke(new Action(main.Show));
                }, null, Timeout.Infinite, false);
                try { app.Run(main.panel.Window); }
                finally { waiter.Unregister(null); main.tray.Dispose(); }
            }
        }

        internal Program(Panel view, Func<string> findBase, Func<string, IConnection> openBase)
        {
            panel = view;
            find = findBase;
            open = openBase;
            Window window = panel.Window;
            panel.Refresh.Click += delegate { Refresh(); };
            for (int i = 0; i < panel.Options.Length; i++)
            {
                Mode mode = (Mode)i;
                panel.Options[i].Click += delegate { Select(mode); };
            }
            window.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) window.Hide();
                if (e.Key == Key.F5) Refresh();
            };
            window.Loaded += delegate { Refresh(); };
            window.Closing += delegate(object sender, CancelEventArgs e)
            {
                // Let a pending confirmation finish, then exit from Update.
                if (changing)
                {
                    quitting = true;
                    window.Hide();
                    e.Cancel = true;
                    return;
                }
                closed = true;
                timer.Stop();
            };
            timer.Tick += delegate { Refresh(); };
            Render();
        }

        private void Show()
        {
            if (closed || quitting) return;
            panel.Window.Show();
            panel.Window.Activate();
            Refresh();
        }

        private void Refresh() { if (!busy) Update(null); }

        private void Select(Mode target)
        {
            if (closed || quitting || changing || !Protocol.Known(state.Mode)) return;
            if (busy) { queued = target; return; }
            Update(target);
        }

        private void Render()
        {
            panel.Display(state, changing, sending);
            if (tray != null) tray.Display(state, changing);
        }

        // No persistent device lock. Each operation gets a fresh shared handle.
        private Reading Read(Mode? target, Mode prior, string expectedPath, out string path)
        {
            path = null;
            try
            {
                path = find();
                if (path == null)
                    return Reading.Unavailable("Base offline", "Connect the base station by USB.", LinkState.Disconnected);
                using (var device = open(path))
                {
                    Result result;
                    if (target.HasValue && path == expectedPath)
                        result = Protocol.Apply(device, prior, target.Value);
                    else
                        result = new Result(Protocol.Parse(device.Query()), target.HasValue ? Outcome.Stale : Outcome.Status);
                    return Reading.From(result);
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 5 || ex.NativeErrorCode == 32)
                    return Reading.Unavailable("Base busy", "USB is busy. Retrying automatically.");
                return Reading.Unavailable("Base unavailable", "Check the USB cable. Retrying.");
            }
            catch (TimeoutException)
            {
                return Reading.Unavailable("No response", "The base didn't reply. Retrying.");
            }
            catch (IOException) { return Reading.Unavailable("Status unavailable", "Couldn't read the base. Retrying."); }
        }

        private async void Update(Mode? target)
        {
            if (closed || busy) return;
            timer.Stop();
            busy = true;
            changing = target.HasValue;
            sending = target;
            if (changing) Render();
            Mode prior = state.Mode;
            string path = currentPath, found = null;
            var next = await Task.Run(() => Read(target, prior, path, out found));
            if (closed) return;
            currentPath = found;
            if (next.Warning) warningUntil = DateTime.UtcNow.AddSeconds(6);
            if (!state.Warning || next.Mode != prior || target.HasValue || DateTime.UtcNow >= warningUntil)
                state = next;
            changing = busy = false;
            sending = null;
            Render();
            if (quitting)
            {
                panel.Window.Close();
                return;
            }
            if (queued.HasValue)
            {
                Mode pending = queued.Value;
                queued = null;
                if (state.Mode == prior && currentPath == path && Protocol.Known(state.Mode))
                {
                    Select(pending);
                    return;
                }
            }
            timer.Interval = TimeSpan.FromSeconds(panel.Window.IsVisible ? 2.5 : 5);
            timer.Start();
        }
    }
}

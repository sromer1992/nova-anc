using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Security;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Nova ANC")]
[assembly: AssemblyProduct("Nova ANC")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace NovaANC
{
    internal sealed class Tray : IDisposable
    {
        private readonly Forms.NotifyIcon icon = new Forms.NotifyIcon();
        private readonly Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        private readonly Forms.ToolStripMenuItem[] choices = new Forms.ToolStripMenuItem[3];
        private Mode? lastMode;

        internal Tray(Action show, Action close, Action refresh, Action<Mode> select, Action settings, Action themes)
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
            menu.Items.Add("Theme…", null, delegate { themes(); });
            menu.Items.Add("Settings", null, delegate { settings(); });
            menu.Items.Add("Quit", null, delegate { close(); });
            icon.ContextMenuStrip = menu;
            icon.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left) show();
            };
        }

        internal void Display(Reading state, bool changing)
        {
            icon.Text = changing ? "Nova ANC · Checking change…" : state.Tip;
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

        internal void Alert(string text)
        {
            icon.ShowBalloonTip(2400, "Nova ANC", text, Forms.ToolTipIcon.None);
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
        private Preferences preferences = new Preferences();
        private SettingsPage page;
        private Shortcuts shortcuts;
        private string settingsError = "";
        private Reading state = Reading.Unavailable("Checking…", "Looking for your USB base station.", LinkState.Checking);
        private string currentPath;
        private bool busy, changing, closed, quitting;
        private Mode? queued, sending;
        private DateTime warningUntil;

        [STAThread]
        public static void Main(string[] args)
        {
            bool startup = args.Length == 1 && args[0] == "--tray";
            bool first;
            using (var raise = new EventWaitHandle(false, EventResetMode.AutoReset,
                       @"Local\NovaANC.12E0.Open.v1", out first))
            {
                if (!first) { if (!startup) raise.Set(); return; }
                var app = new Application();
                var main = new Program(new Panel(Theme.Find(UserPreferences.LoadTheme())), Device.Find, path => new Device(path));
                app.MainWindow = main.panel.Window;
                app.Startup += delegate { main.Start(startup); };
                var waiter = ThreadPool.RegisterWaitForSingleObject(raise, delegate
                {
                    app.Dispatcher.BeginInvoke(new Action(main.Show));
                }, null, Timeout.Infinite, false);
                try { app.Run(); }
                finally
                {
                    waiter.Unregister(null);
                    if (main.shortcuts != null) main.shortcuts.Dispose();
                    if (main.tray != null) main.tray.Dispose();
                }
            }
        }

        private void Start(bool startup)
        {
            shortcuts = Shortcuts.Attach(panel.Window, Toggle);
            tray = new Tray(Show, panel.Window.Close, Refresh, Select, OpenSettings, OpenThemes);
            try
            {
                preferences = UserPreferences.Load();
                if (!shortcuts.Change(preferences, delegate { }))
                    settingsError = "Shortcut unavailable. Choose a different combination.";
            }
            catch (Exception ex)
            {
                if (!SettingsFailure(ex)) throw;
                settingsError = "Could not read settings. Defaults are in use.";
            }
            Render();
            if (startup) Refresh();
            else Show();
            if (settingsError.Length != 0) tray.Alert(settingsError);
        }

        private static bool SettingsFailure(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException;
        }

        private void OpenSettings()
        {
            if (closed || quitting) return;
            Show();
            panel.CloseThemes();
            if (!page.Open) page.Show(preferences, settingsError);
        }

        private void OpenThemes()
        {
            if (closed || quitting) return;
            Show();
            panel.ShowThemes();
        }

        // Picking a theme applies and saves it at once, unlike the settings page.
        private void SaveTheme(Theme theme)
        {
            try { UserPreferences.SaveTheme(theme.Id); }
            catch (Exception ex)
            {
                if (!SettingsFailure(ex)) throw;
                if (tray != null) tray.Alert("Could not save the theme. It applies until Nova ANC closes.");
            }
        }

        private string SaveSettings(Preferences next)
        {
            try
            {
                if (!shortcuts.Change(next, () => UserPreferences.Save(next)))
                    return "Shortcut unavailable. Choose a different combination.";
                preferences = next;
                settingsError = "";
                return "";
            }
            catch (Exception ex)
            {
                if (!SettingsFailure(ex)) throw;
                return "Could not save. Check Windows permissions and any existing Nova ANC startup entry.";
            }
        }

        internal static Mode ToggleTarget(Mode current)
        {
            if (!Protocol.Known(current)) return Mode.Unknown;
            return current == Mode.Anc ? Mode.Off : Mode.Anc;
        }

        private void Toggle()
        {
            if (!page.Open) Select(ToggleTarget(state.Mode));
        }

        internal Program(Panel view, Func<string> findBase, Func<string, IConnection> openBase)
        {
            panel = view;
            find = findBase;
            open = openBase;
            Window window = panel.Window;
            page = new SettingsPage(panel, SaveSettings);
            panel.SettingsRequested += OpenSettings;
            panel.RefreshRequested += Refresh;
            panel.ModeRequested += Select;
            panel.ThemeChosen += SaveTheme;
            window.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    if (page.DropDownOpen) return;
                    // Leave the theme picker first, then settings, then hide the window.
                    if (!panel.CloseThemes())
                    {
                        if (page.Open) page.Close();
                        else window.Hide();
                    }
                    e.Handled = true;
                }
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
            if (closed || quitting || changing || !Protocol.Known(target) || !Protocol.Known(state.Mode)) return;
            if (busy) { queued = target; return; }
            Update(target);
        }

        private void Render()
        {
            panel.Display(state, changing, sending);
            if (tray != null) tray.Display(state, changing);
        }

        internal static bool ShouldNotify(bool enabled, Mode prior, Mode next, bool sameDevice)
        {
            return enabled && sameDevice && Protocol.Known(prior) && Protocol.Known(next) && prior != next;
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
                        result = Protocol.Decode(device.Query(), target.HasValue ? Outcome.Stale : Outcome.Status);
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
            if (tray != null && ShouldNotify(preferences.Notify, prior, state.Mode, path == found))
                tray.Alert(state.Caption + " · " + state.Word);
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

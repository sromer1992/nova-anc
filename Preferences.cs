using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace NovaANC
{
    internal sealed class Preferences
    {
        internal const string Keys = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        internal static readonly string[] Modifiers = { "Off", "Ctrl + Alt", "Ctrl + Shift", "Alt + Shift", "Ctrl + Alt + Shift" };
        internal static readonly uint[] Flags = { 0, 3, 6, 5, 7 };
        internal readonly int Modifier;
        internal readonly char Key;
        internal readonly bool Notify, Startup;

        internal Preferences(bool startup = false, bool notify = false, int modifier = 0, char key = 'N')
        {
            Startup = startup;
            Notify = notify;
            Modifier = modifier;
            Key = key;
            if (modifier < 0 || modifier >= Flags.Length || Keys.IndexOf(key) < 0) throw new ArgumentOutOfRangeException();
        }

        internal string Shortcut { get { return Modifier == 0 ? "" : Modifiers[Modifier] + " + " + Key; } }
        internal int Encoded { get { return (Notify ? 0x10000 : 0) | Modifier << 8 | Key; } }
        internal static Preferences Decode(bool startup, object data)
        {
            if (data is int)
            {
                int n = (int)data;
                char key = (char)(n & 255);
                int mod = (n >> 8) & 255;
                if (n >= 0 && n <= 0x1ffff && mod < Flags.Length && Keys.IndexOf(key) >= 0)
                    return new Preferences(startup, (n & 0x10000) != 0, mod, key);
            }
            return new Preferences(startup);
        }
    }

    internal static class UserPreferences
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string App = @"Software\NovaANC";
        private const string Entry = "NovaANC";
        private static readonly string Command = "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --tray";

        private static object Get(string path, string name)
        {
            using (var item = Registry.CurrentUser.OpenSubKey(path))
                return item == null ? null : item.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        internal static Preferences Load()
        {
            return Preferences.Decode(Equals(Get(Run, Entry), Command), Get(App, "Options"));
        }

        // The theme is saved as soon as it is picked, apart from the settings page's Save.
        internal static string LoadTheme()
        {
            try { return Get(App, "Theme") as string; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
        }

        internal static void SaveTheme(string id)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(App))
                key.SetValue("Theme", id, RegistryValueKind.String);
        }

        internal static bool CanWriteStartup(object existing, string command)
        {
            return existing == null || Equals(existing, command);
        }

        internal static void Save(Preferences next)
        {
            object current = Get(Run, Entry);
            bool startupChanged = next.Startup != Equals(current, Command);
            if (startupChanged && (!CanWriteStartup(current, Command) || Command.Length > 260))
                throw new IOException("Startup entry is unavailable.");

            // Write only on Save. If Windows refuses the startup change, restore the old options.
            object old = Get(App, "Options");
            using (var key = Registry.CurrentUser.CreateSubKey(App))
            {
                key.SetValue("Options", next.Encoded, RegistryValueKind.DWord);
                try
                {
                    if (startupChanged)
                    {
                        using (var run = Registry.CurrentUser.CreateSubKey(Run))
                        {
                            if (next.Startup) run.SetValue(Entry, Command, RegistryValueKind.String);
                            else run.DeleteValue(Entry, false);
                        }
                    }
                }
                catch
                {
                    if (old == null) key.DeleteValue("Options", false);
                    else key.SetValue("Options", old);
                    throw;
                }
            }
        }
    }

    // Register only the requested chord. There is no keyboard hook or key logging.
    internal sealed class Shortcuts : IDisposable
    {
        private readonly Func<int, Preferences, bool> register;
        private readonly Action<int> remove;
        private int active;
        private string current = "";

        internal Shortcuts(Func<int, Preferences, bool> add, Action<int> release)
        {
            register = add;
            remove = release;
        }

        internal static Shortcuts Attach(Window window, Action toggle)
        {
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
            var keys = new Shortcuts((id, p) => RegisterHotKey(handle, id,
                Preferences.Flags[p.Modifier] | 0x4000, p.Key), id => UnregisterHotKey(handle, id));
            HwndSource.FromHwnd(handle).AddHook(delegate(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
            {
                if (msg == 0x312 && keys.active != 0 && wp == (IntPtr)keys.active)
                {
                    handled = true;
                    window.Dispatcher.BeginInvoke(toggle);
                }
                return IntPtr.Zero;
            });
            return keys;
        }

        internal bool Change(Preferences next, Action save)
        {
            if (current == next.Shortcut) { save(); return true; }
            int candidate = next.Modifier == 0 ? 0 : active == 1 ? 2 : 1;
            if (candidate != 0 && !register(candidate, next)) return false;
            try { save(); }
            catch
            {
                if (candidate != 0) remove(candidate);
                throw;
            }
            if (active != 0) remove(active);
            active = candidate;
            current = next.Shortcut;
            return true;
        }

        public void Dispose()
        {
            if (active != 0) remove(active);
            active = 0;
            current = "";
        }

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    }

    // Preferences.xaml, shown in place of the controls.
    internal sealed class SettingsPage
    {
        private readonly Panel panel;
        private readonly FrameworkElement root;
        private readonly ComboBox modifiers, key;
        private readonly CheckBox startup, notify;
        private readonly TextBlock message, themeName;
        // Still open while the theme picker is shown on top of it.
        internal bool Open { get; private set; }

        internal SettingsPage(Panel panel, Func<Preferences, string> save)
        {
            this.panel = panel;
            root = Theme.Load("Preferences.xaml");
            startup = Find<CheckBox>("Startup");
            notify = Find<CheckBox>("Notify");
            modifiers = Find<ComboBox>("Modifiers");
            key = Find<ComboBox>("Letter");
            modifiers.ItemsSource = Preferences.Modifiers;
            key.ItemsSource = Preferences.Keys.ToCharArray();
            modifiers.SelectionChanged += delegate { key.IsEnabled = modifiers.SelectedIndex > 0; };
            message = Find<TextBlock>("SettingMessage");
            themeName = Find<TextBlock>("ThemeName");
            panel.ThemeChosen += delegate(Theme theme) { themeName.Text = theme.Name; };
            Find<TextBlock>("Version").Text = "v" + typeof(SettingsPage).Assembly.GetName().Version.ToString(3);
            Find<DockPanel>("SettingsGrip").MouseLeftButtonDown += delegate { panel.Window.DragMove(); };
            Find<Button>("ChooseTheme").Click += delegate { panel.ShowThemes(); };
            Find<Button>("Cancel").Click += delegate { Close(); };
            Find<Button>("Save").Click += delegate
            {
                var next = new Preferences(startup.IsChecked == true, notify.IsChecked == true,
                    modifiers.SelectedIndex, Preferences.Keys[key.SelectedIndex]);
                message.Text = save(next);
                if (string.IsNullOrEmpty(message.Text)) Close();
            };
        }

        internal T Find<T>(string name) where T : class { return root.FindName(name) as T; }

        internal bool DropDownOpen { get { return modifiers.IsDropDownOpen || key.IsDropDownOpen; } }

        internal void Show(Preferences options, string error)
        {
            startup.IsChecked = options.Startup;
            notify.IsChecked = options.Notify;
            modifiers.SelectedIndex = options.Modifier;
            key.SelectedIndex = Preferences.Keys.IndexOf(options.Key);
            message.Text = error;
            themeName.Text = panel.Current.Name;
            Open = true;
            panel.ShowPage(root);
            startup.Focus();
        }

        internal void Close()
        {
            Open = false;
            panel.ShowPage(null);
            var settings = panel.Skin.Find<Button>("Settings");
            if (settings != null) settings.Focus();
        }
    }
}

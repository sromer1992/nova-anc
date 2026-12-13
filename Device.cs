using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace NovaANC
{
    // Only the PC/PlayStation Nova Pro Wireless base (1038:12E0) on USB.
    // The audio interfaces, consumer keys and GG sync collection are separate.
    internal sealed class Device : IDisposable, IReports
    {
        private const string Prefix = @"\\?\HID#VID_1038&PID_12E0&MI_04&";
        private const int Pending = 997;
        private readonly SafeFileHandle handle;
        private readonly ManualResetEvent ready = new ManualResetEvent(false);
        private static readonly Stopwatch spacing = Stopwatch.StartNew();
        internal readonly string Path;

        internal static bool IsCandidate(string path)
        {
            return path != null && path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string[] Interfaces()
        {
            Guid guid;
            HidD_GetHidGuid(out guid);
            for (int i = 0; i < 3; i++)
            {
                uint count;
                uint code = CM_Get_Device_Interface_List_SizeW(out count, ref guid, null, 0);
                if (code != 0 || count > 1048576) break;
                var list = new char[count];
                code = CM_Get_Device_Interface_ListW(ref guid, null, list, count, 0);
                if (code == 0)
                    return new string(list).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                if (code != 0x1a) break; // CR_BUFFER_SMALL during hotplug
            }
            throw new IOException("Windows could not list USB devices.");
        }

        private static SafeFileHandle OpenPath(string path, uint access)
        {
            // FILE_SHARE_READ | FILE_SHARE_WRITE, OPEN_EXISTING, FILE_FLAG_OVERLAPPED
            var file = CreateFileW(path, access, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            return file;
        }

        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct Caps
        {
            public ushort Usage, Page, Input, Output, Feature;
        }

        private static bool IsCommand(SafeFileHandle file)
        {
            IntPtr data;
            if (!HidD_GetPreparsedData(file, out data)) throw new IOException("USB details unavailable.");
            try
            {
                Caps caps;
                return HidP_GetCaps(data, out caps) == 0x110000 && caps.Page == 0xffc0 &&
                       caps.Usage == 1 && caps.Input == 64 && caps.Output == 64;
            }
            finally { HidD_FreePreparsedData(data); }
        }

        internal static string Find()
        {
            string match = null;
            foreach (string path in Interfaces().Where(IsCandidate))
            {
                using (var file = OpenPath(path, 0))
                {
                    if (!IsCommand(file)) continue;
                    if (match != null) throw new IOException("Connect just one Nova Pro Wireless base.");
                    match = path;
                }
            }
            return match;
        }

        internal Device(string path)
        {
            if (!IsCandidate(path)) throw new IOException("No compatible base.");
            Path = path;
            handle = OpenPath(path, 0xc0000000);
            try
            {
                if (!IsCommand(handle)) throw new IOException("Wrong USB interface.");
            }
            catch { Dispose(); throw; }
        }

        // One worker owns the handle. Keep both buffers alive until Windows
        // confirms completion, even if the device disappears during a read.
        private unsafe int Transfer(bool send, byte[] report, int timeout)
        {
            ready.Reset();
            NativeOverlapped op = new NativeOverlapped();
            op.EventHandle = ready.SafeWaitHandle.DangerousGetHandle();
            fixed (byte* buffer = report)
            {
                bool done = send ? WriteFile(handle, buffer, report.Length, IntPtr.Zero, &op)
                                 : ReadFile(handle, buffer, report.Length, IntPtr.Zero, &op);
                int error = Marshal.GetLastWin32Error();
                if (!done && error != Pending) throw new Win32Exception(error);
                int size;
                if (!done && !ready.WaitOne(timeout))
                {
                    CancelIoEx(handle, &op);
                    GetOverlappedResult(handle, &op, out size, true);
                    throw new TimeoutException("No reply from the base station.");
                }
                if (!GetOverlappedResult(handle, &op, out size, true))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return size;
            }
        }

        public byte[] Query()
        {
            Send(Protocol.Request());
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 650)
            {
                var response = new byte[64];
                int size = Transfer(false, response, Math.Max(1, 650 - (int)clock.ElapsedMilliseconds));
                if (size == 64 && response[0] == 6 && response[1] == 0xb0) return response;
                // Shared HID handles may also see responses to GG commands.
            }
            throw new TimeoutException("No wireless status reply.");
        }

        private void Send(byte[] report)
        {
            int delay = 65 - (int)Math.Min(65, spacing.ElapsedMilliseconds);
            if (delay > 0) Thread.Sleep(delay);
            try
            {
                if (Transfer(true, report, 650) != report.Length)
                    throw new IOException("Incomplete USB command.");
            }
            finally { spacing.Restart(); }
        }

        public void Change(Mode mode) { Send(Protocol.Select(mode)); }

        public void Dispose()
        {
            handle.Dispose();
            ready.Dispose();
        }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle file, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out Caps caps);
        [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid guid, string id, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_Interface_ListW(ref Guid guid, string id, [Out] char[] list, uint size, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern unsafe bool WriteFile(SafeFileHandle file, byte* data, int size, IntPtr bytes, NativeOverlapped* op);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern unsafe bool ReadFile(SafeFileHandle file, byte* data, int size, IntPtr bytes, NativeOverlapped* op);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern unsafe bool CancelIoEx(SafeFileHandle file, NativeOverlapped* op);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern unsafe bool GetOverlappedResult(SafeFileHandle file, NativeOverlapped* op, out int size, bool wait);
    }
}

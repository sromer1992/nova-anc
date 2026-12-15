// Read-only hardware check: prints the base station's current status.
// Build from the repo root:
//   & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /unsafe /out:obj\Probe.exe tools\Probe.cs Device.cs Protocol.cs
using System;

namespace NovaANC
{
    internal static class Probe
    {
        public static int Main()
        {
            try
            {
                string path = Device.Find();
                if (path == null) { Console.WriteLine("Base station not found."); return 2; }
                using (var device = new Device(path))
                {
                    byte[] s = device.Query();
                    Mode mode = Protocol.Parse(s);
                    Console.WriteLine("Nova Pro Wireless | {0} | mode={1}, radio={2}, battery state={3}",
                        mode, s[10], s[14], s[15]);
                    return Protocol.Known(mode) ? 0 : 3;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

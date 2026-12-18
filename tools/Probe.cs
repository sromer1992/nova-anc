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
                    var status = Protocol.Decode(s);
                    Console.WriteLine("Nova Pro Wireless | {0} | Headset {1} | Spare {2} | radio={3}, power={4}",
                        status.Mode, Percent(status.Headset), Percent(status.Spare), s[14], s[15]);
                    return Protocol.Known(status.Mode) ? 0 : 3;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        private static string Percent(int? value) { return value.HasValue ? value + "%" : "unknown"; }
    }
}

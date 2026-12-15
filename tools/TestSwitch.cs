// Live hardware check: switches the noise control mode, then restores the starting mode.
// Don't run it during normal use. Build from the repo root, then run with --test-and-restore:
//   & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /unsafe /out:obj\TestSwitch.exe tools\TestSwitch.cs Device.cs Protocol.cs
using System;
using System.Threading;

namespace NovaANC
{
    internal sealed class TestSwitch : IReports
    {
        private Device device;
        private bool attempted;

        public byte[] Query() { return device.Query(); }

        public void Change(Mode mode)
        {
            attempted = true;
            device.Change(mode);
        }

        private int Run()
        {
            string path = Device.Find();
            if (path == null) throw new InvalidOperationException("Missing base.");
            Mode start, target;
            bool switched = false, restored = false;
            using (device = new Device(path))
            {
                start = Protocol.Parse(Query());
                Console.WriteLine("Starting mode: " + start);
                if (!Protocol.Known(start)) return 2;
                target = start == Mode.Anc ? Mode.Off : Mode.Anc;
                try
                {
                    Result result = Protocol.Apply(this, start, target);
                    Thread.Sleep(550);
                    Mode second = Protocol.Parse(Query());
                    Console.WriteLine("Requested {0}: {1} ({2}), later read: {3}",
                        target, result.Mode, result.Outcome, second);
                    switched = result.Outcome == Outcome.Changed && second == target;
                }
                finally
                {
                    if (attempted)
                    {
                        // Use the same handle to restore even if a read timed out.
                        // Never send a command to a different base on reconnect.
                        device.Change(start);
                        for (int i = 0; i < 4; i++)
                        {
                            Thread.Sleep(250);
                            Mode read = Protocol.Parse(Query());
                            Console.WriteLine("Restore read: " + read);
                            if (read == start) { restored = true; break; }
                        }
                    }
                }
            }
            Thread.Sleep(900);
            using (var fresh = new Device(path))
            {
                Mode final = Protocol.Parse(fresh.Query());
                Console.WriteLine("Independent final read: " + final);
                return switched && restored && final == start ? 0 : 3;
            }
        }

        public static int Main(string[] args)
        {
            if (args.Length != 1 || args[0] != "--test-and-restore") return 4;
            try { return new TestSwitch().Run(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

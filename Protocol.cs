using System;
using System.IO;
using System.Threading;

namespace NovaANC
{
    internal enum Mode { Off = 0, Transparency = 1, Anc = 2, Disconnected, Unknown }

    internal interface IReports
    {
        byte[] Query();
        void Change(Mode mode);
    }

    internal interface IConnection : IReports, IDisposable { }

    internal enum Outcome { Status, Changed, AlreadySet, Stale, NotConfirmed }

    internal sealed class Result
    {
        internal readonly Mode Mode;
        internal readonly Outcome Outcome;
        internal readonly int? Headset, Spare;

        internal Result(Mode mode, Outcome outcome = Outcome.Status, int? headset = null, int? spare = null)
        {
            Mode = mode;
            Outcome = outcome;
            Headset = headset;
            Spare = spare;
        }
    }

    internal static class Protocol
    {
        internal static bool Known(Mode mode) { return mode >= Mode.Off && mode <= Mode.Anc; }

        internal static byte[] Request()
        {
            byte[] frame = new byte[64];
            frame[0] = 6;
            frame[1] = 0xb0;
            return frame;
        }

        internal static byte[] Select(Mode mode)
        {
            if (!Known(mode)) throw new ArgumentOutOfRangeException("mode");
            byte[] frame = new byte[64];
            frame[0] = 6;
            frame[1] = 0xbd;
            frame[2] = (byte)mode;
            return frame;
        }

        internal static Mode Parse(byte[] status)
        {
            if (status == null || status.Length != 64 || status[0] != 6 || status[1] != 0xb0)
                throw new InvalidDataException("Invalid wireless status.");
            // A powered base can retain the last mode after the headset disconnects.
            if (status[14] == 1 || status[14] == 2 || status[14] == 4 || status[15] == 1)
                return Mode.Disconnected;
            if (status[14] != 8 || (status[15] != 2 && status[15] != 4 && status[15] != 8))
                return Mode.Unknown;
            return status[10] <= 2 ? (Mode)status[10] : Mode.Unknown;
        }

        // The base reports levels 0..8, not a continuous charge measurement.
        private static int? Percent(byte level)
        {
            return level <= 8 ? (int?)(level * 100 / 8) : null;
        }

        internal static Result Decode(byte[] report, Outcome outcome = Outcome.Status)
        {
            Mode mode = Parse(report);
            if (!Known(mode)) return new Result(mode, outcome);
            // An empty slot and an exhausted spare can both read zero.
            return new Result(mode, outcome, Percent(report[6]), report[7] == 0 ? null : Percent(report[7]));
        }

        // The UI supplies its last observation. A button press on the headset
        // between that observation and this click takes priority.
        internal static Result Apply(IReports device, Mode previous, Mode desired)
        {
            if (!Known(previous) || !Known(desired)) throw new ArgumentOutOfRangeException();
            byte[] reply = device.Query();
            Mode current = Parse(reply);
            if (current == desired) return Decode(reply, Outcome.AlreadySet);
            if (current != previous) return Decode(reply, Outcome.Stale);

            device.Change(desired);
            // No save-to-flash command. Retry reads only, never the write.
            for (int i = 0; i < 4; i++)
            {
                Thread.Sleep(i == 0 ? 160 : 210);
                reply = device.Query();
                current = Parse(reply);
                if (current == desired) return Decode(reply, Outcome.Changed);
                if (current != previous) break;
            }
            return Decode(reply, Outcome.NotConfirmed);
        }
    }
}

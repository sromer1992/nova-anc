using System.IO;

namespace NovaANC
{
    internal static class MakeIcon
    {
        public static void Main()
        {
            using (var file = File.Create("obj/Nova.ico"))
            using (var icon = Icons.Make(Mode.Anc, 64)) icon.Save(file);
        }
    }
}

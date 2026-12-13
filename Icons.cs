using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NovaANC
{
    internal static class Icons
    {
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

        // Use both shape and colour so the tray is legible without its tooltip.
        internal static Icon Make(Mode mode, int size)
        {
            using (var bitmap = new Bitmap(size, size))
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var outline = new GraphicsPath())
            using (var fill = new SolidBrush(ColorTranslator.FromHtml(mode == Mode.Anc ? "#5BE2BE" :
                mode == Mode.Transparency ? "#82BDFF" : mode == Mode.Off ? "#DCE4EF" : "#8491A4")))
            using (var pen = new Pen(Color.FromArgb(17, 21, 29), 2.8f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(size / 32f, size / 32f);
                outline.AddArc(1, 1, 14, 14, 180, 90);
                outline.AddArc(17, 1, 14, 14, 270, 90);
                outline.AddArc(17, 17, 14, 14, 0, 90);
                outline.AddArc(1, 17, 14, 14, 90, 90);
                outline.CloseFigure();
                g.FillPath(fill, outline);
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (mode == Mode.Anc)
                {
                    int[] heights = { 3, 6, 10, 6, 3 };
                    for (int i = 0; i < 5; i++) g.DrawLine(pen, 6 + 5*i, 16 - heights[i], 6 + 5*i, 16 + heights[i]);
                }
                else if (mode == Mode.Transparency)
                {
                    g.DrawArc(pen, 6, 5, 20, 22, 130, 100);
                    g.DrawArc(pen, 6, 5, 20, 22, -50, 100);
                    g.DrawLine(pen, 16, 12, 16, 20);
                }
                else if (mode == Mode.Off)
                {
                    g.DrawArc(pen, 7, 8, 18, 18, -55, 290);
                    g.DrawLine(pen, 16, 6, 16, 15);
                }
                else
                {
                    g.DrawLine(pen, 10, 10, 22, 22);
                    g.DrawLine(pen, 10, 22, 22, 10);
                }
                IntPtr raw = bitmap.GetHicon();
                try { using (Icon temp = Icon.FromHandle(raw)) return (Icon)temp.Clone(); }
                finally { DestroyIcon(raw); }
            }
        }
    }
}

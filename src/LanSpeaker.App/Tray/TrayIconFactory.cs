using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using LanSpeaker.Core;

namespace LanSpeaker.App.Tray;

/// <summary>
/// Generates crisp status icons in memory so the tray shows Streaming / Paused / Starting / Error
/// without external binary icon assets, while properly freeing Win32 HICON handles.
/// </summary>
internal static class TrayIconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    public static Icon CreateStatusIcon(StreamingState state)
    {
        Color fillColor = state switch
        {
            StreamingState.Streaming => Color.FromArgb(34, 197, 94),  // Emerald green
            StreamingState.Starting => Color.FromArgb(245, 158, 11),  // Amber
            StreamingState.Error => Color.FromArgb(239, 68, 68),      // Red
            _ => Color.FromArgb(148, 163, 184)                        // Neutral slate gray
        };

        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // Outer circular badge
            using var bgBrush = new SolidBrush(fillColor);
            using var borderPen = new Pen(Color.FromArgb(30, 41, 59), 2f);
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
            g.DrawEllipse(borderPen, 2, 2, 28, 28);

            // Minimal white speaker glyph in the center
            using var glyphBrush = new SolidBrush(Color.White);
            PointF[] speakerCone =
            [
                new(8f, 13f),
                new(12f, 13f),
                new(17f, 8.5f),
                new(17f, 23.5f),
                new(12f, 19f),
                new(8f, 19f)
            ];
            g.FillPolygon(glyphBrush, speakerCone);

            if (state == StreamingState.Streaming)
            {
                using var wavePen = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(wavePen, 16f, 11f, 6f, 10f, -55, 110);
                g.DrawArc(wavePen, 18f, 8f, 8f, 16f, -55, 110);
            }
            else if (state == StreamingState.Error)
            {
                using var xPen = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(xPen, 20f, 12f, 25f, 20f);
                g.DrawLine(xPen, 25f, 12f, 20f, 20f);
            }
        }

        nint hIcon = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}

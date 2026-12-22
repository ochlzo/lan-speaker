using LanSpeaker.App.Tray;
using LanSpeaker.Core;

namespace LanSpeaker.App.Tests;

public class TrayIconFactoryTests
{
    [Theory]
    [InlineData(StreamingState.Streaming, 86, 246, 173)]
    [InlineData(StreamingState.Starting, 255, 190, 59)]
    [InlineData(StreamingState.Paused, 205, 216, 235)]
    [InlineData(StreamingState.Error, 255, 96, 105)]
    public void CreateStatusIcon_ShowsCorrectIndicatorAtTraySizes(StreamingState state, int r, int g, int b)
    {
        using var icon = TrayIconFactory.CreateStatusIcon(state);
        var indicator = Color.FromArgb(r, g, b);

        foreach (int size in new[] { 16, 20, 24, 28, 32 })
        {
            using var frame = new Icon(icon, size, size);
            using var bitmap = frame.ToBitmap();
            Assert.Equal(new Size(size, size), bitmap.Size);

            // The status indicator appears on the right side of the icon.
            var pixels = from x in Enumerable.Range(size * 7 / 10, size - size * 7 / 10)
                         from y in Enumerable.Range(0, size)
                         select bitmap.GetPixel(x, y);
            Assert.Contains(indicator, pixels);
        }
    }
}

#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
// Run from the repository root with dotnet run --file tools/Buddy/Buddy.cs
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

int[] sizes = [16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256];
using var master = new Bitmap("tools/Buddy/Buddy.png");
const string outputDirectory = "src/LanSpeaker.App/Assets/Buddy";
var ink = Color.Black;
var purple = Color.FromArgb(173, 99, 206);
var cream = Color.FromArgb(254, 241, 211);
var mint = Color.FromArgb(86, 246, 173);

// The executable and the Streaming state share the original artwork.
Bitmap Render(int size, string state)
{
    var b = new Bitmap(size, size);
    void Rect(int x, int y, int width, int height, Color color)
    {
        for (int j = y; j < y + height; j++)
            for (int i = x; i < x + width; i++)
                b.SetPixel(i, j, color);
    }
    int body = (int)Math.Round(size * 0.70);
    if (size >= 64)
    {
        // Sample the original at pixel centers, never a previously resized icon.
        for (int y = 0; y < size; y++)
            for (int x = 0; x < (state == "Buddy" ? size : body); x++)
                b.SetPixel(x, y, master.GetPixel((2*x+1)*150/size, (2*y+1)*150/size));
    }
    else
    {
        // Independently align the bezel, eyes and smile to full pixels at tray sizes.
        var (top, width, monitor, baseHeight, rim, screenWidth, screenHeight, eye, smile) = size switch
        {
            16 => (1, 11, 11, 5, 1,  7,  7, 1, 1),
            20 => (2, 14, 13, 5, 1,  8,  7, 1, 1),
            24 => (3, 17, 14, 6, 1, 11,  8, 1, 1),
            28 => (3, 20, 17, 6, 1, 12,  9, 1, 1),
            32 => (3, 22, 19, 7, 1, 14, 11, 1, 1),
            40 => (4, 28, 24, 9, 2, 18, 14, 2, 2),
            48 => (5, 34, 29,10, 2, 22, 16, 2, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(size))
        };
        body = width;
        void Box(int x, int y, int w, int h, int cut, Color color)
        {
            Rect(x + cut, y, w - 2*cut, h, color);
            Rect(x, y + cut, w, h - 2*cut, color);
        }
        Box(0, top, width, monitor, rim, ink);
        Box(rim, top+rim, width-2*rim, monitor-2*rim, size<=16 ? 0 : rim, purple);
        int sx = (width-screenWidth)/2, sy = top+(monitor-screenHeight)/2;
        int border = size == 40 ? 1 : rim;
        if (size > 16)
            Box(sx-border, sy-border, screenWidth+2*border, screenHeight+2*border, rim, ink);
        Box(sx, sy, screenWidth, screenHeight, size<=16 ? 0 : rim, cream);
        int eyeX = (screenWidth-eye)/3;
        int eyeY = sy + Math.Max(1,screenHeight/5);
        int eyeH = Math.Max(2,screenHeight/4);
        Rect(sx+eyeX, eyeY, eye, eyeH, ink);
        Rect(sx+screenWidth-eyeX-eye, eyeY, eye, eyeH, ink);
        int margin = size <= 20 ? 1 : (screenWidth+1)/4;
        int mouthY = sy+screenHeight-Math.Max(1,screenHeight/5)-2*smile;
        Rect(sx+margin, mouthY, smile, smile, ink);
        Rect(sx+screenWidth-margin-smile, mouthY, smile, smile, ink);
        Rect(sx+margin+smile, mouthY+smile, screenWidth-2*(margin+smile), smile, ink);

        int diskY = top+monitor-rim;
        Rect(0, diskY, width, baseHeight, ink);
        Rect(rim, diskY+rim, width-2*rim, baseHeight-2*rim, purple);
        int buttonY = diskY+(baseHeight-rim)/2;
        Rect((int)Math.Round(width*.15), buttonY, (int)Math.Round(width*.29), rim, ink);
        Rect(width-3*rim, buttonY, rim, rim, ink);
        Rect(width-5*rim, buttonY, rim, rim, ink);

        if (state == "Buddy")
        {
            // Reserve a dark gap between the two mint wavefronts.
            string[] waves = size switch
            {
                16 => ["..m..", "...m.", "m..m.", ".m.m.", ".m.m.", "m..m.", "...m.", "..m.."],
                20 => ["..m...", "...m..", "m...m.", ".m..m.", ".m..m.", ".m..m.", ".m..m.", "m...m.", "...m..", "..m..."],
                24 => ["..mm...", "...mm..", "....mm.", "m...mm.", "mm...m.", ".mm..m.", ".mm..m.", "mm...m.", "m...mm.", "....mm.", "...mm..", "..mm..."],
                _ => []
            };
            var points = new List<Point>();
            int center = (int)Math.Round(size*0.445);
            if (waves.Length > 0)
            {
                for (int j = 0; j < waves.Length; j++)
                    for (int i = 0; i < waves[j].Length; i++)
                        if (waves[j][i]=='m') points.Add(new Point(width+i, center-waves.Length/2+j));
            }
            else
            {
                // Snap the two arcs to the target grid without merging their strokes.
                int stroke = (int)Math.Round(size*.06);
                int outer = size-rim-stroke;
                int inner = outer-stroke-(size<40?2:3);
                void Wave(int right, int height, int depth)
                {
                    for (int y = 0; y < height; y++)
                    {
                        int d = Math.Min(y, height-1-y);
                        int offset = Math.Max(0, depth-(d*2+1)/3);
                        for (int dx=0; dx<stroke; dx++)
                            points.Add(new Point(right-offset+dx, center-height/2+y));
                    }
                }
                Wave(outer, (int)Math.Round(size*.42), size/11);
                Wave(inner, size/4, Math.Min(size/16, inner-body));
            }
            foreach (var p in points) Rect(p.X-rim, p.Y-rim, 2*rim+1, 2*rim+1, ink);
            foreach (var p in points) b.SetPixel(p.X, p.Y, mint);
        }
    }

    if (state != "Buddy")
    {
        var (symbol, color) = state switch
        {
            "Starting" => (new[]{"#.#.#"}, Color.FromArgb(255,190,59)),
            "Paused" => (new[]{"##.##","##.##","##.##","##.##","##.##"}, Color.FromArgb(205,216,235)),
            "Error" => (new[]{"##.##",".###.","..#..",".###.","##.##"}, Color.FromArgb(255,96,105)),
            _ => throw new ArgumentException(state)
        };
        int span = Math.Max(5, (int)Math.Round(size*.23));
        if (span%2==0) span--;
        int x0 = (size+body-span)/2;
        int y0 = (int)Math.Round(size*.445) - span/2;
        int edge = Math.Max(1, size/30);
        for (int layer=0; layer<2; layer++)
            for (int y=0; y<span; y++)
                for (int x=0; x<span; x++)
                {
                    int u = (2*x+1)*5/(2*span), v = (2*y+1)*5/(2*span);
                    if (symbol.Length==1 ? v!=2 || u%2!=0 : symbol[v][u]!='#') continue;
                    if (layer==0)
                        Rect(Math.Max(body-1,x0+x-edge), y0+y-edge,
                            Math.Min(size,x0+x+edge+1)-Math.Max(body-1,x0+x-edge),2*edge+1,ink);
                    else b.SetPixel(x0+x,y0+y,color);
                }
    }
    return b;
}
byte[] Frame(string state,int size) {
    using var b=Render(size,state);
    using var stream=new MemoryStream();
    if(size>=64) b.Save(stream,ImageFormat.Png);
    else {
        using var writer = new BinaryWriter(stream);
        // Small frames use 32-bit BGRA and a row-aligned 1-bit transparency mask.
        int stride=(size+31)/32*4;
        writer.Write(40);writer.Write(size);writer.Write(2*size);
        writer.Write((short)1);writer.Write((short)32);
        writer.Write(0);writer.Write(4*size*size);
        writer.Write(new byte[16]);
        for(int y=size-1;y>=0;y--) for(int x=0;x<size;x++) writer.Write(b.GetPixel(x,y).ToArgb());
        for(int y=size-1;y>=0;y--) {
            var mask=new byte[stride];
            for(int x=0;x<size;x++) if(b.GetPixel(x,y).A==0)mask[x/8]|=(byte)(128>>(x%8));
            writer.Write(mask);
        }
    }
    return stream.ToArray();
}
byte[] Ico(string state) {
    using var stream = new MemoryStream();
    using var w = new BinaryWriter(stream);
    w.Write((short)0);w.Write((short)1);w.Write((short)sizes.Length);
    int pos = 6+16*sizes.Length;
    var data=sizes.Select(n=>Frame(state,n)).ToArray();
    for(int index=0;index<sizes.Length;index++){
        byte n = sizes[index] == 256 ? (byte)0 : (byte)sizes[index];
        w.Write(n);w.Write(n);w.Write((short)0);w.Write((short)1);w.Write((short)32);
        w.Write(data[index].Length);w.Write(pos);
        pos+=data[index].Length;
    }
    foreach(var f in data)w.Write(f);
    return stream.ToArray();
}

[DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
static extern IntPtr LoadImageW(IntPtr instance,string name,uint type,int width,int height,uint flags);
[DllImport("user32.dll")]
static extern bool DestroyIcon(IntPtr handle);


int count = 0;
foreach (string state in new[] {"Buddy", "Starting", "Paused", "Error"})
{
    string file = Path.GetFullPath(Path.Combine(outputDirectory, state + ".ico"));
    File.WriteAllBytes(file, Ico(state));
    foreach (int size in sizes)
    {
        var handle = LoadImageW(IntPtr.Zero, file, 1, size, size, 0x10);
        if (handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            using var icon = Icon.FromHandle(handle);
            using var actual = icon.ToBitmap();
            using var expected = Render(size, state);
            if (actual.Size != expected.Size) throw new InvalidDataException(file);
            for (int y=0; y<size; y++)
                for (int x=0; x<size; x++)
                {
                    var a=actual.GetPixel(x,y);
                    var b=expected.GetPixel(x,y);
                    if (a.A!=b.A || a.A>0 && a.ToArgb()!=b.ToArgb())
                        throw new InvalidDataException($"{file} at {size} px, ({x},{y})");
                }
            count++;
        }
        finally { DestroyIcon(handle); }
    }
}
Console.WriteLine($"Verified {count} Windows icon frames.");

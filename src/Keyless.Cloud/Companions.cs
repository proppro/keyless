using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Keyless.App;

internal static partial class Companions
{
    public static readonly string[] Names = ["耳机团子","云朵","薄荷","柠檬","桃心","芋圆","奶包","小麦"];
    // The saved profile uses these indices. Append new stickers without reordering the original eight.
    public static readonly string[] Accessories =
    [
        "无","贝雷帽","小黄帽","樱花","皇冠","围巾","趴趴猫","小胡子","铅笔","小黄鸭","小辣椒","小芽","蝴蝶结","草莓",
        "竹蜻蜓","安全帽","蓝莓耳麦","贴贴小狗","圣诞帽","奶糖兔","焦糖布丁","抹茶蛙","小企鹅","流星","蜜橘","小蜜蜂","泡泡鱼","小恐龙"
    ];
    private static readonly DrawingBrush?[] Stickers = new DrawingBrush[Accessories.Length];
    private static readonly Lazy<DrawingBrush> SeatedDog = new(() => MakeSticker(17, true));
    // Pins only the eight base tiles. A preview may keep its own outfit alive, but browsing
    // 8 × 27 combinations must not pin a 320 × 320 render target for each one.
    private static readonly WeakReference<ImageBrush>?[,] Cache = new WeakReference<ImageBrush>[Names.Length, Accessories.Length];
    private static readonly BitmapImage Sheet = new(new Uri("pack://application:,,,/Keyless;component/Companions.jpg"));

    public static ImageBrush Art(int character, int wear)
    {
        int index = Math.Clamp(character - 1, 0, 7);
        if (wear < 0 || wear >= Accessories.Length) wear = 0;
        if (Cache[index, wear] is { } cached && cached.TryGetTarget(out var hit)) return hit;
        var brush = Render(index, wear);
        Cache[index, wear] = new(brush);
        return brush;
    }

    // The supplied sheet has eight 320px tiles. Key out only the neutral paper and corner indices.
    private static readonly BitmapSource?[] Tiles = new BitmapSource[Names.Length];

    private static BitmapSource ExtractTile(int index)
    {
        var tile = new CroppedBitmap(Sheet, new Int32Rect(index % 4 * 320, index / 4 * 320, 320, 320));
        var source = new FormatConvertedBitmap(tile, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[320 * 320 * 4];
        source.CopyPixels(pixels, 1280, 0);
        // The pale felt needs a gentler threshold than the saturated characters.
        int paper = index is 0 or 6 ? 7 : 12;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int x = i / 4 % 320, y = i / 1280;
            int distance = Math.Max(Math.Abs(pixels[i] - 242), Math.Max(Math.Abs(pixels[i+1] - 240), Math.Abs(pixels[i+2] - 240)));
            pixels[i+3] = x < 49 && y < 55 ? (byte)0 : (byte)Math.Clamp((distance - paper) * 15, 0, 255);
        }
        if (index is 0 or 6) SealHighlights(pixels);
        var bitmap = BitmapSource.Create(320,320,96,96,PixelFormats.Bgra32,null,pixels,1280);
        bitmap.Freeze();
        return bitmap;
    }

    // Pale highlights can be the same colour as the paper. Only the area
    // connected to the outside of the silhouette should show through.
    private static void SealHighlights(byte[] pixels)
    {
        const int size = 320;
        var exterior = new bool[size * size];
        var pending = new Queue<int>();
        void Visit(int i)
        {
            if (exterior[i] || pixels[4 * i + 3] >= 238) return;
            exterior[i] = true;
            pending.Enqueue(i);
        }

        Visit(0);
        while (pending.TryDequeue(out var i))
        {
            if (i % size > 0) Visit(i - 1);
            if (i % size < size - 1) Visit(i + 1);
            if (i >= size) Visit(i - size);
            if (i + size < exterior.Length) Visit(i + size);
        }
        for (int i = 0; i < exterior.Length; i++)
            if (!exterior[i]) pixels[4 * i + 3] = 255;
    }

    private static ImageBrush Render(int index, int wear)
    {
        var bitmap = Tiles[index] ??= ExtractTile(index);
        if (wear == 0)
        {
            var plain = new ImageBrush(bitmap) { Stretch = Stretch.Uniform };
            plain.Freeze();
            return plain;
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(bitmap,new Rect(0,0,320,320));
            Dress(dc, index, wear);
        }
        var rendered = new RenderTargetBitmap(320,320,96,96,PixelFormats.Pbgra32);
        rendered.Render(visual);
        var brush = new ImageBrush(rendered) { Stretch = Stretch.Uniform };
        brush.Freeze();
        return brush;
    }
    internal static DrawingBrush Sticker(int wear) => Stickers[wear] ??= MakeSticker(wear);

    private static DrawingBrush MakeSticker(int wear, bool seated = false)
    {
        var ink = new DrawingGroup();
        using (var dc = ink.Open())
        {
            if (wear == 0)
            {
                var pen = new Pen(Brushes.Gray, 2);
                dc.DrawEllipse(null, pen, new Point(16, 16), 14, 14);
                dc.DrawLine(pen, new Point(6, 26), new Point(26, 6));
            }
            else DrawSticker(dc, wear, seated);
        }
        var art = new DrawingGroup();
        using (var dc = art.Open())
        {
            if (wear != 0) CutEdge(dc, ink, wear == 7 ? 3 : 6);
            dc.DrawDrawing(ink);
        }
        var brush = new DrawingBrush(art) { Stretch = Stretch.Uniform };
        brush.Freeze();
        return brush;
    }

    // Trace the actual silhouette, including whiskers, stems and translated paws.
    private static void CutEdge(DrawingContext dc, Drawing drawing, double width)
    {
        if (drawing is DrawingGroup group)
        {
            dc.PushTransform(group.Transform);
            foreach (var part in group.Children) CutEdge(dc, part, width);
            dc.Pop();
        }
        else if (drawing is GeometryDrawing shape)
        {
            var edge = new Pen(Brushes.White, width * 2 + (shape.Pen?.Thickness ?? 0))
            {
                LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
            };
            dc.DrawGeometry(shape.Brush == null ? null : Brushes.White, edge, shape.Geometry);
        }
    }
}

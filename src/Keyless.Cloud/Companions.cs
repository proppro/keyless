using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Keyless.App;

internal static class Companions
{
    public static readonly string[] Names = ["耳机团子","云朵","薄荷","柠檬","桃心","芋圆","奶包","小麦"];
    public static readonly string[] Accessories = ["无","贝雷帽","小黄帽","花朵","皇冠","围巾"];
    private static readonly ImageBrush?[,] Cache = new ImageBrush[8,6];
    private static readonly BitmapImage Sheet = new(new Uri("pack://application:,,,/Keyless;component/Companions.jpg"));

    public static ImageBrush Art(int character, int wear)
    {
        int index = Math.Clamp(character - 1, 0, 7);
        if (wear is < 0 or > 5) wear = 0;
        return Cache[index,wear] ??= Render(index, wear);
    }

    // The supplied sheet has eight 320px tiles. Key out only the neutral paper and corner indices.
    private static ImageBrush Render(int index, int wear)
    {
        var tile = new CroppedBitmap(Sheet, new Int32Rect(index % 4 * 320, index / 4 * 320, 320, 320));
        var source = new FormatConvertedBitmap(tile, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[320 * 320 * 4];
        source.CopyPixels(pixels, 1280, 0);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int x = i / 4 % 320, y = i / 1280;
            int distance = Math.Max(Math.Abs(pixels[i] - 242), Math.Max(Math.Abs(pixels[i+1] - 240), Math.Abs(pixels[i+2] - 240)));
            pixels[i+3] = x < 49 && y < 55 ? (byte)0 : (byte)Math.Clamp((distance - 6) * 18, 0, 255);
        }
        var bitmap = BitmapSource.Create(320,320,96,96,PixelFormats.Bgra32,null,pixels,1280);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(bitmap,new Rect(0,0,320,320));
            int y = new[] { 69,80,55,48,72,52,51,54 }[index];
            DrawAccessory(dc, wear, y);
        }
        var rendered = new RenderTargetBitmap(320,320,96,96,PixelFormats.Pbgra32);
        rendered.Render(visual);
        var brush = new ImageBrush(rendered) { Stretch = Stretch.Uniform };
        brush.Freeze();
        return brush;
    }
    internal static DrawingBrush Sticker(int wear)
    {
        var art = new DrawingGroup();
        using (var dc = art.Open())
        {
            if (wear == 0)
            {
                var pen = new Pen(Brushes.Gray, 2);
                dc.DrawEllipse(null, pen, new Point(16, 16), 14, 14);
                dc.DrawLine(pen, new Point(6, 26), new Point(26, 6));
            }
            else DrawAccessory(dc, wear, 0);
        }
        var brush = new DrawingBrush(art) { Stretch = Stretch.Uniform };
        brush.Freeze();
        return brush;
    }

    private static void DrawAccessory(DrawingContext dc, int wear, int y)
    {
        void Piece(string path, string color) => dc.DrawGeometry(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),null,Geometry.Parse(path));
        if (wear == 5) y = 0;
        dc.PushTransform(new TranslateTransform(wear == 5 ? 0 : 160,y));
        dc.PushTransform(new RotateTransform(wear == 5 ? 0 : -11));
        switch (wear)
        {
            case 1:
                Piece("M-68,12 Q-72,-32 0,-34 Q75,-36 77,2 Q74,27 -61,25Z","#9D402D");
                Piece("M-69,11 Q-75,-29 0,-34 Q63,-32 75,-4 Q46,12 -69,11Z","#DB714C");
                Piece("M-10,-32 q-8,-22 7,-18 l4,17Z","#803822");
                break;
            case 2:
                Piece("M-56,9 Q-52,-49 0,-46 Q54,-44 56,9Z","#F3B93D");
                Piece("M-82,10 Q-82,-4 0,-1 Q84,-4 82,10 Q81,24 0,21 Q-81,24 -82,10Z","#FFCF59");
                Piece("M-52,-7 Q0,-2 52,-7 L54,1 Q0,6 -54,1Z","#A46D38");
                break;
            case 3:
                dc.PushTransform(new TranslateTransform(64,28));
                for (int a=0;a<6;a++)
                {
                    dc.PushTransform(new RotateTransform(a*60));
                    dc.DrawEllipse(Brushes.FloralWhite,new Pen(Brushes.Tan, 1.5),new Point(0,21),12,19);
                    dc.Pop();
                }
                dc.DrawEllipse(Brushes.Goldenrod,null,new Point(),15,15);
                dc.Pop();
                break;
            case 4:
                Piece("M-58,-36 L-22,-12 0,-54 22,-12 58,-36 45,13 -45,13Z","#F7BF41");
                Piece("M-46,6 H46 L45,17 H-45Z","#C38620");
                dc.DrawEllipse(Brushes.IndianRed,null,new Point(0,-7),9,11);
                break;
            case 5:
                Piece("M74,211 Q140,244 246,208 L244,230 Q140,272 74,234Z","#418578");
                Piece("M195,227 L223,218 246,271 215,277Z","#579F8C");
                break;
        }
        dc.Pop(); dc.Pop();
    }
}

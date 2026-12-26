using System.Windows;
using System.Windows.Media;

namespace Keyless.App;

internal static partial class Companions
{
    // Landmarks in each 320 x 320 tile. Keep the headset, glasses, bow and microphone unobstructed.
    private readonly record struct Fit(double X, double Y, double Scale, double Tilt);
    private sealed record Landmarks(Fit Head, Fit Flower, Fit Neck, Fit Mouth);
    private static readonly Landmarks[] Faces =
    [
        new(new(160, 75, .94, -5), new(230, 96, .87,  8), new(160, 216, .87,  1), new(162, 189, .84, 0)),
        new(new(157, 81, .94, -8), new(224,104, .92, 12), new(160, 209, .92, -2), new(160, 188, .82, 0)),
        new(new(153, 67, 1,   -9), new(246, 77, 1,   14), new(160, 222, 1,    0), new(161, 181, 1,   0)),
        new(new(160, 64, .88,  4), new(221, 86, .84,  8), new(160, 235, .92,  0), new(160, 199, .84, 0)),
        new(new(137, 76, .90,-12), new(230, 78, .92,  5), new(160, 220, .81,  0), new(161, 177, .86, 0)),
        new(new(155, 63, .96, -6), new(240, 83, .99, 15), new(160, 218, 1,    1), new(159, 180, .94, 0)),
        new(new(154, 65, .96, -6), new(239, 83, .94, 12), new(160, 213, .90,  0), new(161, 176, .81, 0)),
        new(new(155, 63, .96, -5), new( 81, 85, .95,-14), new(140, 224, .79, -7), new(157, 171, .79,-3))
    ];

    // Keep the puppy and penguin beside the cheek. Mirror the pose on the mic side.
    private static readonly Fit[] Sidekick =
    [
        new(245,220,.89,0), new(247,213,.94,0), new(253,227,1,0), new(255,245,.92,0),
        new(242,217,.87,0), new(249,222,.97,0), new(254,225,.89,0), new(62,229,.98,0)
    ];

    private static readonly Fit[] Ears =
    [
        new(265,160,.98,0), new(261,161,.92,5), new(273,147,1,3), new(270,161,.82,-8),
        new(266,148,.84,-5), new(270,147,.98,0), new(268,140,.91,7), new(49,137,.90,7)
    ];

    private static void Dress(DrawingContext dc, int index, int wear)
    {
        var face = Faces[index];
        var fit = wear switch
        {
            3 or 10 or 12 or 13 or 23 or 25 or 26 => face.Flower,
            8 => face.Flower with { Tilt = index == 7 ? -76 : 0 },
            5 => face.Neck,
            7 => face.Mouth,
            9 or 11 or 14 or 19 or 20 or 21 or 24 or 27 => Perch(index, wear),
            15 => face.Head with { Y = face.Head.Y + 16, Tilt = face.Head.Tilt * .45 + 12 },
            18 => face.Head with { Y = face.Head.Y + 14, Tilt = face.Head.Tilt + 11 },
            16 => Ears[index],
            17 or 22 => Sidekick[index],
            _ => face.Head
        };
        // Keep the microphone in front of the outfit and tie the scarf on the free side.
        bool behindMic = index == 7 && wear is 5 or 7;
        if (behindMic)
            dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(new Rect(0, 0, 320, 320)), new EllipseGeometry(new Point(215, 196), 29, 29)));
        dc.PushTransform(new TranslateTransform(fit.X, fit.Y));
        dc.PushTransform(new RotateTransform(fit.Tilt));
        bool mirror = index == 7 && wear is 5 or 16 or 17 or 22 or 23 or 25 or 26;
        dc.PushTransform(new ScaleTransform(mirror ? -fit.Scale : fit.Scale, fit.Scale));
        // Feather the contact edge into the felt. The standalone swatch has no contact shadow.
        (double x, double y, double width, double height) = wear switch
        {
            3 or 8 or 10 or 12 or 13 or 23 or 25 or 26 => (0, 5, 43, 39), 5 => (0, 26, 105, 22), 7 => (0, 13, 56, 16),
            9 or 19 or 20 or 21 or 24 or 27 => (0, 19, 58, 16), 11 or 14 => (0, 13, 29, 9),
            16 => (0, 4, 29, 36), 17 or 22 => (-19, 17, 39, 56),
            6 => (0, 5, 82, 19), _ => (0, 8, 76, 18)
        };
        dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(105,49,31,25), Colors.Transparent),
            null, new Point(x,y), width, height);
        var sticker = (wear == 17 ? SeatedDog.Value : Sticker(wear)).Drawing!;
        dc.DrawDrawing(sticker);
        dc.Pop(); dc.Pop(); dc.Pop();
        if (behindMic) dc.Pop();
    }

    private static Fit Perch(int index, int wear)
    {
        // Sit on the headphone band, cloud tuft, lemon tip or heart lobe.
        var head = Faces[index].Head;
        double x = index switch { 3 => 168, 4 => 115, 7 => 142, _ => head.X };
        double y = index switch { 0 => 74, 1 => 83, 3 => 63, 4 => 73, _ => 71 };
        if (wear is 19 or 24) y += 9;
        return new Fit(x, y, head.Scale * (wear == 11 ? .92 : 1), head.Tilt * .52);
    }

    private static void DrawSticker(DrawingContext dc, int wear, bool seated)
    {
        static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        static Brush Ink(string hex) => new SolidColorBrush(C(hex));
        static Brush Shade(string top, string bottom) => new LinearGradientBrush(C(top), C(bottom), 80);
        static Pen Line(string color, double width) => new(Ink(color), width)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };
        const string outline = "#31252F";
        void Shape(string path, Brush fill, double edge = 4.2) =>
            dc.DrawGeometry(fill, edge == 0 ? null : Line(outline, edge), Geometry.Parse(path));
        void Stroke(string path, string color = outline, double width = 3) =>
            dc.DrawGeometry(null, Line(color, width), Geometry.Parse(path));
        void Dot(double x, double y, double r, string color) => dc.DrawEllipse(Ink(color), null, new Point(x,y), r,r);
        void Smile(double x, double y, double scale = 1)
        {
            dc.PushTransform(new TranslateTransform(x,y));
            dc.PushTransform(new ScaleTransform(scale,scale));
            Dot(-13,0,3.7,outline); Dot(13,0,3.7,outline);
            Dot(-20,6,4,"#FF9B9F"); Dot(20,6,4,"#FF9B9F");
            Stroke("M-4,4 Q0,10 4,4",outline,2.8);
            dc.Pop(); dc.Pop();
        }
        switch (wear)
        {
            case 1: // Soft beret with a stitched band and enamel pin
                Shape("M-56,-4 Q-58,14 -52,15 Q4,4 54,15 L59,-7 Z", Shade("#CB5146","#8C302F"));
                Stroke("M-4,-32 Q-9,-41 0,-49", outline, 10);
                Stroke("M-4,-32 Q-9,-41 0,-49", "#BC5541", 4);
                Shape("M-71,3 C-87,-21 -37,-43 0,-39 C48,-39 84,-9 69,4 Q61,13 35,6 Q-1,-1 -43,7 Q-65,12 -71,3Z",Shade("#FF9875","#CE413C"));
                Stroke("M-55,-14 Q-38,-29 -11,-30","#FFBA96",4);
                Stroke("M13,-34 Q47,-21 50,4","#AF3C39",2);
                Shape("M42,-24 l3,7 8,1 -6,5 1,8 -6,-4 -7,4 2,-8 -6,-5 8,-1 Z",Ink("#FFE399"),1.9);
                Smile(-10,-17,.78);
                break;
            case 2: // Honey bucket hat
                Shape("M-54,-3 L-44,-39 Q-36,-55 0,-54 Q38,-54 44,-40 L55,-3Z",Shade("#FFF2A3","#EDAE36"));
                Stroke("M-45,-35 Q0,-43 45,-35","#C58B3A",2);
                Shape("M-49,-21 Q0,-30 49,-21 L54,-5 H-54Z", Ink("#59877E"));
                Shape("M-77,6 Q-73,-2 -51,-10 Q0,-21 51,-10 Q86,3 77,11 Q68,18 45,11 Q0,3 -45,11 Q-82,21 -77,6Z",Shade("#FFE999","#F5BB46"));
                Stroke("M-63,7 Q0,-8 63,7","#C18136",2);
                Dot(29,-17,6,"#FFF6DF"); Dot(29,-17,3,"#EFA332");
                break;
            case 3:
                Stroke("M2,13 Q15,28 8,45",outline, 5);
                Shape("M-2,-27 C-16,-60 -49,-36 -27,-13 C-61,-17 -48,24 -22,12 C-36,42 6,50 4,19 C27,48 53,15 26,1 C58,-14 26,-49 9,-23 Q3,-13 -2,-27Z",Shade("#FFD2E5","#FF9EBF"),4.8);
                Dot(-11,1,4,"#FA7795"); Dot(12,1,4,"#FA7795");
                Dot(-7,-4,2.5,outline); Dot(7,-4,2.5,outline);
                Stroke("M-3,1 Q0,5 3,1",outline,2.2);
                Stroke("M-28,-29 Q-26,-35 -18,-33","#FFF5F8",4);
                break;
            case 4:
                Shape("M-51,5 L-63,-36 Q-35,-16 -25,-15 L0,-52 L25,-15 Q40,-21 63,-36 L51,5Z",Shade("#BADFFF","#5C81D8"));
                Shape("M-52,0 Q0,-10 52,0 L51,14 Q0,6 -51,14Z",Shade("#FFF0AF","#F4B958"));
                foreach (var point in new[] {new Point(-63,-36),new Point(0,-52),new Point(63,-36)})
                    dc.DrawEllipse(Ink("#FFDD8E"),Line(outline,3),point,6,6);
                Shape("M0,-26 C-10,-38 -18,-21 0,-13 C18,-21 10,-38 0,-26Z", Ink("#FFA8BA"),2);
                Stroke("M-41,6 L-13,4","#FFF4CD",3);
                break;
            case 5:
                Shape("M-98,-18 Q0,10 98,-18 Q103,-2 95,15 Q0,49 -95,15 Q-104,-1 -98,-18Z",Shade("#90C5E7","#4975B2"));
                Stroke("M-93,3 Q0,32 93,3","#FFF3D8",7);
                foreach (var x in new[]{-71,-43,-15,13,41,69})
                    Stroke($"M{x},0 l-3,15","#436799",2);
                Shape("M39,11 Q52,30 23,54 L51,65 Q87,39 67,9Z",Shade("#96CBEB","#416CA7"));
                Stroke("M38,43 L60,52","#FFF3D8",7);
                dc.DrawEllipse(Shade("#B1D9F5","#5F92CC"),Line(outline,3),new Point(51,9),20,17);
                break;
            case 6: // Cat curled around the top edge, paws in front
                var fur = Shade("#FFFEF4","#F8E7D9");
                Shape("M-46,-10 C-32,-51 16,-58 47,-42 C77,-27 79,8 55,14 Q42,14 33,3 Q0,-8 -46,6Z",fur,3.6);
                Shape("M14,-46 Q19,-27 39,-34 Q50,-28 55,-35 Q34,-50 14,-46Z",Ink("#E9A36D"),0);
                Shape("M61,-14 Q71,24 41,4 C26,-8 18,9 30,16 Q67,37 74,4 Q77,-9 67,-23",fur,3.4);
                Shape("M-69,-34 L-66,-57 Q-54,-53 -46,-43 Q-34,-48 -23,-43 L-6,-56 -4,-29 C15,11 -68,17 -74,-9 Q-77,-20 -69,-34Z",fur,3.8);
                Shape("M-64,-48 L-56,-39 -65,-36Z M-12,-46 L-11,-37 -19,-40Z",Ink("#F0AD98"),0);
                Dot(-61,-12,4,"#F6B9AB"); Dot(-18,-12,4,"#F6B9AB");
                Stroke("M-61,-22 Q-55,-15 -49,-22 M-29,-22 Q-23,-15 -17,-22");
                Stroke("M-45,-12 Q-41,-8 -39,-14 Q-37,-8 -33,-12",outline,2);
                Dot(-39,-16,2.7,outline);
                Stroke("M-69,-16 L-82,-20 M-69,-12 L-81,-10",outline,2.5);
                foreach(var x in new[]{-57,7})
                {
                    dc.PushTransform(new TranslateTransform(x,0));
                    Shape("M-10,-1 C-16,25 9,26 10,0 Q10,-7 2,-8 Q-7,-9 -10,-1",fur,3);
                    Stroke("M-4,11 V16 M1,11 V16","#9F8176",1.6);
                    dc.Pop();
                }
                break;
            case 7:
                Shape("M0,-5 C20,-29 33,22 55,-5 C56,20 22,32 0,12 C-22,32 -56,20 -55,-5 C-33,22 -20,-29 0,-5Z",Shade("#BF8665","#80513C"),3.6);
                Stroke("M-11,-3 Q-19,-3 -27,5 M11,-3 Q19,-3 27,5","#E2B399",2.5);
                break;
            case 8:
                Shape("M-40,-39 L-11,-31 37,15 Q43,24 34,33 Q24,43 15,36 L-32,-11Z",Ink("#FFE1B3"));
                Shape("M-32,-11 L-11,-31 31,10 11,31Z",Shade("#FF9877","#EC574D"));
                Stroke("M-21,-20 L19,21",outline,3);
                Shape("M11,31 L31,10 Q50,20 35,35 Q22,48 11,31Z",Ink("#FCB4C1"));
                Shape("M-40,-39 L-28,-35 -36,-27Z",Ink(outline),2);
                Stroke("M-24,-12 L3,15","#FFD692",3);
                Dot(27,29,3.5,outline);
                break;
            case 9: // A little bath duck, with a curled tail and a tucked wing.
                Shape("M-35,-34 Q-64,-37 -59,-27 Q-55,-19 -33,-21Z",Ink("#FF8739"));
                Shape("M-32,-13 C-56,-33 -36,-63 -12,-57 C6,-54 10,-32 -2,-20 Q22,-26 33,-6 C42,-28 58,-18 51,2 C45,28 17,31 -10,28 C-49,24 -54,1 -32,-13Z",Shade("#FFDB57","#FFB321"),5);
                Dot(-30,-37,4,outline); Dot(-20,-27,5.2,"#FF9464");
                Stroke("M-26,-49 Q-20,-53 -14,-51","#FFFADE",4);
                Shape("M-11,0 Q-2,-8 16,-1 Q25,0 29,-4 Q27,13 7,14 Q-7,14 -11,5",Ink("#FFE272"),3);
                break;
            case 10:
                Shape("M-38,29 C-2,25 -19,-11 1,-23 C20,-35 42,-18 31,6 Q14,42 -38,35 Q-46,32 -38,29Z",Shade("#FF9574","#EB4C4D"));
                Shape("M-1,-20 Q0,-32 15,-30 Q22,-46 35,-42 Q42,-36 34,-34 Q28,-34 24,-26 Q38,-22 34,-8 L24,-14 Q20,-6 13,-8 L10,-18Z",Ink("#92D67F"),3.8);
                Dot(3,0,3,outline); Dot(20,4,3,outline);
                Stroke("M7,6 Q9,12 14,8",outline,2.5);
                Stroke("M-5,7 Q-7,15 -12,19","#FFD2A4",4);
                break;
            case 11:
                Stroke("M0,12 Q1,-7 -7,-23",outline,12);
                Stroke("M0,12 Q1,-7 -7,-23","#78BE71",5);
                Shape("M-5,-16 Q-53,-8 -54,-49 Q-9,-59 -5,-16Z",Shade("#D3F38A","#8AD57D"));
                Shape("M-5,-16 C-4,-46 20,-65 54,-52 Q48,-9 -5,-16Z",Shade("#C2F38D","#76D2A3"));
                Stroke("M-5,-16 L-26,-33 M-5,-16 L24,-36",outline,3);
                Stroke("M24,-47 L35,-48","#F5FFD9",4);
                break;
            case 12:
                Shape("M-8,4 Q-12,18 -31,29 L-15,30 -9,39 Q3,19 4,4 M4,7 Q8,25 25,34 L28,23 40,21 Q24,16 13,1",Ink("#F98EAC"));
                Shape("M0,-6 C-22,-30 -48,-37 -48,-6 C-50,18 -34,22 0,6 C35,25 50,17 47,-10 C44,-39 21,-28 0,-6Z",Shade("#FFCAD9","#FF87A2"));
                Stroke("M-6,0 L-20,-6 M6,0 L22,-6",outline,3);
                dc.DrawEllipse(Ink("#FFE09B"),Line(outline,4),new Point(0,0),10,11);
                Stroke("M-39,-12 Q-39,-20 -32,-19","#FFF7F1",4);
                break;
            case 13:
                Shape("M-3,39 C-21,30 -48,-5 -29,-24 Q-19,-36 0,-26 C34,-42 49,-12 26,19 Q7,45 -3,39Z",Shade("#FF9E94","#FF535C"));
                Shape("M0,-22 Q-19,-39 -24,-24 L-13,-20 -20,-11 Q-9,-9 -2,-15 Q6,-3 14,-8 L11,-17 27,-20 Q20,-32 5,-26 L10,-39 0,-41Z",Ink("#8BD08D"),3.6);
                Dot(-14,3,3.4,outline); Dot(14,3,3.4,outline);
                Stroke("M-4,7 Q0,12 4,7",outline,2.6);
                Stroke("M-24,-6 l2,-3 M-9,19 l1,3 M8,19 l-1,3 M24,-6 l-1,-2","#FFE8B5",3.4);
                break;
            case 14:
                Stroke("M0,10 V-35",outline,13);
                Stroke("M0,10 V-35","#FFD66D",6);
                Shape("M0,-32 C-19,-54 -63,-54 -57,-37 Q-54,-24 0,-32Z",Ink("#FF9FAF"));
                Shape("M0,-32 C19,-54 63,-54 57,-37 Q54,-24 0,-32Z",Ink("#85DCF4"));
                dc.DrawEllipse(Ink("#FFDF79"),Line(outline,4),new Point(0,-34),11,11);
                Stroke("M-46,-40 L-38,-40 M41,-40 L48,-40","#FFFDF3",3);
                break;
            case 15:
                Shape("M-77,7 L-77,-7 L-53,-19 C-46,-80 55,-87 67,-12 L68,9 Q-7,-1 -77,7Z",
                    Shade("#FFDD50","#FFAD0F"),5.5);
                Shape("M-9,-66 Q0,-73 16,-66 L14,-23 L-8,-23Z",Ink("#FFBF20"),4.8);
                Stroke("M-26,-51 L-28,-30 M34,-51 L36,-30 M-37,-10 Q-9,-16 28,-11",outline,4);
                Stroke("M-43,-28 Q-41,-37 -36,-40","#FFF5AF",5);
                Shape("M44,-15 C35,-24 30,-10 44,-5 C58,-10 53,-24 44,-15Z",Ink("#FF8167"),2.3);
                break;
            case 16:
                Stroke("M-49,-33 C-48,-64 -4,-58 0,-21 L0,9 Q-4,45 -52,44",outline,11);
                Stroke("M-49,-33 C-48,-64 -4,-58 0,-21 L0,9 Q-4,45 -52,44","#B4CFF4",4);
                dc.DrawEllipse(Ink("#6192D5"),Line(outline,4),new Point(-52,44),10,8);
                dc.DrawEllipse(Shade("#90D8FF","#4876D0"),Line(outline,5),new Point(0,0),23,29);
                Shape("M-4,10 V-10 L10,-14 V-6 L2,-4 V10Z",Ink("#FFF8EB"),2);
                Dot(-7,9,5.4,"#FFF8EB");
                break;
            case 17:
                if (seated)
                {
                    Stroke("M22,42 Q52,43 44,16",outline,6);
                    Shape("M-16,-10 Q-19,11 -31,37 Q-34,53 -18,47 Q-7,55 2,48 L26,48 C43,42 35,16 13,-12Z",Ink("#FFFDF7"),5);
                    Stroke("M-17,46 L-9,30 M0,47 Q-3,35 14,33",outline,4);
                    Shape("M-18,-5 Q-4,3 17,-8 L8,13Z",Ink("#FF887C"),3);
                }
                else dc.PushTransform(new TranslateTransform(0,24));
                Shape("M-20,-47 Q-4,-67 17,-50 C41,-34 26,-10 11,-7 C-6,-1 -44,0 -46,-19 Q-48,-30 -29,-34Z",Ink("#FFFDF8"),5);
                Shape("M14,-51 C33,-56 51,-6 24,-8 Q13,-9 16,-26Z",Ink(outline),3);
                Dot(-41,-24,5.3,outline); Dot(-14,-39,3.2,outline); Dot(-1,-39,3.2,outline);
                Dot(3,-28,4.2,"#FFAEA5");
                Stroke("M-31,-15 Q-25,-11 -21,-16",outline,2.8);
                if (!seated) dc.Pop();
                break;
            case 18:
                Shape("M-60,-6 C-17,-81 37,-91 77,-24 L58,-18 L38,-31 L51,-3Z",Shade("#FF827E","#DD334D"),5);
                Stroke("M-29,-38 Q-14,-53 0,-54","#FFBAA3",5);
                Shape("M-58,-13 Q-5,-28 51,-14 C68,-13 66,14 51,13 Q-4,1 -57,14 C-76,16 -80,-10 -58,-13Z",Ink("#FFFDF5"));
                dc.DrawEllipse(Ink("#FFFDF5"),Line(outline,4),new Point(75,-18),14,14);
                break;
            case 19:
                Shape("M-32,-22 C-57,-75 -24,-82 -13,-31 L-4,-31 C-3,-79 32,-84 16,-27 C59,-4 28,20 -6,17 C-44,18 -54,-5 -32,-22Z",Ink("#FFFAF2"),4.5);
                Stroke("M-32,-53 L-25,-35 M10,-54 L6,-35","#FFABC2",6);
                Smile(-6,-8,1.1);
                foreach (int x in new[]{-29,16})
                    dc.DrawEllipse(Ink("#FFFAF2"),Line(outline,3.5),new Point(x,13),10,9);
                break;
            case 20:
                Shape("M-48,0 L-35,-40 C-33,-54 32,-54 35,-40 L47,0 Q51,20 0,20 Q-51,20 -48,0Z",Shade("#FFF099","#FFBF60"),4.8);
                Shape("M-38,-30 Q-38,-49 0,-49 Q35,-49 38,-30 Q35,-20 22,-24 Q16,-11 5,-23 Q-14,-30 -25,-18 Q-39,-17 -38,-30Z",Ink("#BB6642"),3.6);
                Stroke("M-23,-38 L-12,-40","#FFBA77",4);
                Smile(0,-6,1.15);
                break;
            case 21:
                Shape("M-44,-22 C-51,-53 -16,-62 -10,-39 L10,-39 C20,-63 53,-48 44,-22 C76,31 -77,31 -44,-22Z",Shade("#C0ED90","#74D9A5"),4.6);
                foreach (int x in new[]{-28,28})
                {
                    dc.DrawEllipse(Brushes.White,Line(outline,3),new Point(x,-33),11,12);
                    Dot(x,-32,5,outline); Dot(x,-9,5.5,"#FFA6A5");
                    dc.DrawEllipse(Ink("#A0E39A"),Line(outline,3),new Point(x,12),11,7);
                }
                Stroke("M-12,-10 Q0,2 12,-10",outline,3.5);
                break;
            case 22:
                Shape("M-33,31 C-47,4 -40,-51 0,-51 C38,-51 42,0 34,31 Q4,58 -33,31Z",Ink("#485777"),5);
                Shape("M-25,24 Q-41,-38 0,-24 Q39,-39 28,24 Q0,56 -25,24Z",Ink("#FCFAF4"),0);
                Dot(-14,-12,3.6,outline); Dot(14,-12,3.6,outline);
                Dot(-21,-5,4,"#FFABB6"); Dot(21,-5,4,"#FFABB6");
                Shape("M-7,-5 Q0,-11 7,-5 L0,1Z",Ink("#FFBB52"),2.2);
                Shape("M-34,1 Q0,12 34,1 L32,12 L20,15 L26,27 L14,31 L9,17 Q-37,20 -34,1Z",Ink("#FA7473"),3.2);
                foreach (int x in new[]{-17,17})
                    dc.DrawEllipse(Ink("#FFCB70"),Line(outline,3.5),new Point(x,38),12,7);
                break;
            case 23:
                Stroke("M-11,6 Q8,-17 41,-28",outline,18);
                Stroke("M-11,6 Q8,-17 41,-28","#FF98B2",10);
                Stroke("M-11,13 Q12,-5 40,-10",outline,16);
                Stroke("M-11,13 Q12,-5 40,-10","#91D9FC",9);
                Shape("M-27,-12 Q-13,-50 -3,-15 Q35,-17 6,7 Q19,42 -14,23 Q-47,42 -36,7 Q-63,-16 -27,-12Z",Shade("#FFF68F","#FFBE45"));
                Smile(-15,3,.72);
                break;
            case 24:
                Shape("M-40,-10 C-40,-54 39,-52 39,-10 C39,32 -40,32 -40,-10Z",Shade("#FFD358","#FF8A37"),4.8);
                Shape("M-6,-43 Q1,-74 34,-62 Q26,-34 -6,-43Z",Ink("#83D18C"));
                Stroke("M-6,-43 L-13,-54",outline,5);
                Stroke("M-23,-24 Q-21,-28 -16,-29","#FFF3A7",4);
                Smile(0,-9,1.1);
                break;
            case 25:
                Shape("M-7,-9 C-17,-50 16,-49 13,-19 C34,-52 50,-21 20,-6Z",Ink("#C3E8FF"));
                Stroke("M-27,-9 Q-29,-33 -41,-32 M-25,-10 Q-18,-35 -10,-30",outline,4);
                Shape("M-41,1 C-30,-26 20,-24 33,-3 L46,2 36,9 C26,37 -51,35 -41,1Z",Ink("#FFD662"),4.4);
                Stroke("M4,-12 Q14,-1 4,22 M21,-7 Q28,1 21,17",outline,7);
                Smile(-22,3,.69);
                break;
            case 26:
                Shape("M-33,4 Q-47,-1 -47,-19 L-27,-10 Q-10,-36 20,-17 Q49,-2 27,13 Q0,37 -27,14 L-46,23 Q-47,9 -33,4Z",Shade("#FFBCA4","#FF7975"));
                Shape("M-15,2 Q-29,-10 -7,-8 Q9,-4 -5,7 Q-22,12 -15,2Z",Ink("#FFDD8D"),2.7);
                Dot(16,-3,4,outline); Dot(11,6,4.5,"#FF607C");
                Stroke("M24,3 Q27,7 30,3",outline,2.5);
                dc.DrawEllipse(Ink("#95DFF6"),Line(outline,3),new Point(36,-25),6,6);
                break;
            case 27:
                Shape("M-6,-36 L7,-52 16,-33 32,-41 31,-19 50,-21 44,-1Z",Ink("#FFA88C"));
                Shape("M-43,-21 Q-40,-55 -8,-43 C30,-34 24,8 59,-9 C61,18 12,22 -13,13 L-20,0 C-62,0 -64,-21 -43,-21Z",Shade("#ABEBCE","#63C8BA"),4.5);
                Dot(-26,-27,4,outline); Dot(-17,-19,5,"#FFB0A0"); Dot(-45,-15,2.2,outline);
                Stroke("M-42,-8 Q-36,-5 -31,-10",outline,2.8);
                dc.DrawEllipse(Ink("#87DCC2"),Line(outline,3),new Point(6,12),10,8);
                break;
        }
    }
}

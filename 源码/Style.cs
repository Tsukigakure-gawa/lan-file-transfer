using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LanDrop
{
    internal static class Style
    {
        public static readonly Color Ink = Hex(0x123435), Muted = Hex(0x56716E), Green = Hex(0x007D6E),
            Pale = Hex(0xE3F5EF), Line = Hex(0xDCE9E6), Back = Hex(0xF3F7F6), Alert = Hex(0xAB4138);
        public static Color Hex(int n) { return Color.FromArgb(255, (n >> 16) & 255, (n >> 8) & 255, n & 255); }
        public static float Scale = 1;
        public static int Px(float x) { return (int)Math.Round(x * Scale); }
        public static Rectangle Rect(float x, float y, float w, float h)
        { return Rectangle.FromLTRB(Px(x), Px(y), Px(x + w), Px(y + h)); }

        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        public static Font FontAt(float size, bool bold, string family)
        {
            string key = family + Px(size) + bold;
            Font font;
            if (!fonts.TryGetValue(key, out font))
            {
                font = new Font(family, Math.Max(1, Px(size)), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                fonts.Add(key, font);
            }
            return font;
        }

        public static void Label(Graphics g, string text, float x, float y, float w, float h,
                                 float size, Color color, bool bold = false, bool center = false,
                                 string family = "Microsoft YaHei UI", bool path = false)
        {
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                        TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping |
                        TextFormatFlags.NoPrefix | (path ? TextFormatFlags.PathEllipsis : TextFormatFlags.EndEllipsis);
            if (center) flags |= TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(g, text, FontAt(size, bold, family), Rect(x, y, w, h), color, flags);
        }
        public static void Box(Graphics g, float x, float y, float w, float h, float r,
                               Color fill, Color border = default(Color), float width = 1, bool dash = false)
        {
            float d = r * 2;
            using (var p = new GraphicsPath())
            {
                p.AddArc(x * Scale, y * Scale, d * Scale, d * Scale, 180, 90);
                p.AddArc((x + w - d) * Scale, y * Scale, d * Scale, d * Scale, 270, 90);
                p.AddArc((x + w - d) * Scale, (y + h - d) * Scale, d * Scale, d * Scale, 0, 90);
                p.AddArc(x * Scale, (y + h - d) * Scale, d * Scale, d * Scale, 90, 90);
                p.CloseFigure();
                if (!fill.IsEmpty) using (var brush = new SolidBrush(fill)) g.FillPath(brush, p);
                if (!border.IsEmpty) using (var pen = new Pen(border, width * Scale))
                {
                    if (dash) pen.DashPattern = new float[] { 5, 4 };
                    g.DrawPath(pen, p);
                }
            }
        }
        public static void Circle(Graphics g, float x, float y, float r, Color color)
        {
            using (var b = new SolidBrush(color))
                g.FillEllipse(b, (x - r) * Scale, (y - r) * Scale, r * 2 * Scale, r * 2 * Scale);
        }
        public static void Stroke(Graphics g, Color color, float width, params float[] coords)
        {
            using (var pen = new Pen(color, width * Scale))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                var points = new PointF[coords.Length / 2];
                for (int i = 0; i < points.Length; ++i)
                    points[i] = new PointF(coords[2 * i] * Scale, coords[2 * i + 1] * Scale);
                g.DrawLines(pen, points);
            }
        }
        public static void Mark(Graphics g, float x, float y, float s)
        {
            Box(g, x, y, s, s, s * .31f, Green);
            float a = s / 36;
            Stroke(g, Color.White, 2.45f * a, x+9*a,y+13.5f*a, x+27*a,y+13.5f*a, x+22*a,y+8.5f*a);
            Stroke(g, Color.White, 2.45f * a, x+27*a,y+22.5f*a, x+9*a,y+22.5f*a, x+14*a,y+27.5f*a);
        }
        public static void Icon(Graphics g, string id, float x, float y, Color color)
        {
            switch (id)
            {
                case "stop": Box(g,x+3,y+3,12,12,2.6f,color); break;
                case "start": Stroke(g,color,2,x+4,y+2,x+15,y+9,x+4,y+16,x+4,y+2); break;
                case "plus":
                    Stroke(g,color,2,x+2,y+9,x+16,y+9);
                    Stroke(g,color,2,x+9,y+2,x+9,y+16);
                    break;
                case "folder":
                    Stroke(g,color,1.55f,x+1,y+14,x+1,y+4,x+6,y+4,x+8,y+6,x+17,y+6,x+17,y+14,x+16,y+15,x+2,y+15,x+1,y+14);
                    Stroke(g,color,1.55f,x+1,y+8,x+16,y+8);
                    break;
                case "wifi":
                    for (int i = 0; i < 3; ++i)
                    using (var p = new Pen(color,1.7f * Scale))
                    {
                        p.StartCap = p.EndCap = LineCap.Round;
                        int r = 12 - i*4;
                        g.DrawArc(p,(x+9-r)*Scale,(y+15-r)*Scale,2*r*Scale,2*r*Scale,228,84);
                    }
                    Circle(g,x+9,y+15,1.3f,color);
                    break;
                case "copy":
                    Box(g,x+6,y+5,10,12,2,Color.Empty,color,1.55f);
                    Stroke(g,color,1.5f,x+3,y+12,x+2,y+12,x+2,y+2,x+3,y+1,x+11,y+1);
                    break;
                case "shield":
                    Stroke(g,color,1.4f,x+9,y+1,x+16,y+4,x+15,y+11,x+13,y+14,x+9,y+17,x+5,y+14,x+3,y+11,x+2,y+4,x+9,y+1);
                    Stroke(g,color,1.45f,x+6,y+9,x+8,y+11,x+12,y+7);
                    break;
                case "help":
                    using (var p = new Pen(color,1.45f*Scale)) g.DrawEllipse(p,Rect(x+1,y+1,16,16));
                    Label(g,"?",x,y-1,18,18,13,color,true,true,"Segoe UI");
                    break;
                case "doc":
                    Stroke(g,color,1.5f,x+2,y+17,x+2,y+1,x+10,y+1,x+16,y+7,x+16,y+17,x+2,y+17);
                    Stroke(g,color,1.5f,x+10,y+1,x+10,y+7,x+16,y+7);
                    Stroke(g,color,1.5f,x+6,y+10,x+12,y+10);
                    Stroke(g,color,1.5f,x+6,y+13,x+10,y+13);
                    break;
            }
        }

        // 空列表插画
        public static void Outbox(Graphics g, float x, float y)
        {
            Box(g,x-38,y+41,76,6,3,Hex(0xD7EFE8));
            Box(g,x-31,y+10,30,28,5,Hex(0xAAE3D2),Green,1.7f);
            Box(g,x-31,y+15,62,29,5,Hex(0xAAE3D2),Green,1.7f);
            Box(g,x-18,y,36,40,4,Color.White,Green,1.7f);
            Stroke(g,Green,2,x,y+24,x,y+8,x-6,y+14);
            Stroke(g,Green,2,x,y+8,x+6,y+14);
            Box(g,x-32,y+25,64,19,5,Hex(0xD6F6EB),Green,1.7f);
            Stroke(g,Green,1.8f,x-6,y+34,x+6,y+34);
            Stroke(g,Green,1.7f,x+27,y+6,x+31,y+1);
            Stroke(g,Green,1.7f,x+33,y+11,x+39,y+9);
            Circle(g,x-40,y+17,2,Hex(0x75CCB8));
        }
        public static void Inbox(Graphics g, float x, float y)
        {
            Circle(g,x,y,24,Back);
            Stroke(g,Muted,1.7f,x-14,y+1,x-10,y-8,x-7,y-8);
            Stroke(g,Muted,1.7f,x+14,y+1,x+10,y-8,x+7,y-8);
            Stroke(g,Muted,1.7f,x-14,y+2,x-6,y+2,x-3,y+6,x+3,y+6,x+6,y+2,x+14,y+2,x+14,y+11,x-14,y+11,x-14,y+2);
            Stroke(g,Green,1.8f,x,y-13,x,y-1,x-4,y-5);
            Stroke(g,Green,1.8f,x,y-1,x+4,y-5);
        }
    }

    internal sealed class ActionButton : Button
    {
        readonly Action<Graphics, bool> draw;
        bool hover;
        public ActionButton(string text, Rectangle rect, Color background, Action<Graphics, bool> paint, Action click)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            Bounds = rect;
            Text = text; AccessibleName = text;
            BackColor = background;
            Cursor = Cursors.Hand;
            draw = paint;
            Click += delegate { click(); };
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            draw(g, hover);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3), Style.Green, BackColor);
        }
    }
}

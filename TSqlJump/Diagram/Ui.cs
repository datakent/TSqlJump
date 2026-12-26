#nullable disable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    /// <summary>Renkler ve ekran ölçeği.</summary>
    internal static class Ui
    {
        public static readonly Color Canvas = Color.FromArgb(247, 247, 247);
        public static readonly Color Border = Color.FromArgb(176, 188, 192);
        public static readonly Color Header = Color.FromArgb(214, 220, 232);
        public static readonly Color ActiveHeader = Color.FromArgb(188, 230, 228);
        public static readonly Color ActiveBorder = Color.FromArgb(38, 150, 146);
        public static readonly Color Accent = Color.FromArgb(20, 130, 126);
        public static readonly Color GridLine = Color.FromArgb(218, 224, 224);
        public static readonly Color Muted = Color.FromArgb(135, 135, 135);
        public static readonly Color Line = Color.FromArgb(112, 104, 92);
        public static readonly Color InactiveLine = Color.FromArgb(190, 188, 184);
        public static readonly Color Orphan = Color.FromArgb(176, 96, 0);
        public static readonly Color Zebra = Color.FromArgb(240, 246, 248);
        public static readonly Color Picked = Color.FromArgb(255, 243, 196);
        public static readonly Color ToolHover = Color.FromArgb(230, 244, 243);
        public static readonly Color Error = Color.FromArgb(190, 40, 40);

        private static readonly float Factor = ReadFactor();

        /// <summary>Pencere altlarındaki rahat tıklanan boyutta düğme.</summary>
        public static Button DialogButton(string text) => new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(Px(96), Px(34)), Padding = new Padding(Px(8), 0, Px(8), 0)
        };

        public static int Px(int value) => (int)Math.Round(value * Factor);

        /// <summary>Dosyaya ölçeksiz yazılır; diyagram başka ekranda da aynı oranda açılır.</summary>
        public static int Unscale(int pixels) => (int)Math.Round(pixels / Factor);

        private static float ReadFactor()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                return Math.Max(1f, g.DpiX / 96f);
        }
    }

    internal enum Glyph { Columns, View, Related, Close, First, Previous, Next, Last, Refresh, ClearFilter, Maximize, Restore, Lock, Unlock, Sidebar, Open, Save, Link, Relation, Paste, Clear, Zebra, TextSize, Database }

    /// <summary>İkon fontuna bağlı kalmamak için çizgisini kendi çizen küçük düğme.</summary>
    internal sealed class GlyphButton : Control
    {
        private Glyph glyph;
        private bool hover;

        public GlyphButton(Glyph glyph)
        {
            this.glyph = glyph;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Color.Transparent;
            Size = new Size(Ui.Px(22), Ui.Px(22));
            Cursor = Cursors.Hand;
        }

        public Glyph Glyph { get => glyph; set { glyph = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;

            if (hover && Enabled)
                using (var back = new SolidBrush(Color.FromArgb(110, Color.White)))
                    g.FillRectangle(back, ClientRectangle);

            Glyphs.Draw(g, glyph, ClientRectangle, !Enabled ? Ui.InactiveLine : glyph == Glyph.Unlock ? Ui.Orphan : Ui.Accent);
        }
    }

    /// <summary>İkonların çizimi. Hepsi 22 x 22'lik bir kareye göre çizilir, istenen boyuta ölçeklenir.</summary>
    internal static class Glyphs
    {
        /// <summary>Araç çubuğu gibi hazır resim isteyen yerler için.</summary>
        public static Bitmap ToImage(Glyph glyph, int size)
        {
            var image = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(image)) Draw(g, glyph, new Rectangle(0, 0, size, size), Ui.Accent);
            return image;
        }

        public static void Draw(Graphics g, Glyph glyph, Rectangle bounds, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Math.Min(bounds.Width, bounds.Height) / 22f;
            g.TranslateTransform(bounds.X + (bounds.Width - 22 * s) / 2, bounds.Y + (bounds.Height - 22 * s) / 2);
            g.ScaleTransform(s, s);

            using (var pen = new Pen(color, 1.6f))
            {
                switch (glyph)
                {
                    case Glyph.Columns:
                        g.DrawRectangle(pen, 5, 5, 12, 12);
                        g.DrawLine(pen, 9, 5, 9, 17);
                        g.DrawLine(pen, 13, 5, 13, 17);
                        break;
                    case Glyph.View:
                        g.DrawEllipse(pen, 4, 7, 14, 8);
                        g.DrawEllipse(pen, 9.5f, 9.5f, 3, 3);
                        break;
                    case Glyph.Related:
                        g.DrawRectangle(pen, 4, 4, 5, 5);
                        g.DrawRectangle(pen, 13, 12, 5, 5);
                        g.DrawLines(pen, new[] { new PointF(6.5f, 9), new PointF(6.5f, 14.5f), new PointF(13, 14.5f) });
                        break;
                    case Glyph.Sidebar:
                        g.DrawRectangle(pen, 3, 4, 16, 14);
                        g.DrawLine(pen, 9, 4, 9, 18);
                        g.DrawLine(pen, 5, 8, 7, 8);
                        g.DrawLine(pen, 5, 11, 7, 11);
                        break;
                    case Glyph.Open:
                        g.DrawLines(pen, new[] { new PointF(5, 18), new PointF(3, 18), new PointF(3, 5), new PointF(8.5f, 5), new PointF(10.5f, 7.5f), new PointF(17, 7.5f), new PointF(17, 10.5f) });
                        g.DrawPolygon(pen, new[] { new PointF(6.5f, 10.5f), new PointF(20, 10.5f), new PointF(17, 18), new PointF(3.5f, 18) });
                        break;
                    case Glyph.Save:
                        g.DrawPolygon(pen, new[] { new PointF(4, 4), new PointF(15, 4), new PointF(18, 7), new PointF(18, 18), new PointF(4, 18) });
                        g.DrawLines(pen, new[] { new PointF(7.5f, 4), new PointF(7.5f, 8.5f), new PointF(13.5f, 8.5f), new PointF(13.5f, 4) });
                        g.DrawLines(pen, new[] { new PointF(7, 18), new PointF(7, 12.5f), new PointF(15, 12.5f), new PointF(15, 18) });
                        break;
                    case Glyph.Link:
                        g.DrawEllipse(pen, 2.5f, 7.5f, 7, 7);
                        g.DrawEllipse(pen, 12.5f, 7.5f, 7, 7);
                        g.DrawLine(pen, 9.5f, 11, 12.5f, 11);
                        break;
                    case Glyph.Relation:
                        g.DrawRectangle(pen, 3, 3.5f, 7, 6);
                        g.DrawRectangle(pen, 12, 12.5f, 7, 6);
                        g.DrawLines(pen, new[] { new PointF(6.5f, 9.5f), new PointF(6.5f, 15.5f), new PointF(12, 15.5f) });
                        break;
                    case Glyph.Paste:
                        g.DrawLines(pen, new[] { new PointF(8, 5), new PointF(4.5f, 5), new PointF(4.5f, 19), new PointF(17.5f, 19), new PointF(17.5f, 5), new PointF(14, 5) });
                        g.DrawRectangle(pen, 8, 3, 6, 4);
                        g.DrawLine(pen, 8, 11, 14, 11);
                        g.DrawLine(pen, 8, 15, 12, 15);
                        break;
                    case Glyph.Clear:
                        g.DrawLine(pen, 3.5f, 6, 18.5f, 6);
                        g.DrawLines(pen, new[] { new PointF(8, 6), new PointF(8, 3.5f), new PointF(14, 3.5f), new PointF(14, 6) });
                        g.DrawLines(pen, new[] { new PointF(5.5f, 6), new PointF(6.5f, 18.5f), new PointF(15.5f, 18.5f), new PointF(16.5f, 6) });
                        g.DrawLine(pen, 9.5f, 9.5f, 9.5f, 15);
                        g.DrawLine(pen, 12.5f, 9.5f, 12.5f, 15);
                        break;
                    case Glyph.Zebra:
                        using (var stripe = new SolidBrush(Color.FromArgb(90, color)))
                        {
                            g.FillRectangle(stripe, 3, 7.5f, 16, 3.5f);
                            g.FillRectangle(stripe, 3, 14.5f, 16, 3.5f);
                        }
                        g.DrawRectangle(pen, 3, 4, 16, 14);
                        break;
                    case Glyph.TextSize:
                        g.DrawLines(pen, new[] { new PointF(1.5f, 17.5f), new PointF(4.5f, 9.5f), new PointF(7.5f, 17.5f) });
                        g.DrawLine(pen, 2.6f, 14.7f, 6.4f, 14.7f);
                        g.DrawLines(pen, new[] { new PointF(9.5f, 17.5f), new PointF(14.75f, 4), new PointF(20, 17.5f) });
                        g.DrawLine(pen, 11.4f, 12.8f, 18.1f, 12.8f);
                        break;
                    case Glyph.Database:
                        g.DrawEllipse(pen, 4.5f, 3, 13, 5);
                        g.DrawLine(pen, 4.5f, 5.5f, 4.5f, 16.5f);
                        g.DrawLine(pen, 17.5f, 5.5f, 17.5f, 16.5f);
                        g.DrawArc(pen, 4.5f, 8.5f, 13, 5, 0, 180);
                        g.DrawArc(pen, 4.5f, 14, 13, 5, 0, 180);
                        break;
                    case Glyph.Close:
                        g.DrawLine(pen, 7, 7, 15, 15);
                        g.DrawLine(pen, 15, 7, 7, 15);
                        break;
                    case Glyph.Lock:
                    case Glyph.Unlock:
                        float open = glyph == Glyph.Unlock ? 5 : 0;     // açık kilidin kancası yana kayar
                        g.DrawRectangle(pen, 6, 10.5f, 10, 6.5f);
                        g.DrawArc(pen, 8 + open, 4.5f, 6, 7, 180, 180);
                        g.DrawLine(pen, 8 + open, 8, 8 + open, 10.5f);
                        if (open == 0) g.DrawLine(pen, 14, 8, 14, 10.5f);
                        break;
                    case Glyph.Maximize:
                        g.DrawLines(pen, new[] { new PointF(5.5f, 9.5f), new PointF(5.5f, 5.5f), new PointF(9.5f, 5.5f) });
                        g.DrawLines(pen, new[] { new PointF(12.5f, 5.5f), new PointF(16.5f, 5.5f), new PointF(16.5f, 9.5f) });
                        g.DrawLines(pen, new[] { new PointF(16.5f, 12.5f), new PointF(16.5f, 16.5f), new PointF(12.5f, 16.5f) });
                        g.DrawLines(pen, new[] { new PointF(9.5f, 16.5f), new PointF(5.5f, 16.5f), new PointF(5.5f, 12.5f) });
                        break;
                    case Glyph.Restore:
                        g.DrawLines(pen, new[] { new PointF(5, 9), new PointF(9, 9), new PointF(9, 5) });
                        g.DrawLines(pen, new[] { new PointF(13, 5), new PointF(13, 9), new PointF(17, 9) });
                        g.DrawLines(pen, new[] { new PointF(17, 13), new PointF(13, 13), new PointF(13, 17) });
                        g.DrawLines(pen, new[] { new PointF(9, 17), new PointF(9, 13), new PointF(5, 13) });
                        break;
                    case Glyph.First: Chevron(g, pen, 7, -1); Chevron(g, pen, 12, -1); break;
                    case Glyph.Previous: Chevron(g, pen, 9, -1); break;
                    case Glyph.Next: Chevron(g, pen, 9, 1); break;
                    case Glyph.Last: Chevron(g, pen, 6, 1); Chevron(g, pen, 11, 1); break;
                    case Glyph.Refresh:
                        g.DrawArc(pen, 5, 5, 12, 12, -40, 290);
                        g.DrawLines(pen, new[] { new PointF(16.5f, 3.5f), new PointF(16, 8), new PointF(11.5f, 7.5f) });
                        break;
                    case Glyph.ClearFilter:
                        g.DrawEllipse(pen, 5, 5, 12, 12);
                        g.DrawLine(pen, 8.5f, 8.5f, 13.5f, 13.5f);
                        g.DrawLine(pen, 13.5f, 8.5f, 8.5f, 13.5f);
                        break;
                }
            }
        }

        private static void Chevron(Graphics g, Pen pen, float x, int direction)
        {
            float a = direction > 0 ? x : x + 4, b = direction > 0 ? x + 4 : x;
            g.DrawLines(pen, new[] { new PointF(a, 7), new PointF(b, 11), new PointF(a, 15) });
        }
    }

    /// <summary>HTML'deki placeholder: kutu boşken görünür, yazınca kaybolur. İmleç solunda görünür kalır.</summary>
    internal sealed class Placeholder : Label
    {
        private readonly TextBox box;

        public Placeholder(TextBox box, string text)
        {
            this.box = box;
            Text = text;
            AutoSize = false;
            AutoEllipsis = true;
            UseMnemonic = false;
            BackColor = box.BackColor;
            ForeColor = Color.FromArgb(150, 150, 150);
            TextAlign = ContentAlignment.MiddleLeft;
            Cursor = Cursors.IBeam;

            box.TextChanged += (s, e) => Visible = box.TextLength == 0;
            box.LocationChanged += (s, e) => Place();
            box.SizeChanged += (s, e) => Place();
            box.FontChanged += (s, e) => { Font = box.Font; Place(); };
            box.ParentChanged += (s, e) =>
            {
                if (box.Parent == null) return;
                box.Parent.Controls.Add(this);
                BringToFront();
                Font = box.Font;
                Place();
            };
        }

        private void Place()
        {
            int border = box.BorderStyle == BorderStyle.None ? 0 : 2;
            SetBounds(box.Left + border + Ui.Px(3), box.Top + border,
                Math.Max(0, box.Width - 2 * border - Ui.Px(4)), Math.Max(0, box.Height - 2 * border));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            box.Focus();
        }
    }

    /// <summary>Ok ve Enter gibi tuşları, içinde durduğu açılır pencereden önce yakalayan metin kutusu.</summary>
    internal class CommandTextBox : TextBox
    {
        /// <summary>true dönerse tuş işlenmiş sayılır.</summary>
        public Func<Keys, bool> Command { get; set; }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            return (Command != null && Command(keyData)) || base.ProcessCmdKey(ref msg, keyData);
        }
    }

    /// <summary>İş sürerken soldan sağa akan ince çubuk.</summary>
    internal sealed class BusyBar : Control
    {
        private readonly Timer timer = new Timer { Interval = 30 };
        private float position;

        public BusyBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Visible = false;
            timer.Tick += (s, e) => { position = (position + 0.02f) % 1f; Invalidate(); };
        }

        public bool Running
        {
            get => timer.Enabled;
            set { position = 0; timer.Enabled = value; Visible = value; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Ui.ActiveHeader);
            float width = Width * 0.35f, x = position * (Width + width) - width;
            using (var brush = new SolidBrush(Ui.Accent)) e.Graphics.FillRectangle(brush, x, 0, width, Height);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class BufferedGrid : DataGridView
    {
        public BufferedGrid()
        {
            DoubleBuffered = true;
            foreach (ScrollBar bar in new[] { HorizontalScrollBar, VerticalScrollBar })
            {
                var cover = new GridScrollBar(this, bar);
                Controls.Add(cover);
                cover.BringToFront();
            }
        }
    }

    internal sealed class BufferedPanel : Panel
    {
        public BufferedPanel() { DoubleBuffered = true; ResizeRedraw = true; }
    }
}

#nullable disable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    /// <summary>
    /// Gridin kendi kaydırma çubuğunun üstünü örten ve onun yerine çalışan çubuk. Windows'un hazır çubuğu SSMS
    /// içinde bir kez sürüklendikten sonra fareye yanıt vermeyebiliyor. Ölçüleri yine grid hesaplar, buradan okunur.
    /// </summary>
    internal sealed class GridScrollBar : Control
    {
        private enum Part { None, Back, PageBack, Thumb, PageForward, Forward }

        private readonly DataGridView grid;
        private readonly ScrollBar source;
        private readonly bool vertical;
        private readonly Timer repeat = new Timer();
        private Part pressed, hover;
        private int grabbedAt, grabbedValue, mouse;

        public GridScrollBar(DataGridView grid, ScrollBar source)
        {
            this.grid = grid;
            this.source = source;
            vertical = source is VScrollBar;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardDoubleClick, false);
            TabStop = false;
            Cursor = Cursors.Default;
            Visible = false;

            source.VisibleChanged += (s, e) => Follow();
            source.LocationChanged += (s, e) => Follow();
            source.SizeChanged += (s, e) => Follow();
            source.ValueChanged += (s, e) => Invalidate();
            source.Invalidated += (s, e) => Follow();      // grid sınırları değiştirince çubuğunu yeniden çizdirir
            // Çizim sıraya bırakılırsa önce grid boyanır; geniş gridde çubuk gözle görülür biçimde geride kalır.
            grid.Scroll += (s, e) => Redraw();
            repeat.Tick += (s, e) =>
            {
                repeat.Interval = 50;
                if (PartAt(mouse) == pressed) Step(pressed);
            };
        }

        private void Follow()
        {
            if (IsDisposed || Disposing) return;
            Bounds = source.Bounds;
            Visible = source.Visible;
            Invalidate();
        }

        private void Redraw()
        {
            if (IsDisposed || Disposing || !Visible) return;
            Invalidate();
            Update();
        }

        // ---------- Ölçüler ----------

        private int Length => vertical ? Height : Width;
        private int Arrow => Math.Min(vertical ? Width : Height, Length / 2);
        private int Track => Math.Max(0, Length - 2 * Arrow);
        private int Range => Math.Max(0, source.Maximum - source.LargeChange);

        // Yatayda grid, kendi çubuğunun değerini boyut değişince eski bırakabiliyor; doğrusu gridin kendisinde.
        private int Position => Math.Min(Range, vertical ? source.Value : grid.HorizontalScrollingOffset);

        private int ThumbLength => Range == 0 ? 0
            : Math.Min(Track, Math.Max(Ui.Px(24), (int)((long)Track * source.LargeChange / source.Maximum)));

        private int ThumbStart => Arrow + (Range == 0 ? 0 : (int)((long)(Track - ThumbLength) * Position / Range));

        private Part PartAt(int at)
        {
            if (at < 0 || at >= Length || Range == 0) return Part.None;
            if (at < Arrow) return Part.Back;
            if (at >= Length - Arrow) return Part.Forward;
            if (at < ThumbStart) return Part.PageBack;
            return at < ThumbStart + ThumbLength ? Part.Thumb : Part.PageForward;
        }

        // ---------- Kaydırma ----------

        private void ScrollTo(int value)
        {
            MoveGrid(value);
            Redraw();
            grid.Update();      // bir sonraki fare hareketinden önce grid de çubuğa yetişir
        }

        private void MoveGrid(int value)
        {
            value = Math.Max(0, Math.Min(Range, value));
            if (!vertical)
            {
                grid.HorizontalScrollingOffset = value;
                return;
            }
            // Dikeyde grid satır satır kayar; satırların hepsi aynı yüksekliktedir.
            int height = Math.Max(1, grid.RowTemplate.Height);
            int row = value == Range ? (value + height - 1) / height : (value + height / 2) / height;
            if (grid.RowCount > 0) grid.FirstDisplayedScrollingRowIndex = Math.Min(grid.RowCount - 1, row);
        }

        private void Step(Part part)
        {
            int line = vertical ? grid.RowTemplate.Height : Ui.Px(60);
            int page = Math.Max(line, source.LargeChange - line);
            switch (part)
            {
                case Part.Back: ScrollTo(Position - line); break;
                case Part.Forward: ScrollTo(Position + line); break;
                case Part.PageBack: ScrollTo(Position - page); break;
                case Part.PageForward: ScrollTo(Position + page); break;
            }
        }

        // ---------- Fare ----------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            mouse = vertical ? e.Y : e.X;
            pressed = PartAt(mouse);
            grabbedAt = mouse;
            grabbedValue = Position;
            if (pressed != Part.None && pressed != Part.Thumb)
            {
                Step(pressed);
                repeat.Interval = 350;
                repeat.Start();
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            mouse = vertical ? e.Y : e.X;
            if (pressed == Part.Thumb)
            {
                int free = Track - ThumbLength;
                if (free > 0) ScrollTo(grabbedValue + (int)Math.Round((double)(mouse - grabbedAt) * Range / free));
                return;
            }
            Hover(PartAt(mouse));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) Release();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) Release();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Hover(Part.None);
        }

        private void Release()
        {
            if (pressed == Part.None) return;
            repeat.Stop();
            pressed = Part.None;
            Invalidate();
        }

        private void Hover(Part part)
        {
            if (hover == part) return;
            hover = part;
            Invalidate();
        }

        // ---------- Çizim ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Ui.Canvas);
            DrawArrow(g, false);
            DrawArrow(g, true);
            if (Range == 0) return;

            int inset = Ui.Px(4), thickness = (vertical ? Width : Height) - 2 * inset;
            Rectangle thumb = vertical
                ? new Rectangle(inset, ThumbStart, thickness, ThumbLength)
                : new Rectangle(ThumbStart, inset, ThumbLength, thickness);
            Color color = pressed == Part.Thumb ? Ui.Accent : hover == Part.Thumb ? Ui.ActiveBorder : Ui.Border;
            using (var brush = new SolidBrush(color)) g.FillRectangle(brush, thumb);
        }

        private void DrawArrow(Graphics g, bool forward)
        {
            Part part = forward ? Part.Forward : Part.Back;
            bool atEnd = forward ? Position >= Range : Position <= 0;
            float along = forward ? Length - Arrow / 2f : Arrow / 2f, across = (vertical ? Width : Height) / 2f;
            float size = Ui.Px(3) * (forward ? 1 : -1), wing = Ui.Px(4);
            var points = new[]
            {
                new PointF(along - size / 2, across - wing), new PointF(along + size, across), new PointF(along - size / 2, across + wing)
            };
            if (vertical)
                for (int i = 0; i < points.Length; i++) points[i] = new PointF(points[i].Y, points[i].X);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(atEnd ? Ui.InactiveLine : pressed == part || hover == part ? Ui.Accent : Ui.Muted, Ui.Px(2) * 0.75f))
                g.DrawLines(pen, points);
            g.SmoothingMode = SmoothingMode.None;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) repeat.Dispose();
            base.Dispose(disposing);
        }
    }
}

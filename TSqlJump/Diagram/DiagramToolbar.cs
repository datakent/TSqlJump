#nullable disable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    /// <summary>Diyagramın araç çubuğu. Yalnızca görünüştür; düğmelerin ne yapacağını DiagramView bağlar.</summary>
    internal sealed class DiagramToolbar : ToolStrip
    {
        private readonly ToolStripLabel file = new ToolStripLabel { Alignment = ToolStripItemAlignment.Right, ForeColor = Ui.Muted, Visible = false };

        private readonly ToolStripSeparator fileSeparator = new ToolStripSeparator { Alignment = ToolStripItemAlignment.Right, Visible = false };
        private readonly ToolStripLabel database = new ToolStripLabel { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Database of this diagram", Visible = false };

        public DiagramToolbar()
        {
            GripStyle = ToolStripGripStyle.Hidden;
            Renderer = new FlatRenderer();
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9.75F);
            ImageScalingSize = new Size(Ui.Px(22), Ui.Px(22));
            AutoSize = false;
            Height = Ui.Px(42);
            Padding = new Padding(Ui.Px(6), Ui.Px(5), Ui.Px(6), Ui.Px(5));

            Tables = Button(Glyph.Sidebar, "Tables", "Show or hide the table list (Ctrl+T)");
            Tables.Checked = true;
            Open = Button(Glyph.Open, null, "Open diagram (Ctrl+O)");
            Save = new ToolStripSplitButton { ToolTipText = "Save diagram (Ctrl+S)", AccessibleName = "Save", DropDownButtonWidth = Ui.Px(16) };
            Prepare(Save, Glyph.Save);
            SaveAs = new ToolStripMenuItem("Save as…");
            Save.DropDownItems.Add(SaveAs);
            Pick = Button(Glyph.Link, "1..2", "Link two columns (Diagram only): click the first column, then the second");
            NewRelation = Button(Glyph.Relation, "New relation…", "Relate two tables on the diagram only");
            PasteSql = Button(Glyph.Paste, "Paste SQL…", "Add the tables and links of a query. The query is not run.");
            Zebra = Button(Glyph.Zebra, null, "Zebra rows: shade every other row");
            TextSize = new ToolStripDropDownButton { ToolTipText = "Text size of the grids", AccessibleName = "Text size" };
            Prepare(TextSize, Glyph.TextSize);
            foreach (double scale in DiagramOptions.TextScales)
                TextSize.DropDownItems.Add(new ToolStripMenuItem(ScaleText(scale)) { Tag = scale });
            Clear = Button(Glyph.Clear, "Clear", "Remove all tables from the diagram");
            Clear.Alignment = ToolStripItemAlignment.Right;
            Product = new ToolStripButton { Alignment = ToolStripItemAlignment.Right, ForeColor = Ui.Muted, Visible = false };
            Prepare(Product, null);

            Prepare(database, Glyph.Database);

            Items.AddRange(new ToolStripItem[]
            {
                Tables, new ToolStripSeparator(), Open, Save, new ToolStripSeparator(), Pick, NewRelation, PasteSql,
                new ToolStripSeparator(), Zebra, TextSize,
                Product, Clear, new ToolStripSeparator { Alignment = ToolStripItemAlignment.Right },
                database, fileSeparator, file      // sağdakiler sağdan sola dizilir; yer kalmazsa önce sondakiler gizlenir
            });
        }

        public ToolStripButton Tables { get; }
        public ToolStripButton Open { get; }
        public ToolStripSplitButton Save { get; }
        public ToolStripMenuItem SaveAs { get; }
        public ToolStripButton Pick { get; }
        public ToolStripButton NewRelation { get; }
        public ToolStripButton PasteSql { get; }
        public ToolStripButton Zebra { get; }
        public ToolStripDropDownButton TextSize { get; }
        public ToolStripButton Clear { get; }
        public ToolStripButton Product { get; }

        public void ShowLook(bool zebra, double textScale)
        {
            Zebra.Checked = zebra;
            TextSize.Text = ScaleText(textScale);
            foreach (ToolStripMenuItem item in TextSize.DropDownItems) item.Checked = (double)item.Tag == textScale;
        }

        private static string ScaleText(double scale) => scale.ToString(CultureInfo.InvariantCulture) + "x";

        /// <param name="path">null: diyagram henüz kaydedilmedi.</param>
        public void ShowFile(string path, bool changed)
        {
            string name = Path.GetFileName(path ?? "");
            if (name.Length > 40) name = name.Substring(0, 24) + "…" + name.Substring(name.Length - 15);
            string text = name + (changed ? "  •" : "");
            if (file.Text == text && file.Visible == (path != null)) return;

            file.Text = text.Replace("&", "&&");
            file.ToolTipText = path + (changed ? Environment.NewLine + "The diagram has changes that are not saved" : "");
            file.Visible = fileSeparator.Visible = path != null;
        }

        public void ShowDatabase(string name)
        {
            database.Text = name.Replace("&", "&&");
            database.Visible = true;
        }

        private static ToolStripButton Button(Glyph glyph, string text, string toolTip)
        {
            var button = new ToolStripButton { Text = text, ToolTipText = toolTip, AccessibleName = text ?? toolTip };
            Prepare(button, glyph);
            return button;
        }

        private static void Prepare(ToolStripItem item, Glyph? glyph)
        {
            item.Padding = new Padding(Ui.Px(4), 0, Ui.Px(4), 0);
            item.Margin = new Padding(Ui.Px(1), 0, Ui.Px(1), 0);
            if (glyph != null) item.Image = Glyphs.ToImage(glyph.Value, Ui.Px(22));
        }

        /// <summary>Yuvarlak köşeli, düz düğmeler. Açılan menüler Windows'un kendi görünüşünde kalır.</summary>
        private sealed class FlatRenderer : ToolStripProfessionalRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                if (e.ToolStrip is ToolStripDropDown) base.OnRenderToolStripBackground(e);
                else e.Graphics.Clear(e.ToolStrip.BackColor);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBorder(e); return; }
                using (var pen = new Pen(Ui.Border)) e.Graphics.DrawLine(pen, 0, e.ToolStrip.Height - 1, e.ToolStrip.Width, e.ToolStrip.Height - 1);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                if (!e.Vertical) { base.OnRenderSeparator(e); return; }
                int x = e.Item.Width / 2, gap = Ui.Px(6);
                using (var pen = new Pen(Ui.GridLine)) e.Graphics.DrawLine(pen, x, gap, x, e.Item.Height - gap);
            }

            protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e) =>
                DrawButton(e.Graphics, e.Item, e.Item is ToolStripButton button && button.Checked);

            protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e) =>
                DrawButton(e.Graphics, e.Item, e.Item.Pressed);

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                if (e.Item is ToolStripDropDownButton) DrawArrow(e.Graphics, e.ArrowRectangle);
                else base.OnRenderArrow(e);
            }

            protected override void OnRenderSplitButtonBackground(ToolStripItemRenderEventArgs e)
            {
                var button = (ToolStripSplitButton)e.Item;
                DrawButton(e.Graphics, button, button.DropDownButtonPressed);

                DrawArrow(e.Graphics, button.DropDownButtonBounds);
            }

            private static void DrawArrow(Graphics g, Rectangle area)
            {
                float s = Ui.Px(4), x = area.Left + area.Width / 2f, y = area.Top + area.Height / 2f;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Ui.Accent, 1.4f * Ui.Px(10) / 10f))
                    g.DrawLines(pen, new[] { new PointF(x - s, y - s / 2), new PointF(x, y + s / 2), new PointF(x + s, y - s / 2) });
                g.SmoothingMode = SmoothingMode.Default;
            }

            private static void DrawButton(Graphics g, ToolStripItem item, bool on)
            {
                if (!on && !item.Selected && !item.Pressed) return;

                var area = new Rectangle(0, 0, item.Width - 1, item.Height - 1);
                int d = Ui.Px(8);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = new GraphicsPath())
                using (var back = new SolidBrush(item.Pressed ? Ui.ActiveHeader : Ui.ToolHover))
                using (var pen = new Pen(Ui.ActiveBorder))
                {
                    path.AddArc(area.Left, area.Top, d, d, 180, 90);
                    path.AddArc(area.Right - d, area.Top, d, d, 270, 90);
                    path.AddArc(area.Right - d, area.Bottom - d, d, d, 0, 90);
                    path.AddArc(area.Left, area.Bottom - d, d, d, 90, 90);
                    path.CloseFigure();
                    g.FillPath(back, path);
                    if (on) g.DrawPath(pen, path);
                }
                g.SmoothingMode = SmoothingMode.Default;
            }
        }
    }

    /// <summary>
    /// Diyagramın altındaki renkli şerit: "1..2" sırasında ne yapılacağını, sonrasında kurulan bağın yönünü söyler.
    /// Sonuç kendiliğinden kapanır; fare üstündeyken bekler.
    /// </summary>
    internal sealed class HintBar : Panel
    {
        private readonly Label text = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true };
        private readonly Button swap = NewButton("Swap", 70);
        private readonly Button close = NewButton("✕", 30);
        private readonly ToolTip tip = new ToolTip();
        private readonly Timer timer = new Timer { Interval = 1000 };
        private int secondsLeft;

        public HintBar()
        {
            Height = Ui.Px(34);
            BackColor = Ui.Accent;
            ForeColor = Color.White;
            Padding = new Padding(Ui.Px(10), Ui.Px(4), Ui.Px(6), Ui.Px(4));
            tip.SetToolTip(swap, "Swap master and detail");
            swap.FlatAppearance.BorderSize = 1;
            swap.FlatAppearance.BorderColor = Color.White;

            Controls.Add(text);
            Controls.Add(swap);
            Controls.Add(new Panel { Dock = DockStyle.Right, Width = Ui.Px(6) });
            Controls.Add(close);
            close.Click += (s, e) => CloseClick?.Invoke(this, EventArgs.Empty);
            timer.Tick += (s, e) =>
            {
                if (ClientRectangle.Contains(PointToClient(Cursor.Position))) return;
                if (--secondsLeft <= 0) CloseClick?.Invoke(this, EventArgs.Empty);
            };
        }

        public event EventHandler SwapClick { add => swap.Click += value; remove => swap.Click -= value; }

        public event EventHandler CloseClick;

        public void ShowHint(string message) => Display(message, false, false);

        public void ShowResult(string message, bool canSwap) => Display(message, canSwap, true);

        private void Display(string message, bool canSwap, bool closesItself)
        {
            text.Text = message;
            swap.Visible = canSwap;
            timer.Enabled = message != null && closesItself;
            secondsLeft = 8;
            Visible = message != null;
        }

        private static Button NewButton(string text, int width)
        {
            var button = new HintButton { Text = text, Dock = DockStyle.Right, Width = Ui.Px(width), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TabStop = false };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Ui.ActiveBorder;
            return button;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); tip.Dispose(); }
            base.Dispose(disposing);
        }

        /// <summary>Odağı almaz; tıklandıktan sonra klavye diyagramda kalır.</summary>
        private sealed class HintButton : Button
        {
            public HintButton() { SetStyle(ControlStyles.Selectable, false); }
        }
    }
}

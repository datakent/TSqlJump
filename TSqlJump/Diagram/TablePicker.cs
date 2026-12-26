#nullable disable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    /// <summary>
    /// Tablo arama alanı. Odak arama kutusunda kalır: yaz, ok tuşlarıyla seç, Enter ile ekle.
    /// Liste sırası sabittir; istenirse diyagramla FK bağı olan tablolar en üste alınır (varsayılan kapalı).
    /// </summary>
    internal sealed class TablePicker : UserControl
    {
        private readonly BufferedPanel searchPanel = new BufferedPanel();
        private readonly TextBox searchBox = new TextBox { BorderStyle = BorderStyle.None };
        private readonly TableListView list = new TableListView { Dock = DockStyle.Fill };
        private readonly CheckBox relatedFirst = new CheckBox { Text = "Related tables first", AutoSize = true };
        private readonly BusyBar busyBar = new BusyBar { Dock = DockStyle.Top, Height = Ui.Px(6) };
        private List<TableSummary> tables = new List<TableSummary>();

        public TablePicker()
        {
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9F);

            searchPanel.Dock = DockStyle.Top;
            searchPanel.Height = Ui.Px(72);
            searchPanel.BackColor = Color.White;
            searchPanel.Cursor = Cursors.IBeam;
            searchPanel.Paint += PaintSearch;
            searchPanel.MouseDown += (s, e) =>
            {
                if (searchBox.TextLength > 0 && e.X > SearchFrame.Right - Ui.Px(28)) searchBox.Clear();
                searchBox.Focus();
            };
            searchPanel.Resize += (s, e) => PlaceSearchBox();
            new Placeholder(searchBox, "Search tables");
            searchPanel.Controls.Add(searchBox);

            relatedFirst.Location = new Point(Ui.Px(12), Ui.Px(47));
            relatedFirst.ForeColor = Ui.Muted;
            relatedFirst.Cursor = Cursors.Default;
            relatedFirst.CheckedChanged += (s, e) =>
            {
                UpdateList(true);
                RelatedFirstChanged?.Invoke(this, EventArgs.Empty);
                searchBox.Focus();
            };
            searchPanel.Controls.Add(relatedFirst);

            searchBox.Font = new Font("Segoe UI", 10.5F);
            searchBox.TextChanged += (s, e) => { UpdateList(true); searchPanel.Invalidate(); };
            searchBox.GotFocus += (s, e) => searchPanel.Invalidate();
            searchBox.LostFocus += (s, e) => searchPanel.Invalidate();
            searchBox.KeyDown += OnSearchKeyDown;
            searchBox.MouseWheel += (s, e) => list.ScrollBy(-e.Delta);

            list.Chosen += table => Chosen?.Invoke(table);
            list.MenuRequested += (table, location) => MenuRequested?.Invoke(table, list, location);

            Controls.Add(list);
            Controls.Add(searchPanel);
            Controls.Add(busyBar);
        }

        /// <summary>Kullanıcı tabloyu diyagrama eklemek istedi.</summary>
        public event Action<TableName> Chosen;

        /// <summary>Listedeki bir tabloya sağ tıklandı.</summary>
        public event Action<TableName, Control, Point> MenuRequested;

        public event EventHandler RelatedFirstChanged;

        public bool RelatedFirst { get => relatedFirst.Checked; set => relatedFirst.Checked = value; }

        public IReadOnlyList<TableSummary> Tables => tables;

        /// <summary>Tablolar okunurken listenin üstünde ilerleme çubuğu, içinde açıklama görünür.</summary>
        public bool Busy
        {
            get => busyBar.Running;
            set { busyBar.Running = value; list.EmptyText = value ? "Reading tables…" : null; }
        }

        /// <summary>Tablonun diyagramdaki durumunu söyler.</summary>
        public Func<TableName, TableState> GetState { get; set; } = t => TableState.None;

        public void SetTables(List<TableSummary> newTables)
        {
            tables = newTables;
            UpdateList(true);
        }

        /// <summary>Diyagram değişince rozetleri ve önerileri tazeler.</summary>
        public void RefreshStates() => UpdateList(false);

        public void FocusSearch()
        {
            searchBox.Focus();
            searchBox.SelectAll();
        }

        private Rectangle SearchFrame => new Rectangle(Ui.Px(8), Ui.Px(8), searchPanel.Width - Ui.Px(17), Ui.Px(33));

        private void PlaceSearchBox()
        {
            Rectangle frame = SearchFrame;
            searchBox.SetBounds(frame.Left + Ui.Px(32), frame.Top + (frame.Height - searchBox.Height) / 2,
                Math.Max(Ui.Px(20), frame.Width - Ui.Px(62)), searchBox.Height);
        }

        private void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Down: list.MoveSelection(1); break;
                case Keys.Up: list.MoveSelection(-1); break;
                case Keys.PageDown: list.MoveSelection(8); break;
                case Keys.PageUp: list.MoveSelection(-8); break;
                case Keys.Escape: searchBox.Clear(); break;
                case Keys.Enter:
                    list.ChooseSelected();
                    searchBox.SelectAll();
                    break;
                default: return;
            }
            e.Handled = e.SuppressKeyPress = true;
        }

        private void UpdateList(bool resetSelection)
        {
            string[] terms = searchBox.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var entries = new List<TableListView.Entry>();

            List<TableListView.Entry> found = tables
                .Where(t => terms.All(term => Find(t.Name.ToString(), term) >= 0))
                .Select(t => new TableListView.Entry { Table = t, State = GetState(t.Name) }).ToList();

            if (terms.Length > 0)
            {
                // Adı aranan metinle başlayanlar önce
                entries.Add(new TableListView.Entry { Title = found.Count + (found.Count == 1 ? " MATCH" : " MATCHES") });
                entries.AddRange(found.OrderBy(x => Find(x.Table.Name.Name, terms[0]) == 0 ? 0 : 1));
            }
            else
            {
                List<TableListView.Entry> related = relatedFirst.Checked
                    ? found.Where(x => x.State == TableState.Related).ToList() : new List<TableListView.Entry>();
                if (related.Count > 0)
                {
                    entries.Add(new TableListView.Entry { Title = "RELATED TO THE DIAGRAM" });
                    entries.AddRange(related);
                }

                foreach (var group in found.Except(related).GroupBy(x => x.Table.Name.Schema))
                {
                    entries.Add(new TableListView.Entry { Title = group.Key + "  ·  " + group.Count() });
                    entries.AddRange(group);
                }
            }

            list.SetEntries(entries, terms, resetSelection);
        }

        internal static int Find(string text, string term)
        {
            int index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            return index >= 0 ? index : text.IndexOf(term, StringComparison.CurrentCultureIgnoreCase);
        }

        private void PaintSearch(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle frame = SearchFrame;

            using (GraphicsPath path = TableListView.Rounded(frame, Ui.Px(8)))
            using (var pen = new Pen(searchBox.Focused ? Ui.ActiveBorder : Ui.Border, searchBox.Focused ? Ui.Px(2) : 1))
                g.DrawPath(pen, path);

            float s = Ui.Px(100) / 100f, x = frame.Left + 10 * s, y = frame.Top + 9 * s;
            using (var pen = new Pen(Ui.Accent, 1.8f * s))
            {
                g.DrawEllipse(pen, x, y, 10 * s, 10 * s);
                g.DrawLine(pen, x + 9 * s, y + 9 * s, x + 14 * s, y + 14 * s);

                if (searchBox.TextLength > 0)
                {
                    float cx = frame.Right - 15 * s, cy = frame.Top + frame.Height / 2f;
                    pen.Color = Ui.Muted;
                    g.DrawLine(pen, cx - 4 * s, cy - 4 * s, cx + 4 * s, cy + 4 * s);
                    g.DrawLine(pen, cx + 4 * s, cy - 4 * s, cx - 4 * s, cy + 4 * s);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) searchBox.Font.Dispose();
            base.Dispose(disposing);
        }
    }

    public enum TableState { None, Related, OnDiagram }

    /// <summary>Arama sonuçlarını kart biçiminde çizen liste. Yalnızca görünen satırlar çizilir.</summary>
    internal sealed class TableListView : Panel
    {
        internal sealed class Entry
        {
            public string Title;         // doluysa grup başlığı
            public TableSummary Table;
            public TableState State;
            public int Top, Height;
        }

        private static readonly Color[] Palette =
        {
            Color.FromArgb(20, 130, 126), Color.FromArgb(74, 98, 180), Color.FromArgb(176, 96, 0),
            Color.FromArgb(140, 70, 150), Color.FromArgb(60, 130, 60), Color.FromArgb(180, 60, 80)
        };

        private readonly Font bold;
        private readonly Font small;
        private List<Entry> entries = new List<Entry>();
        private List<string> schemas = new List<string>();
        private string[] terms = new string[0];
        private Entry selected, hovered, pressed;
        private Point pressedAt;

        public TableListView()
        {
            AutoScroll = true;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.White;
            bold = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            small = new Font("Segoe UI", 8F);
        }

        public event Action<TableName> Chosen;
        public event Action<TableName, Point> MenuRequested;

        /// <summary>Liste boşken ortasında yazan metin.</summary>
        public string EmptyText { get => emptyText; set { emptyText = value; Invalidate(); } }
        private string emptyText;

        public void SetEntries(List<Entry> newEntries, string[] newTerms, bool resetSelection)
        {
            string keep = resetSelection ? null : selected?.Table.Name.ToString();
            entries = newEntries;
            terms = newTerms;
            hovered = pressed = null;
            foreach (string schema in entries.Where(e => e.Table != null).Select(e => e.Table.Name.Schema).Distinct())
                if (!schemas.Contains(schema)) schemas.Add(schema);

            int y = 0;
            foreach (Entry entry in entries)
            {
                entry.Top = y;
                entry.Height = Ui.Px(entry.Table == null ? 28 : 48);
                y += entry.Height;
            }

            selected = entries.FirstOrDefault(e => e.Table != null && e.Table.Name.ToString() == keep)
                ?? entries.FirstOrDefault(e => e.Table != null);
            AutoScrollMinSize = new Size(0, y + Ui.Px(6));
            if (resetSelection) AutoScrollPosition = Point.Empty;
            Invalidate();
        }

        public void MoveSelection(int step)
        {
            List<Entry> items = entries.Where(e => e.Table != null).ToList();
            if (items.Count == 0) return;

            int index = Math.Max(0, Math.Min(items.Count - 1, items.IndexOf(selected) + step));
            selected = items[index];

            int top = -AutoScrollPosition.Y;
            int first = index == 0 ? 0 : selected.Top;      // ilk satırda grup başlığı da görünsün
            if (first < top) AutoScrollPosition = new Point(0, first);
            else if (selected.Top + selected.Height > top + ClientSize.Height)
                AutoScrollPosition = new Point(0, selected.Top + selected.Height - ClientSize.Height);
            Invalidate();
        }

        public void ScrollBy(int pixels)
        {
            AutoScrollPosition = new Point(0, Math.Max(0, -AutoScrollPosition.Y + pixels));
            Invalidate();
        }

        public void ChooseSelected()
        {
            if (selected != null) Chosen?.Invoke(selected.Table.Name);
        }

        private Entry HitTest(Point p)
        {
            int y = p.Y - AutoScrollPosition.Y;
            return entries.FirstOrDefault(e => e.Table != null && y >= e.Top && y < e.Top + e.Height);
        }

        private Rectangle AddButton(Rectangle row) =>
            new Rectangle(row.Right - Ui.Px(34), row.Top + (row.Height - Ui.Px(24)) / 2, Ui.Px(24), Ui.Px(24));

        private Rectangle RowBounds(Entry entry) =>
            new Rectangle(0, entry.Top + AutoScrollPosition.Y, DisplayRectangle.Width, entry.Height);

        // ---------- Fare ----------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Entry hit = HitTest(e.Location);
            if (hit == null || (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right)) return;

            selected = hit;
            Invalidate();
            if (e.Button == MouseButtons.Right) return;
            if (e.Clicks == 2 || AddButton(RowBounds(hit)).Contains(e.Location))
            {
                pressed = null;
                Chosen?.Invoke(hit.Table.Name);
                return;
            }
            pressed = hit;
            pressedAt = e.Location;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            pressed = null;
            Entry hit = e.Button == MouseButtons.Right ? HitTest(e.Location) : null;
            if (hit != null && hit == selected) MenuRequested?.Invoke(hit.Table.Name, e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (pressed != null && e.Button == MouseButtons.Left)
            {
                Size drag = SystemInformation.DragSize;
                if (Math.Abs(e.X - pressedAt.X) <= drag.Width && Math.Abs(e.Y - pressedAt.Y) <= drag.Height) return;
                TableName name = pressed.Table.Name;
                pressed = null;
                DoDragDrop(new DataObject(typeof(TableName).FullName, name), DragDropEffects.Copy);
                return;
            }

            Entry hit = HitTest(e.Location);
            Cursor = hit != null && AddButton(RowBounds(hit)).Contains(e.Location) ? Cursors.Hand : Cursors.Default;
            if (hit == hovered) return;
            hovered = hit;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = null;
            Invalidate();
        }

        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }

        // ---------- Çizim ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            foreach (Entry entry in entries)
            {
                Rectangle row = RowBounds(entry);
                if (row.Bottom < 0) continue;
                if (row.Top > ClientSize.Height) break;
                if (entry.Table == null) PaintTitle(g, entry, row); else PaintTable(g, entry, row);
            }

            string message = entries.Count == 0 ? emptyText : entries.All(x => x.Table == null) ? "No table matches." : null;
            if (message != null)
                TextRenderer.DrawText(g, message, Font, new Rectangle(0, Ui.Px(40), ClientSize.Width, Ui.Px(30)), Ui.Muted,
                    TextFormatFlags.HorizontalCenter);
        }

        private void PaintTitle(Graphics g, Entry entry, Rectangle row)
        {
            TextRenderer.DrawText(g, entry.Title, small, new Rectangle(row.Left + Ui.Px(12), row.Top, row.Width - Ui.Px(16), row.Height - Ui.Px(4)),
                Ui.Muted, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        private void PaintTable(Graphics g, Entry entry, Rectangle row)
        {
            var card = new Rectangle(row.Left + Ui.Px(6), row.Top + Ui.Px(2), row.Width - Ui.Px(13), row.Height - Ui.Px(4));

            if (entry == selected || entry == hovered)
            {
                using (GraphicsPath path = Rounded(card, Ui.Px(7)))
                using (var back = new SolidBrush(entry == selected ? Color.FromArgb(222, 243, 242) : Color.FromArgb(243, 246, 247)))
                {
                    g.FillPath(back, path);
                    if (entry == selected)
                        using (var pen = new Pen(Ui.ActiveHeader)) g.DrawPath(pen, path);
                }
            }

            Color color = Palette[Math.Max(0, schemas.IndexOf(entry.Table.Name.Schema)) % Palette.Length];
            PaintIcon(g, new Rectangle(card.Left + Ui.Px(8), card.Top + (card.Height - Ui.Px(28)) / 2, Ui.Px(28), Ui.Px(28)), color, entry.Table.IsTree);

            Rectangle button = AddButton(row);
            int left = card.Left + Ui.Px(44), width = button.Left - Ui.Px(4) - left;
            PaintName(g, entry.Table.Name.ToString(), new Rectangle(left, card.Top + Ui.Px(4), width, Ui.Px(20)));

            string info = Short(entry.Table.Rows) + (entry.Table.Rows == 1 ? " row" : " rows") + "  ·  " + entry.Table.Columns + " cols" +
                (entry.Table.Relations == 0 ? "" : "  ·  " + entry.Table.Relations + " FK") + (entry.Table.IsTree ? "  ·  tree" : "");
            TextRenderer.DrawText(g, info, small, new Rectangle(left, card.Top + Ui.Px(23), width, Ui.Px(17)), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            if (entry.State == TableState.OnDiagram) PaintCheck(g, button);
            else if (entry == hovered || entry == selected) PaintPlus(g, button);
        }

        private void PaintName(Graphics g, string name, Rectangle area)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

            using (var mark = new SolidBrush(Color.FromArgb(255, 232, 140)))
                foreach (string term in terms)
                {
                    int index = TablePicker.Find(name, term);
                    if (index < 0) continue;
                    int start = index == 0 ? 0 : TextRenderer.MeasureText(g, name.Substring(0, index), bold, Size.Empty, flags).Width;
                    int end = TextRenderer.MeasureText(g, name.Substring(0, Math.Min(name.Length, index + term.Length)), bold, Size.Empty, flags).Width;
                    start = Math.Min(start, area.Width);
                    end = Math.Min(end, area.Width);
                    if (end > start) g.FillRectangle(mark, area.Left + start, area.Top + Ui.Px(2), end - start, area.Height - Ui.Px(3));
                }

            TextRenderer.DrawText(g, name, bold, area, Color.FromArgb(40, 50, 60), flags | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private static void PaintIcon(Graphics g, Rectangle r, Color color, bool tree)
        {
            using (GraphicsPath path = Rounded(r, Ui.Px(6)))
            using (var back = new SolidBrush(Color.FromArgb(34, color)))
                g.FillPath(back, path);

            float s = r.Width / 28f;
            using (var pen = new Pen(color, 1.5f * s))
            using (var brush = new SolidBrush(color))
            {
                if (tree)
                {
                    g.FillRectangle(brush, r.Left + 7 * s, r.Top + 6 * s, 6 * s, 5 * s);
                    g.DrawLines(pen, new[] { new PointF(r.Left + 10 * s, r.Top + 11 * s), new PointF(r.Left + 10 * s, r.Top + 20.5f * s), new PointF(r.Left + 15 * s, r.Top + 20.5f * s) });
                    g.DrawLine(pen, r.Left + 10 * s, r.Top + 14.5f * s, r.Left + 15 * s, r.Top + 14.5f * s);
                    g.DrawRectangle(pen, r.Left + 15 * s, r.Top + 12.5f * s, 6 * s, 4 * s);
                    g.DrawRectangle(pen, r.Left + 15 * s, r.Top + 18.5f * s, 6 * s, 4 * s);
                }
                else
                {
                    g.FillRectangle(brush, r.Left + 6 * s, r.Top + 7 * s, 16 * s, 4 * s);
                    g.DrawRectangle(pen, r.Left + 6 * s, r.Top + 7 * s, 16 * s, 14 * s);
                    g.DrawLine(pen, r.Left + 6 * s, r.Top + 16 * s, r.Left + 22 * s, r.Top + 16 * s);
                    g.DrawLine(pen, r.Left + 12 * s, r.Top + 11 * s, r.Left + 12 * s, r.Top + 21 * s);
                }
            }
        }

        private static void PaintPlus(Graphics g, Rectangle r)
        {
            using (var brush = new SolidBrush(Ui.Accent)) g.FillEllipse(brush, r);
            float cx = r.Left + r.Width / 2f, cy = r.Top + r.Height / 2f, a = r.Width / 4.5f;
            using (var pen = new Pen(Color.White, r.Width / 11f))
            {
                g.DrawLine(pen, cx - a, cy, cx + a, cy);
                g.DrawLine(pen, cx, cy - a, cx, cy + a);
            }
        }

        private static void PaintCheck(Graphics g, Rectangle r)
        {
            float s = r.Width / 24f;
            using (var pen = new Pen(Ui.Accent, 2.2f * s))
                g.DrawLines(pen, new[] { new PointF(r.Left + 6 * s, r.Top + 12 * s), new PointF(r.Left + 10.5f * s, r.Top + 16.5f * s), new PointF(r.Left + 18 * s, r.Top + 8 * s) });
        }

        internal static GraphicsPath Rounded(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static string Short(long count) =>
            count >= 1000000000 ? (count / 1e9).ToString("0.#") + "B"
            : count >= 1000000 ? (count / 1e6).ToString("0.#") + "M"
            : count >= 10000 ? (count / 1e3).ToString("0.#") + "K" : count.ToString("N0");

        protected override void Dispose(bool disposing)
        {
            if (disposing) { bold.Dispose(); small.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

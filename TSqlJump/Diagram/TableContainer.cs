#nullable disable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace TSqlJump.Diagram
{
    /// <summary>Diyagramdaki iki container arasındaki bağ.</summary>
    public sealed class Relation
    {
        public ForeignKeyInfo ForeignKey { get; set; }
        public TableContainer Parent { get; set; }
        public TableContainer Child { get; set; }

        public JoinMode Join { get; set; }

        /// <summary>Detay şu an bu bağ üzerinden mi süzülüyor?</summary>
        public bool IsActive => Child.Driver == this;

        public override string ToString() => ForeignKey.Parent + " → " + ForeignKey.Child;
    }

    public sealed class RowChangedEventArgs : EventArgs
    {
        public bool ByUser { get; set; }
        public bool DifferentRow { get; set; }

        /// <summary>Satır aynı, yalnızca bu kolonları kaydedildi; null ise satır değişti ya da yüklendi.</summary>
        public ICollection<string> ChangedColumns { get; set; }
    }

    /// <summary>Bir tablonun sayfalı, süzülebilir penceresi. Kilidi açılana kadar salt okunurdur.</summary>
    public sealed partial class TableContainer : UserControl
    {
        private const int ChildPageSize = 100;    // ağaçta bir düğüm açılınca tek seferde gelen alt kayıt
        private const int BranchLimit = 1000;     // "Expand branch" en fazla bu kadar satır yükler
        private const int MaxPageSize = 1000;

        private sealed class Node
        {
            public object[] Values;     // veritabanından gelen değerler
            public RowEdit Edit;        // kaydedilmemiş değişiklikler; yoksa null
            public Node Parent;
            public int Level;
            public bool HasChildren;
            public bool Expanded;
            public bool Loading;
            public bool IsCycle;
            public bool IsOrphan;       // Right: master'ı olmayan detay
            public bool IsMore;         // "devamını yükle" satırı
            public int ChildOffset;     // IsMore satırının kaldığı yer
        }

        private readonly Func<DbConnection> connectionFactory;
        private readonly List<ForeignKeyInfo> selfReferences;

        private readonly BufferedPanel header = new BufferedPanel();
        private readonly BufferedPanel footer = new BufferedPanel();
        private readonly Panel filterBar = new Panel();
        private readonly Panel body = new Panel();
        private readonly TextBox filterBox = new TextBox();
        private readonly Label message = new Label();
        private readonly BufferedGrid grid = new BufferedGrid();
        private readonly BufferedGrid record = new BufferedGrid();
        private readonly ComboBox pageSizeBox = new ComboBox();
        private readonly Label position = new Label();
        private readonly Label topLabel = new Label
        {
            Text = "Top", AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent
        };
        private readonly GlyphButton columnsButton = new GlyphButton(Glyph.Columns);
        private readonly GlyphButton viewButton = new GlyphButton(Glyph.View);
        private readonly GlyphButton relatedButton = new GlyphButton(Glyph.Related);
        private readonly GlyphButton maximizeButton = new GlyphButton(Glyph.Maximize);
        private readonly GlyphButton closeButton = new GlyphButton(Glyph.Close);
        private readonly GlyphButton clearFilterButton = new GlyphButton(Glyph.ClearFilter);
        private readonly GlyphButton firstButton = new GlyphButton(Glyph.First);
        private readonly GlyphButton previousButton = new GlyphButton(Glyph.Previous);
        private readonly GlyphButton nextButton = new GlyphButton(Glyph.Next);
        private readonly GlyphButton lastButton = new GlyphButton(Glyph.Last);
        private readonly GlyphButton refreshButton = new GlyphButton(Glyph.Refresh);
        private readonly ToolTip tips = new ToolTip();
        private readonly Timer rowTimer = new Timer { Interval = 180 };

        private ForeignKeyInfo tree;          // null: düz liste
        private bool recordMode;
        private string appliedFilter = "";
        private ColumnInfo sortColumn;
        private bool sortDescending;
        private int pageSize = 10;
        private long offset;
        private long? total;
        private bool hasMore;
        private int generation;
        private TableQuery currentQuery;
        private bool filling;
        private bool clicked;
        private Node notifiedNode;
        private bool active;
        private Point dragStart;
        private bool dragging;

        public TableContainer(TableInfo table, IEnumerable<ForeignKeyInfo> foreignKeys, Func<DbConnection> connectionFactory, DiagramOptions options)
        {
            Table = table;
            this.connectionFactory = connectionFactory;
            this.options = options;
            selfReferences = foreignKeys
                .Where(f => f.IsSelfReference && f.Parent.Is(table.Schema, table.Name)).ToList();
            tree = selfReferences.FirstOrDefault();

            BuildControls();
            BuildColumns();
            ApplyLook();
            UpdateFooter();
        }

        public TableInfo Table { get; }

        /// <summary>Bu gridi süzen bağ. null ise tablo kendi başına listelenir.</summary>
        public Relation Driver { get; private set; }

        /// <summary>Inner / Right bağlar: bu tabloda yalnızca bu detaylarda kaydı olan satırlar görünür.</summary>
        public List<ForeignKeyInfo> RequiredDetails { get; } = new List<ForeignKeyInfo>();

        public event EventHandler<RowChangedEventArgs> RowChanged;
        public event EventHandler Activated;
        public event EventHandler CloseRequested;
        public event EventHandler RelatedRequested;
        public event EventHandler MaximizeRequested;

        /// <summary>Başlık çubuğuna sağ tıklandı; nokta verilen kontrole göredir.</summary>
        internal event Action<Control, Point> TitleMenuRequested;

        /// <summary>"1..2" seçimi sırasında kullanıcı bir kolona tıkladı.</summary>
        internal event Action<ColumnInfo> ColumnPicked;

        /// <summary>Tam ekrandayken dönülecek yer ve boyut (kaydırmadan bağımsız); değilse null.</summary>
        public Rectangle? NormalBounds { get; private set; }

        public bool IsMaximized => NormalBounds.HasValue;

        public void SetMaximized(Rectangle? normalBounds)
        {
            NormalBounds = normalBounds;
            maximizeButton.Glyph = IsMaximized ? Glyph.Restore : Glyph.Maximize;
            tips.SetToolTip(maximizeButton, IsMaximized ? "Restore" : "Full size");
            header.Cursor = IsMaximized ? Cursors.Default : Cursors.SizeAll;
            footer.Invalidate();
        }

        public Control RelatedAnchor => relatedButton;

        /// <summary>Açıkken kolon başlığına ya da hücresine tıklamak sıralamaz, kolonu bağ için seçer.</summary>
        internal bool Picking
        {
            get => picking;
            set
            {
                picking = value;
                grid.AllowUserToOrderColumns = !value;
                grid.Cursor = record.Cursor = value ? Cursors.Cross : Cursors.Default;
            }
        }
        private bool picking;

        /// <summary>Seçilen ilk kolonu renklendirir; null rengi kaldırır.</summary>
        internal void MarkPicked(ColumnInfo column)
        {
            foreach (DataGridViewColumn c in grid.Columns)
            {
                bool marked = column != null && Table.Columns[c.Index] == column;
                c.HeaderCell.Style.BackColor = c.HeaderCell.Style.SelectionBackColor = marked ? Ui.Accent : Color.Empty;
                c.HeaderCell.Style.ForeColor = c.HeaderCell.Style.SelectionForeColor = marked ? Color.White : Color.Empty;
                c.DefaultCellStyle.BackColor = marked ? Ui.Picked : Color.Empty;
            }
            grid.Invalidate();
        }

        public bool Active
        {
            get => active;
            set
            {
                if (active == value) return;
                active = value;
                BackColor = value ? Ui.ActiveBorder : Ui.Border;
                header.BackColor = footer.BackColor = value ? Ui.ActiveHeader : Ui.Header;
                header.Invalidate();
                footer.Invalidate();
            }
        }

        public void SetDriver(Relation relation)
        {
            Driver = relation;
            header.Invalidate();
        }

        /// <summary>Seçili kaydın kolon değeri; seçili kayıt yoksa false.</summary>
        public bool TryGetCurrentValue(string column, out object value)
        {
            Node node = CurrentNode;
            value = node?.Values[Table.IndexOf(column)];
            return node != null;
        }

        // ---------- Yükleme ----------

        public void Reload() => LoadPage(offset, CurrentNode?.Values);

        public void LoadFirstPage() => LoadPage(0, null);

        /// <param name="keepRow">Yüklemeden sonra yeniden seçilecek satır (PK ile bulunur).</param>
        /// <param name="selectLast">Kayıt görünümünde geri giderken önceki sayfanın son kaydını seçer.</param>
        private async void LoadPage(long newOffset, object[] keepRow, bool selectLast = false)
        {
            CloseEditor(true);
            int mine = ++generation;
            currentQuery?.Cancel();
            currentQuery = null;
            rowTimer.Stop();
            ShowMessage(null);

            QueryScope scope = GetScope();
            if (scope.IsEmpty)
            {
                // Master tarafta seçili kayıt yok: gösterilecek detay da yok.
                total = 0;
                Fill(new PageResult(), 0, null, false);
                return;
            }

            TableQuery query;
            try
            {
                query = new TableQuery(Table, appliedFilter, scope, sortColumn, sortDescending, tree);
            }
            catch (FilterException ex)
            {
                ShowMessage(ex.Message);
                return;
            }

            currentQuery = query;
            SetBusy(true);

            try
            {
                int size = pageSize;
                PageResult page = await Task.Run(() => query.ReadPage(connectionFactory, newOffset, size));
                if (mine != generation || IsDisposed) return;

                // Kayıtlar bu arada azaldıysa boş sayfada kalma.
                if (page.Rows.Count == 0 && newOffset > 0)
                {
                    LoadPage(Math.Max(0, newOffset - size), null, selectLast);
                    return;
                }

                bool known = !page.HasMore;
                total = known ? newOffset + page.Rows.Count : (long?)null;
                Fill(page, newOffset, keepRow, selectLast);
                SetBusy(false);

                if (!known)
                {
                    long count = await Task.Run(() => query.ReadCount(connectionFactory));
                    if (mine != generation || IsDisposed) return;
                    total = count;
                    UpdateFooter();
                }
            }
            catch (Exception ex)
            {
                if (mine != generation || IsDisposed) return;

                if (currentQuery == query && total == null && grid.Rows.Count > 0 && offset == newOffset && !UseWaitCursor)
                {
                    // Satırlar geldi, yalnızca toplam sayılamadı.
                    ShowMessage("Row count failed: " + ex.Message);
                    return;
                }

                SetBusy(false);
                total = 0;
                Fill(new PageResult(), 0, null, false);
                ShowMessage(ex.Message);
            }
        }

        private QueryScope GetScope()
        {
            var scope = new QueryScope();
            scope.RequiredDetails.AddRange(RequiredDetails);
            if (Driver == null) return scope;

            scope.Master = Driver.ForeignKey;
            scope.IncludeOrphans = Driver.Join == JoinMode.Right;

            var values = new List<object>();
            foreach (string column in Driver.ForeignKey.ParentColumns)
            {
                if (!Driver.Parent.TryGetCurrentValue(column, out object value) || value == null) return scope;
                values.Add(value);
            }
            scope.MasterValues = values;
            return scope;
        }

        private bool IsOrphan(object[] row)
        {
            if (Driver == null || Driver.Join != JoinMode.Right) return false;

            ForeignKeyInfo fk = Driver.ForeignKey;
            for (int i = 0; i < fk.ChildColumns.Count; i++)
            {
                object own = row[Table.IndexOf(fk.ChildColumns[i])];
                if (own == null || !Driver.Parent.TryGetCurrentValue(fk.ParentColumns[i], out object master) || master == null) return true;

                // Yapay bağda tipler farklı olabilir (int / smallint, char / varchar); SQL gibi karşılaştır.
                string a = Convert.ToString(own is byte[] x ? BitConverter.ToString(x) : own, CultureInfo.InvariantCulture).TrimEnd();
                string b = Convert.ToString(master is byte[] y ? BitConverter.ToString(y) : master, CultureInfo.InvariantCulture).TrimEnd();
                bool same = decimal.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal m) &&
                            decimal.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal n)
                    ? m == n : string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);
                if (!same) return true;
            }
            return false;
        }

        private void Fill(PageResult page, long newOffset, object[] keepRow, bool selectLast)
        {
            CloseEditor(true);      // yükleme sürerken açılmış olabilir
            offset = newOffset;
            hasMore = page.HasMore;
            filling = true;
            try
            {
                grid.Rows.Clear();
                for (int i = 0; i < page.Rows.Count; i++)
                    InsertNode(grid.Rows.Count, new Node
                    {
                        Values = page.Rows[i], HasChildren = page.HasChildren[i], IsOrphan = IsOrphan(page.Rows[i])
                    });

                int select = selectLast ? grid.Rows.Count - 1 : 0;
                if (keepRow != null)
                    for (int i = 0; i < grid.Rows.Count; i++)
                        if (TableWriter.SameKey(Table, NodeAt(i).Values, keepRow)) { select = i; break; }

                Renumber();
                SelectRow(select);
            }
            finally { filling = false; }

            UpdateFooter();
            ShowRecord();
            Notify(false);

            if (!SettleAfterLoad) return;
            SettleAfterLoad = false;
            Width++;
            Width--;
        }

        /// <summary>
        /// İlk yüklemeden sonra genişliği bir an değiştirir. Topluca eklenen tabloların kaydırma çubuğu
        /// SSMS içinde ancak boyut değişince düzeliyordu.
        /// </summary>
        internal bool SettleAfterLoad { get; set; }

        private void SetBusy(bool busy)
        {
            UseWaitCursor = busy;
            refreshButton.Enabled = !busy;
        }

        private void ShowMessage(string text)
        {
            message.Text = text ?? "";
            message.Visible = !string.IsNullOrEmpty(text);
            tips.SetToolTip(message, text);
        }

        // ---------- Satırlar ve ağaç ----------

        private Node NodeAt(int index) => index >= 0 && index < grid.Rows.Count ? grid.Rows[index].Tag as Node : null;

        private Node CurrentNode
        {
            get
            {
                Node node = grid.CurrentCell == null ? null : NodeAt(grid.CurrentCell.RowIndex);
                return node == null || node.IsMore ? null : node;
            }
        }

        private int IndexOf(Node node)
        {
            for (int i = 0; i < grid.Rows.Count; i++)
                if (grid.Rows[i].Tag == node) return i;
            return -1;
        }

        private void InsertNode(int index, Node node)
        {
            if (!node.IsMore && edits.Count > 0) node.Edit = FindEdit(node.Values);
            var row = new DataGridViewRow { Tag = node, Height = grid.RowTemplate.Height };
            row.CreateCells(grid, node.IsMore ? new object[Table.Columns.Count] : node.Values);
            grid.Rows.Insert(index, row);
        }

        private void Renumber()
        {
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                Node node = NodeAt(i);
                // Listede sıra numarası, ağaçta basamak numarası.
                grid.Rows[i].HeaderCell.Value = node.IsMore ? "" : (tree == null ? offset + i + 1 : node.Level + 1).ToString();
            }
        }

        private DataGridViewColumn FirstVisibleColumn =>
            grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).OrderBy(c => c.DisplayIndex).FirstOrDefault();

        private void SelectRow(int index)
        {
            DataGridViewColumn column = FirstVisibleColumn;
            if (index < 0 || index >= grid.Rows.Count || column == null) return;

            int current = grid.CurrentCell != null && grid.Columns[grid.CurrentCell.ColumnIndex].Visible
                ? grid.CurrentCell.ColumnIndex : column.Index;
            grid.CurrentCell = grid.Rows[index].Cells[current];
            grid.ClearSelection();
            grid.Rows[index].Selected = true;
        }

        private void Toggle(Node node)
        {
            if (node.Loading) return;
            if (node.IsMore) LoadMore(node);
            else if (node.Expanded) Collapse(node);
            else if (node.HasChildren) _ = ExpandAsync(node, 0);
        }

        private async void LoadMore(Node more)
        {
            Node parent = more.Parent;
            if (parent.Loading) return;
            await ExpandAsync(parent, more.ChildOffset);
        }

        private async Task<bool> ExpandAsync(Node node, int childOffset)
        {
            if (tree == null || node.Loading) return false;

            int mine = generation;
            node.Loading = true;
            TableQuery query = TableQuery.ForChildren(Table, tree, node.Values, sortColumn, sortDescending);

            try
            {
                PageResult page = await Task.Run(() => query.ReadPage(connectionFactory, childOffset, ChildPageSize));
                if (mine != generation || IsDisposed) return false;

                CloseEditor(true);
                int index = IndexOf(node);
                if (index < 0) return false;

                filling = true;
                try
                {
                    int insertAt = EndOfBranch(index);
                    bool onMore = false;
                    if (childOffset > 0 && NodeAt(insertAt - 1).IsMore && NodeAt(insertAt - 1).Parent == node)
                    {
                        insertAt--;
                        onMore = grid.CurrentCell != null && grid.CurrentCell.RowIndex == insertAt;
                        if (onMore) SelectRow(index);
                        grid.Rows.RemoveAt(insertAt);
                    }

                    int first = insertAt;
                    for (int i = 0; i < page.Rows.Count; i++)
                    {
                        bool cycle = IsAncestor(node, page.Rows[i]);
                        InsertNode(insertAt++, new Node
                        {
                            Values = page.Rows[i],
                            Parent = node,
                            Level = node.Level + 1,
                            IsCycle = cycle,
                            HasChildren = page.HasChildren[i] && !cycle
                        });
                    }

                    if (page.HasMore)
                        InsertNode(insertAt, new Node
                        {
                            IsMore = true, Parent = node, Level = node.Level + 1,
                            ChildOffset = childOffset + page.Rows.Count
                        });

                    if (onMore) SelectRow(first);
                    WidenTreeColumn(node.Level + 1);
                    node.Expanded = true;
                    node.HasChildren = childOffset > 0 || page.Rows.Count > 0;
                    Renumber();
                }
                finally { filling = false; }

                grid.Invalidate();
                UpdateFooter();
                if (CurrentNode != notifiedNode) { ShowRecord(); QueueNotify(); }
                return true;
            }
            catch (Exception ex)
            {
                if (mine == generation && !IsDisposed) ShowMessage(ex.Message);
                return false;
            }
            finally { node.Loading = false; }
        }

        /// <summary>Derin basamaklarda girinti, kolonun dışına taşmasın.</summary>
        private void WidenTreeColumn(int level)
        {
            DataGridViewColumn column = FirstVisibleColumn;
            int needed = Ui.Px(6) + level * Ui.Px(18) + GridPx(80);
            if (column.Width < needed) column.Width = Math.Min(needed, Ui.Px(1200));
        }

        private async void ExpandBranch(Node root)
        {
            int start = grid.Rows.Count;
            var queue = new Queue<Node>();
            queue.Enqueue(root);
            SetBusy(true);
            int mine = generation;

            while (queue.Count > 0)
            {
                if (grid.Rows.Count - start >= BranchLimit)
                {
                    ShowMessage("Stopped after " + BranchLimit + " rows. Expand the remaining nodes one by one.");
                    break;
                }

                Node node = queue.Dequeue();
                if (node.HasChildren && !node.Expanded && !await ExpandAsync(node, 0)) break;

                int index = IndexOf(node);
                if (index < 0) break;
                int end = EndOfBranch(index);
                for (int i = index + 1; i < end; i++)
                    if (NodeAt(i).Parent == node && NodeAt(i).HasChildren) queue.Enqueue(NodeAt(i));
            }

            if (mine == generation && !IsDisposed) SetBusy(false);
        }

        private void Collapse(Node node)
        {
            CloseEditor(true);
            int index = IndexOf(node), end = EndOfBranch(index);
            filling = true;
            try
            {
                if (grid.CurrentCell != null && grid.CurrentCell.RowIndex > index && grid.CurrentCell.RowIndex < end)
                    SelectRow(index);
                for (int i = end - 1; i > index; i--)
                    grid.Rows.RemoveAt(i);
                node.Expanded = false;
                Renumber();
            }
            finally { filling = false; }

            grid.Invalidate();
            UpdateFooter();
            if (CurrentNode != notifiedNode) { ShowRecord(); QueueNotify(); }
        }

        private int EndOfBranch(int index)
        {
            int level = NodeAt(index).Level, end = index + 1;
            while (end < grid.Rows.Count && NodeAt(end).Level > level) end++;
            return end;
        }

        /// <summary>Veride döngü varsa (A → B → A) ağaç sonsuza kadar açılmasın.</summary>
        private bool IsAncestor(Node node, object[] values)
        {
            for (; node != null; node = node.Parent)
                if (tree.ParentColumns.All(c => TableWriter.SameValue(node.Values[Table.IndexOf(c)], values[Table.IndexOf(c)])))
                    return true;
            return false;
        }

        // ---------- Satır değişimi ----------

        private void QueueNotify()
        {
            rowTimer.Stop();
            rowTimer.Start();
        }

        private void Notify(bool byUser)
        {
            rowTimer.Stop();
            Node node = CurrentNode;
            var args = new RowChangedEventArgs { ByUser = byUser, DifferentRow = !byUser || node != notifiedNode };
            notifiedNode = node;
            clicked = false;
            RowChanged?.Invoke(this, args);
        }

        // ---------- Kayıt görünümü ----------

        private void SetView(ForeignKeyInfo newTree, bool showRecord)
        {
            CloseEditor(true);
            bool reload = newTree != tree;
            tree = newTree;
            recordMode = showRecord;
            record.Visible = showRecord;
            if (showRecord) record.BringToFront(); else grid.BringToFront();
            if (reload) LoadFirstPage();
            else { ShowRecord(); UpdateFooter(); }
        }

        /// <summary>FK'sı olmayan ağaç tablolar için kullanıcının tanımladığı üst-alt bağı.</summary>
        public void AddTree(ForeignKeyInfo definition, bool show)
        {
            if (!selfReferences.Any(f => f.HasSameColumns(definition))) selfReferences.Add(definition);
            if (show) SetView(selfReferences.First(f => f.HasSameColumns(definition)), false);
        }

        /// <summary>Kullanıcının tanımladığı ağaçta üst ile altın yerini değiştirir.</summary>
        internal void ReverseTree(ForeignKeyInfo definition)
        {
            if (selfReferences.RemoveAll(f => f.IsVirtual && f.HasSameColumns(definition)) > 0)
                AddTree(definition.Reverse(), true);
        }

        private void RemoveTree(ForeignKeyInfo definition)
        {
            selfReferences.Remove(definition);
            if (tree == definition) SetView(null, recordMode);
        }

        private void ShowRecord()
        {
            if (!recordMode) return;

            int scroll = record.FirstDisplayedScrollingRowIndex;
            object current = record.CurrentRow?.Tag;
            record.Rows.Clear();
            Node node = CurrentNode;
            if (node == null) return;

            for (int i = 0; i < Table.Columns.Count; i++)
            {
                if (!grid.Columns[i].Visible) continue;
                ColumnInfo column = Table.Columns[i];
                int r = record.Rows.Add((column.IsNullable ? "" : "* ") + column.Name, ValueOf(node, i), column.TypeDisplay);
                record.Rows[r].Tag = column;
                if (column == current) record.CurrentCell = record.Rows[r].Cells[1];
            }

            if (scroll > 0 && scroll < record.Rows.Count)
                record.FirstDisplayedScrollingRowIndex = scroll;
        }

        private void MoveBy(int direction)
        {
            if (!recordMode)
            {
                LoadPage(Math.Max(0, offset + direction * pageSize), null);
                return;
            }

            int index = (grid.CurrentCell?.RowIndex ?? -1) + direction;
            if (index >= 0 && index < grid.Rows.Count) SelectRow(index);
            else if (direction > 0 && hasMore) LoadPage(offset + pageSize, null);
            else if (direction < 0 && offset > 0) LoadPage(Math.Max(0, offset - pageSize), null, true);
        }

        private void MoveToLastPage()
        {
            if (total is long count && count > 0)
                LoadPage((count - 1) / pageSize * pageSize, null, recordMode);
        }

        /// <summary>Gezinti düğmeleri kayıt sayısının hemen iki yanında durur; hepsi birlikte ortalanır.</summary>
        private void PlaceNavigator()
        {
            int button = BarPx(20), y = BarPx(3), left = BarPx(96), right = footer.Width - BarPx(46);
            int text = Math.Min(TextRenderer.MeasureText(position.Text, position.Font).Width + BarPx(4), Math.Max(0, right - left - 4 * button));
            int x = Math.Max(left, Math.Min(right - text - 4 * button, (footer.Width - text - 4 * button) / 2));

            firstButton.SetBounds(x, y, button, BarPx(22));
            previousButton.SetBounds(x + button, y, button, BarPx(22));
            position.SetBounds(x + 2 * button, 0, text, footer.Height);
            nextButton.SetBounds(position.Right, y, button, BarPx(22));
            lastButton.SetBounds(position.Right + button, y, button, BarPx(22));
        }

        private void UpdateFooter()
        {
            int rows = grid.Rows.Count;
            int index = grid.CurrentCell?.RowIndex ?? -1;
            int top = tree == null ? rows : grid.Rows.Cast<DataGridViewRow>().Count(r => ((Node)r.Tag).Level == 0);
            string of = total.HasValue ? total.Value.ToString("N0") : "…";

            if (rows == 0) position.Text = "0 rows";
            else if (recordMode && tree == null) position.Text = (offset + index + 1).ToString("N0") + " of " + of;
            else if (recordMode) position.Text = "row " + (index + 1) + " of " + rows;
            else position.Text = (offset + 1).ToString("N0") + "–" + (offset + top).ToString("N0") + " of " + of + (tree == null ? "" : " top");

            firstButton.Enabled = offset > 0;
            previousButton.Enabled = offset > 0 || (recordMode && index > 0);
            nextButton.Enabled = hasMore || (recordMode && index >= 0 && index < rows - 1);
            lastButton.Enabled = hasMore && total.HasValue;
        }

        // ---------- Diyagram dosyası ----------

        public XElement SaveState(Point origin)
        {
            Rectangle bounds = NormalBounds ?? new Rectangle(Left - origin.X, Top - origin.Y, Width, Height);
            return new XElement("table",
                new XAttribute("schema", Table.Schema), new XAttribute("name", Table.Name),
                new XAttribute("x", Ui.Unscale(bounds.X)), new XAttribute("y", Ui.Unscale(bounds.Y)),
                new XAttribute("width", Ui.Unscale(bounds.Width)), new XAttribute("height", Ui.Unscale(bounds.Height)),
                new XAttribute("top", pageSize),
                new XAttribute("view", (tree == null ? "list" : "tree") + (recordMode ? "+record" : "")),
                tree == null ? null : new XAttribute("tree", string.Join("|", tree.ChildColumns.Select(Uri.EscapeDataString))),
                appliedFilter.Length == 0 ? null : new XAttribute("filter", appliedFilter),
                sortColumn == null ? null : new XAttribute("sort", sortColumn.Name),
                sortColumn == null ? null : new XAttribute("descending", sortDescending),
                grid.Columns.Cast<DataGridViewColumn>().OrderBy(c => c.DisplayIndex).Select(c => new XElement("column",
                    new XAttribute("name", Table.Columns[c.Index].Name),
                    new XAttribute("width", UnscaledWidth(c)),
                    c.Visible ? null : new XAttribute("hidden", true))),
                selfReferences.Where(f => f.IsVirtual).Select(f => new XElement("treeDefinition", DiagramFile.SaveColumns(f))));
        }

        /// <summary>Kaydedilmiş ayarları uygular; veri yüklemez. Artık olmayan kolonlar atlanır.</summary>
        public void RestoreState(XElement state)
        {
            Size = new Size(Ui.Px((int?)state.Attribute("width") ?? 500), Ui.Px((int?)state.Attribute("height") ?? 368));

            int size = (int?)state.Attribute("top") ?? 10;
            if (size >= 1 && size <= MaxPageSize)
            {
                pageSize = size;
                pageSizeBox.Text = size.ToString();
            }

            foreach (XElement definition in state.Elements("treeDefinition"))
            {
                ForeignKeyInfo fk = DiagramFile.ReadColumns(definition, Table, Table);
                if (fk != null) AddTree(fk, false);
            }

            string view = (string)state.Attribute("view") ?? "list", treeColumns = (string)state.Attribute("tree");
            tree = view.StartsWith("tree", StringComparison.Ordinal)
                ? selfReferences.FirstOrDefault(f => string.Join("|", f.ChildColumns.Select(Uri.EscapeDataString)) == treeColumns) : null;
            recordMode = view.EndsWith("+record", StringComparison.Ordinal);
            record.Visible = recordMode;
            if (recordMode) record.BringToFront();

            sortColumn = Table.Columns.FirstOrDefault(c => c.Name == (string)state.Attribute("sort") && c.IsComparable);
            sortDescending = sortColumn != null && ((bool?)state.Attribute("descending") ?? false);
            ShowSortGlyph();

            int order = 0;
            foreach (XElement saved in state.Elements("column"))
            {
                int index = Table.IndexOf((string)saved.Attribute("name") ?? "");
                if (index < 0) continue;
                grid.Columns[index].DisplayIndex = order++;
                grid.Columns[index].Width = Math.Max(grid.Columns[index].MinimumWidth, GridPx((int?)saved.Attribute("width") ?? 80));
                if (((bool?)saved.Attribute("hidden") ?? false) && !Table.Columns[index].IsPrimaryKey && VisibleColumnCount > 1)
                    grid.Columns[index].Visible = false;
            }

            string filter = (string)state.Attribute("filter") ?? "";
            filterBox.Text = appliedFilter = filter;
            clearFilterButton.Enabled = filter.Length > 0;
        }

        // ---------- Menüler ----------

        private void ShowViewMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("List", null, (s, e) => SetView(null, false)) { Checked = !recordMode && tree == null });

            foreach (ForeignKeyInfo fk in selfReferences)
            {
                ForeignKeyInfo local = fk;
                menu.Items.Add(new ToolStripMenuItem("Tree (" + string.Join(", ", fk.ChildColumns) + ")", null,
                    (s, e) => SetView(local, false)) { Checked = !recordMode && tree == fk });
            }

            menu.Items.Add(new ToolStripMenuItem("Record", null, (s, e) => SetView(tree, true)) { Checked = recordMode });

            foreach (ForeignKeyInfo fk in selfReferences.Where(f => f.IsVirtual))
            {
                ForeignKeyInfo local = fk;
                if (menu.Items[menu.Items.Count - 1].Tag == null) menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(new ToolStripMenuItem("Remove tree definition (" + string.Join(", ", fk.ChildColumns) + ")", null,
                    (s, e) => RemoveTree(local)) { Tag = local });
            }
            ShowAndDispose(menu, viewButton, new Point(0, viewButton.Height));
        }

        /// <summary>Kolon göster/gizle listesi. Odak arama kutusunda kalır: yaz, okla seç, Enter ile işaretle.</summary>
        private void ShowColumnChooser()
        {
            Font font = gridFont ?? Font;       // liste, gridle aynı yazı boyutunda açılır
            var search = new CommandTextBox { BorderStyle = BorderStyle.FixedSingle, Font = font, Location = new Point(Ui.Px(5), Ui.Px(5)), Width = GridPx(240) - Ui.Px(10) };
            var top = new Panel { Dock = DockStyle.Top, Height = search.Height + Ui.Px(10) };
            new Placeholder(search, "Search columns");
            top.Controls.Add(search);

            var list = new CheckedListBox
            {
                Dock = DockStyle.Fill, CheckOnClick = true, BorderStyle = BorderStyle.None, IntegralHeight = false, Font = font
            };
            var listed = new List<int>();   // listedeki satırların tablo kolonu karşılığı
            bool listing = false;

            var show = new Button { Dock = DockStyle.Fill, FlatStyle = FlatStyle.System, Font = font };
            var hide = new Button { Dock = DockStyle.Fill, FlatStyle = FlatStyle.System, Font = font };
            var buttons = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = GridPx(34), ColumnCount = 2, RowCount = 1 };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            buttons.Controls.Add(show, 0, 0);
            buttons.Controls.Add(hide, 1, 0);

            Action fill = () =>
            {
                string[] terms = search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                listing = true;
                list.BeginUpdate();
                list.Items.Clear();
                listed.Clear();
                for (int i = 0; i < Table.Columns.Count; i++)
                {
                    ColumnInfo column = Table.Columns[i];
                    if (!terms.All(term => TablePicker.Find(column.Name, term) >= 0)) continue;
                    listed.Add(i);
                    list.Items.Add(column.Name + (column.IsPrimaryKey ? "  (PK)" : ""), grid.Columns[i].Visible);
                }
                if (terms.Length > 0 && listed.Count > 0) list.SelectedIndex = 0;
                list.EndUpdate();
                listing = false;

                show.Text = terms.Length > 0 ? "Show matches" : "Show all";
                hide.Text = terms.Length > 0 ? "Hide matches" : "Hide all";
                show.Enabled = hide.Enabled = listed.Count > 0;
            };

            list.ItemCheck += (s, e) =>
            {
                if (listing) return;
                int index = listed[e.Index];
                bool visible = e.NewValue == CheckState.Checked;
                // PK gizlenmez; PK'sız tabloda da en az bir kolon kalmalı.
                if (!visible && (Table.Columns[index].IsPrimaryKey || VisibleColumnCount == 1))
                {
                    e.NewValue = CheckState.Checked;
                    return;
                }
                SetColumnVisible(index, visible);
            };

            Action<bool> setAll = visible =>
            {
                for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, visible);
                search.Focus();
            };
            show.Click += (s, e) => setAll(true);
            hide.Click += (s, e) => setAll(false);

            search.TextChanged += (s, e) => fill();
            search.Command = key =>
            {
                int selected = list.SelectedIndex;
                if (key == Keys.Enter)
                {
                    if (selected >= 0) list.SetItemChecked(selected, !list.GetItemChecked(selected));
                    search.SelectAll();
                    return true;
                }
                if (key != Keys.Down && key != Keys.Up) return false;

                int next = selected + (key == Keys.Down ? 1 : -1);
                if (next >= 0 && next < list.Items.Count) list.SelectedIndex = next;
                return true;
            };
            fill();

            int listHeight = Math.Min(GridPx(360), GridPx(24) * Math.Max(4, Table.Columns.Count) + Ui.Px(6));
            listHeight = Math.Min(listHeight, Screen.FromControl(this).WorkingArea.Height * 3 / 5);
            var panel = new Panel
            {
                BackColor = SystemColors.Window,
                Size = new Size(GridPx(240), listHeight + top.Height + buttons.Height)
            };
            panel.Controls.Add(list);
            panel.Controls.Add(top);
            panel.Controls.Add(buttons);

            var host = new ToolStripControlHost(panel) { AutoSize = false, Size = panel.Size, Margin = Padding.Empty, Padding = Padding.Empty };
            var popup = new ToolStripDropDown { Padding = new Padding(1) };
            popup.Items.Add(host);
            popup.Opened += (s, e) => search.Focus();
            ShowAndDispose(popup, columnsButton, new Point(0, columnsButton.Height));
        }

        /// <summary>Verilenler ile PK dışındaki kolonları gizler; kullanıcı kolon listesinden geri açabilir. null: hepsi görünür kalır.</summary>
        internal void ShowOnly(ICollection<ColumnInfo> columns)
        {
            if (columns == null || !Table.Columns.Any(c => c.IsPrimaryKey || columns.Contains(c))) return;
            for (int i = 0; i < Table.Columns.Count; i++)
                grid.Columns[i].Visible = Table.Columns[i].IsPrimaryKey || columns.Contains(Table.Columns[i]);
        }

        private int VisibleColumnCount => grid.Columns.Cast<DataGridViewColumn>().Count(c => c.Visible);

        private void SetColumnVisible(int index, bool visible)
        {
            CloseEditor(true);
            filling = true;   // gizlenen kolon seçili hücrenin kolonuysa grid seçimi oynatır
            try
            {
                int row = grid.CurrentCell?.RowIndex ?? -1;
                if (!visible && grid.CurrentCell != null && grid.CurrentCell.ColumnIndex == index)
                {
                    DataGridViewColumn other = grid.Columns.Cast<DataGridViewColumn>().First(c => c.Visible && c.Index != index);
                    grid.CurrentCell = grid.Rows[row].Cells[other.Index];
                }
                grid.Columns[index].Visible = visible;
                if (row >= 0) SelectRow(row);
            }
            finally { filling = false; }

            grid.Invalidate();
            ShowRecord();
        }

        private void ShowCellMenu(ColumnInfo column, Node node, Control source, Point location)
        {
            int index = Table.IndexOf(column.Name);
            object value = ValueOf(node, index);
            var menu = new ContextMenuStrip();
            AddEditItems(menu, (DataGridView)source, node, index);

            object stored = node.Values[index];     // filtre veritabanında çalışır, kaydedilmemiş değeri bulamaz
            if (stored == null || (column.IsComparable && !(stored is ClippedValue)))
            {
                string equal = FilterParser.Format(column, "=", stored), different = FilterParser.Format(column, "<>", stored);
                menu.Items.Add("Filter: " + Shorten(equal), null, (s, e) => AppendFilter(equal));
                menu.Items.Add("Filter: " + Shorten(different), null, (s, e) => AppendFilter(different));
            }

            if (appliedFilter.Length > 0)
                menu.Items.Add("Clear filter", null, (s, e) => ApplyFilter(""));

            if (tree != null && (node.HasChildren || node.Expanded))
            {
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Expand branch", null, (s, e) => ExpandBranch(node));
                if (node.Expanded) menu.Items.Add("Collapse", null, (s, e) => Collapse(node));
            }

            if (menu.Items.Count > 0 && !(menu.Items[menu.Items.Count - 1] is ToolStripSeparator)) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Copy value", null, (s, e) => Copy(value == null ? "NULL" : value is string t ? t : ValueText.ToDisplay(value, column)));
            if (stored != null && IsFile(column))
                menu.Items.Add("Save to file…", null, (s, e) => SaveToFile(node, index));

            if (!column.IsPrimaryKey && VisibleColumnCount > 1)
                menu.Items.Add("Hide column " + column.Name, null, (s, e) => SetColumnVisible(Table.IndexOf(column.Name), false));

            ShowAndDispose(menu, source, location);
        }

        private static bool IsFile(ColumnInfo column) => column.Kind == ColumnKind.LongBinary ||
            (column.Kind == ColumnKind.Binary && column.TypeName != "timestamp" && column.TypeName != "rowversion");

        /// <summary>İkili değerin tamamını dosyaya yazar; kilitliyken de çalışır.</summary>
        private async void SaveToFile(Node node, int column)
        {
            const string Gone = "This row or its value no longer exists. Reload the table.";
            var small = node.Values[column] as byte[];      // kısa ikili kolonların değeri zaten gridde
            if (small == null && TableWriter.WhyReadOnly(Table) != null)
            {
                ShowMessage("The value cannot be read: this table has no usable key.");
                return;
            }

            string part = null;
            ShowMessage(null);
            UseWaitCursor = true;
            try
            {
                byte[] head = small;
                if (head == null)
                    await Task.Run(() => TableWriter.TryReadHead(connectionFactory, Table, node.Values, column, BinaryContent.HeadLength, out head));
                if (IsDisposed) return;
                if (head == null) { ShowMessage(Gone); return; }

                BinaryContent content = BinaryContent.Detect(head);
                string path = AskFileName(node, column, content, out bool unwrap);
                if (path == null) return;

                // Yarıda kalırsa eski dosya bozulmasın diye önce yanına yazılır.
                string target = part = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";
                long offset = unwrap ? content.Offset : 0, length = unwrap ? content.Length : -1;
                bool found = await Task.Run(() =>
                {
                    using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                    {
                        if (small == null) return TableWriter.TryCopyValue(connectionFactory, Table, node.Values, column, file, offset, length);
                        file.Write(small, (int)offset, (int)(length < 0 ? small.Length : Math.Min(length, small.Length - offset)));
                        return true;
                    }
                });
                if (found)
                {
                    File.Delete(path);      // üzerine yazmayı pencere zaten sordu
                    File.Move(target, path);
                }
                else if (!IsDisposed) ShowMessage(Gone);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) ShowMessage("The file was not saved: " + ex.Message);
            }
            finally
            {
                if (part != null) try { File.Delete(part); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                if (!IsDisposed) UseWaitCursor = false;
            }
        }

        private string AskFileName(Node node, int column, BinaryContent content, out bool unwrap)
        {
            string key = string.Join("_", Table.Columns.Select((c, i) => new { c, i }).Where(x => x.c.OrderOrdinal > 0)
                .Select(x => ValueText.ToDisplay(node.Values[x.i], x.c)));
            string name = string.Join("_", new[] { Table.Name, Table.Columns[column].Name, key.Length > 60 ? key.Substring(0, 60) : key }.Where(s => s.Length > 0));
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');

            string filter = content.Description + " (*." + content.Extension + ")|*." + content.Extension;
            if (content.IsWrapped) filter += "|Stored value with its OLE header (*.bin)|*.bin";
            using (var dialog = new SaveFileDialog
            {
                Title = "Save " + Table.DisplayName + "." + Table.Columns[column].Name, Filter = filter + "|All files (*.*)|*.*",
                DefaultExt = content.Extension, FileName = name.TrimEnd(' ', '.') + "." + content.Extension
            })
            {
                bool ok = dialog.ShowDialog(FindForm()) == DialogResult.OK;
                unwrap = content.IsWrapped && dialog.FilterIndex != 2 && !dialog.FileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
                return ok ? dialog.FileName : null;
            }
        }

        private void Copy(string text)
        {
            if (text.Length == 0) return;
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException) { ShowMessage("The clipboard is in use by another program."); }
        }

        private static string Shorten(string text)
        {
            text = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            text = text.Length > 60 ? text.Substring(0, 60) + "…" : text;
            return text.Replace("&", "&&");
        }

        internal static void ShowAndDispose(ToolStripDropDown menu, Control source, Point location)
        {
            // Tıklama olayı Closed'dan sonra çalışır, bu yüzden silme işi sıraya konur.
            menu.Closed += (s, e) => { if (source.IsHandleCreated) source.BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(source, location);
        }

        private void AppendFilter(string condition)
        {
            ApplyFilter(CanExtendFilter() ? appliedFilter.Trim() + " and " + condition : condition);
        }

        /// <summary>Serbest arama metni "and" ile birleştirilemez, yerine yeni koşul geçer.</summary>
        private bool CanExtendFilter()
        {
            if (appliedFilter.Trim().Length == 0) return false;
            try { return !FilterParser.Parse(appliedFilter, Table, new List<SqlArgument>()).StartsWith("(", StringComparison.Ordinal); }
            catch (FilterException) { return false; }   // açılan dosyadaki filtre artık geçersiz olabilir
        }

        private void ApplyFilter(string text)
        {
            try { FilterParser.Parse(text, Table, new List<SqlArgument>()); }
            catch (FilterException ex) { ShowMessage(ex.Message); return; }

            filterBox.Text = text;
            appliedFilter = text;
            clearFilterButton.Enabled = text.Trim().Length > 0;
            LoadFirstPage();
        }

        // ---------- Kurulum ----------

        private void BuildControls()
        {
            SuspendLayout();
            Font = new Font("Segoe UI", 9F);
            Size = new Size(Ui.Px(500), Ui.Px(368));
            MinimumSize = new Size(Ui.Px(360), Ui.Px(180));
            Padding = new Padding(Math.Max(1, Ui.Px(1)));
            BackColor = Ui.Border;
            DoubleBuffered = true;

            // Üst çubuk
            header.Dock = DockStyle.Top;
            header.BackColor = Ui.Header;
            header.Cursor = Cursors.SizeAll;
            header.Paint += PaintHeader;
            header.MouseDown += (s, e) =>
            {
                grid.Focus();
                if (e.Button != MouseButtons.Left) return;
                if (e.Clicks == 2) { dragging = false; MaximizeRequested?.Invoke(this, EventArgs.Empty); return; }
                if (IsMaximized) return;
                dragging = true;
                dragStart = e.Location;
            };
            header.MouseMove += (s, e) => { if (dragging) DragTo(Left + e.X - dragStart.X, Top + e.Y - dragStart.Y); };
            header.MouseUp += (s, e) =>
            {
                if (dragging) { dragging = false; Parent?.PerformLayout(); Parent?.Invalidate(); }
                else if (e.Button == MouseButtons.Right && header.ClientRectangle.Contains(e.Location)) TitleMenuRequested?.Invoke(header, e.Location);
            };
            header.Controls.AddRange(new Control[] { columnsButton, viewButton, relatedButton, maximizeButton, closeButton });
            header.Resize += (s, e) => PlaceHeader();
            columnsButton.Click += (s, e) => { grid.Focus(); ShowColumnChooser(); };
            viewButton.Click += (s, e) => { grid.Focus(); ShowViewMenu(); };
            relatedButton.Click += (s, e) => { grid.Focus(); RelatedRequested?.Invoke(this, EventArgs.Empty); };
            maximizeButton.Click += (s, e) => { grid.Focus(); MaximizeRequested?.Invoke(this, EventArgs.Empty); };
            closeButton.Click += (s, e) =>
            {
                CloseEditor(true);
                if (ConfirmLosingEdits("Remove " + Table.DisplayName + " from the diagram?")) CloseRequested?.Invoke(this, EventArgs.Empty);
            };

            // Filtre
            filterBar.Dock = DockStyle.Top;
            filterBar.BackColor = Color.White;
            filterBox.BorderStyle = BorderStyle.FixedSingle;
            filterBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) ApplyFilter(filterBox.Text);
                else if (e.KeyCode == Keys.Escape) { filterBox.Text = appliedFilter; ShowMessage(null); }
                else return;
                e.Handled = e.SuppressKeyPress = true;
            };
            clearFilterButton.Enabled = false;
            clearFilterButton.Click += (s, e) => ApplyFilter("");
            new Placeholder(filterBox, "Type a filter or right-click a column");
            filterBar.Controls.Add(filterBox);
            filterBar.Controls.Add(clearFilterButton);
            filterBar.Resize += (s, e) => PlaceFilter();

            // Alt çubuk
            footer.Dock = DockStyle.Bottom;
            footer.BackColor = Ui.Header;
            footer.Paint += PaintGrip;
            position.TextAlign = ContentAlignment.MiddleCenter;
            position.BackColor = Color.Transparent;
            position.AutoEllipsis = true;
            pageSizeBox.Items.AddRange(new object[] { "10", "25", "50", "100" });
            pageSizeBox.Text = "10";
            pageSizeBox.SelectedIndexChanged += (s, e) => ApplyPageSize(pageSizeBox.SelectedItem?.ToString());
            pageSizeBox.Leave += (s, e) => ApplyPageSize(pageSizeBox.Text);
            pageSizeBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                ApplyPageSize(pageSizeBox.Text);
                e.Handled = e.SuppressKeyPress = true;
            };
            footer.Controls.AddRange(new Control[]
                { topLabel, pageSizeBox, firstButton, previousButton, position, nextButton, lastButton, refreshButton });
            footer.Resize += (s, e) => PlaceFooter();
            position.TextChanged += (s, e) => PlaceNavigator();
            firstButton.Click += (s, e) => LoadPage(0, null);
            previousButton.Click += (s, e) => MoveBy(-1);
            nextButton.Click += (s, e) => MoveBy(1);
            lastButton.Click += (s, e) => MoveToLastPage();
            refreshButton.Click += (s, e) => Reload();
            HookResize();

            message.Dock = DockStyle.Bottom;
            message.BackColor = Color.FromArgb(255, 240, 238);
            message.ForeColor = Ui.Error;
            message.TextAlign = ContentAlignment.MiddleLeft;
            message.AutoEllipsis = true;
            message.Visible = false;

            // Gridler
            StyleGrid(grid);
            grid.AllowUserToOrderColumns = true;
            grid.ShowCellToolTips = true;
            grid.RowHeadersWidth = Ui.Px(48);
            grid.TopLeftHeaderCell.Value = "#";
            grid.CellFormatting += FormatZebra;      // FormatCell'den önce; düzenlenen hücrenin rengi üstün gelir
            grid.CellFormatting += FormatCell;
            grid.CellPainting += PaintCell;
            grid.SelectionChanged += (s, e) => { if (!filling) { UpdateFooter(); ShowRecord(); QueueNotify(); } };
            grid.CellMouseDown += OnCellMouseDown;
            grid.CellDoubleClick += OnCellDoubleClick;
            grid.ColumnHeaderMouseClick += OnHeaderClick;
            grid.ColumnDisplayIndexChanged += (s, e) => grid.Invalidate();
            grid.KeyDown += OnGridKeyDown;

            StyleGrid(record);
            record.RowHeadersVisible = false;
            record.Visible = false;
            record.Columns.Add(NewColumn("Column", 130));
            record.Columns.Add(NewColumn("Value", 200));
            record.Columns.Add(NewColumn("Type", 100));
            record.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            record.Columns[2].DefaultCellStyle.ForeColor = Ui.Muted;
            foreach (DataGridViewColumn c in record.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            record.CellFormatting += FormatZebra;
            record.CellFormatting += (s, e) =>
            {
                if (e.ColumnIndex == 1 && e.RowIndex >= 0 && record.Rows[e.RowIndex].Tag is ColumnInfo c) Format(e, c, CurrentNode != null && IsEdited(CurrentNode, Table.Columns.IndexOf(c)));
            };
            record.CellMouseDown += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                if (picking && e.Button == MouseButtons.Left) { PickLater((ColumnInfo)record.Rows[e.RowIndex].Tag); return; }
                if (e.Button != MouseButtons.Right || CurrentNode == null) return;
                ShowCellMenu((ColumnInfo)record.Rows[e.RowIndex].Tag, CurrentNode, record, record.PointToClient(Cursor.Position));
            };

            body.Dock = DockStyle.Fill;
            body.BackColor = Color.White;
            body.Controls.Add(grid);
            body.Controls.Add(record);

            Controls.Add(body);
            Controls.Add(message);
            Controls.Add(editBar);
            Controls.Add(filterBar);
            Controls.Add(footer);
            Controls.Add(header);
            BuildEditing();
            ScaleBars();

            rowTimer.Tick += (s, e) =>
            {
                rowTimer.Stop();
                if (clicked || CurrentNode != notifiedNode) Notify(true);
            };

            tips.SetToolTip(columnsButton, "Columns");
            tips.SetToolTip(viewButton, "View: list, tree, record");
            tips.SetToolTip(relatedButton, "Add related tables, or relate two tables yourself");
            tips.SetToolTip(closeButton, "Remove from diagram (the table itself is not touched)");
            tips.SetToolTip(refreshButton, "Reload data");
            tips.SetToolTip(clearFilterButton, "Clear filter");
            tips.SetToolTip(filterBox,
                "Enter applies the filter.\r\nCountry = Germany and Freight > 50\r\nName like %market%\r\nRegion is null\r\nberlin   (searches all text columns)");
            ResumeLayout(true);
        }

        private static void StyleGrid(DataGridView g)
        {
            g.Dock = DockStyle.Fill;
            g.ReadOnly = true;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.MultiSelect = false;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.BorderStyle = BorderStyle.None;
            g.BackgroundColor = Color.White;
            g.GridColor = Ui.GridLine;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            g.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.RowHeadersWidthSizeMode = DataGridViewRowHeadersWidthSizeMode.DisableResizing;
            g.ColumnHeadersHeight = Ui.Px(25);
            g.RowTemplate.Height = Ui.Px(23);
            g.ColumnHeadersDefaultCellStyle.BackColor = Color.White;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.White;
            g.ColumnHeadersDefaultCellStyle.SelectionForeColor = Color.Black;
            g.RowHeadersDefaultCellStyle.BackColor = Color.White;
            g.RowHeadersDefaultCellStyle.ForeColor = Ui.Muted;
            g.RowHeadersDefaultCellStyle.SelectionBackColor = Ui.ActiveHeader;
            g.RowHeadersDefaultCellStyle.SelectionForeColor = Color.Black;
            g.DefaultCellStyle.SelectionBackColor = Ui.ActiveHeader;
            g.DefaultCellStyle.SelectionForeColor = Color.Black;
        }

        private static DataGridViewTextBoxColumn NewColumn(string text, int width) =>
            new DataGridViewTextBoxColumn { HeaderText = text, Width = Ui.Px(width), MinimumWidth = Ui.Px(30) };

        private void BuildColumns()
        {
            foreach (ColumnInfo column in Table.Columns)
            {
                int width = Math.Max(TextRenderer.MeasureText(column.Name, Font).Width + Ui.Px(column.IsPrimaryKey ? 44 : 26),
                    Ui.Px(column.Kind == ColumnKind.Text || column.Kind == ColumnKind.LongText ? 120 : 80));
                DataGridViewTextBoxColumn c = NewColumn(column.Name, 80);
                c.Width = Math.Min(width, Ui.Px(260));
                c.SortMode = DataGridViewColumnSortMode.Programmatic;
                c.ToolTipText = column.Name + "  " + column.TypeDisplay + (column.IsNullable ? "  null" : "  not null") +
                    (column.IsPrimaryKey ? "  PK" : "");
                if (column.IsNumeric) c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                grid.Columns.Add(c);
            }
        }

        private void ApplyPageSize(string text)
        {
            if (!int.TryParse(text, out int size) || size < 1 || size > MaxPageSize)
            {
                ShowMessage("Top must be between 1 and " + MaxPageSize + ".");
                pageSizeBox.Text = pageSize.ToString();
                return;
            }
            if (size == pageSize) return;
            pageSize = size;
            LoadFirstPage();
        }

        // ---------- Grid olayları ----------

        private void OnHeaderClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            ColumnInfo column = Table.Columns[e.ColumnIndex];
            if (e.Button == MouseButtons.Right) { ShowHeaderMenu(column); return; }
            if (picking) { if (e.Button == MouseButtons.Left) ColumnPicked?.Invoke(column); return; }
            if (e.Button != MouseButtons.Left || !column.IsComparable) return;

            // artan → azalan → sırasız
            if (sortColumn != column) SortBy(column, false);
            else if (!sortDescending) SortBy(column, true);
            else SortBy(null, false);
        }

        /// <summary>Bağ kurulunca grid yeniden yüklenir; bu, grid tıklamayı bitirdikten sonra olmalı.</summary>
        private void PickLater(ColumnInfo column) => BeginInvoke(new Action(() => { if (picking) ColumnPicked?.Invoke(column); }));

        private void SortBy(ColumnInfo column, bool descending)
        {
            sortColumn = column;
            sortDescending = descending;
            ShowSortGlyph();
            LoadFirstPage();
        }

        private void ShowHeaderMenu(ColumnInfo column)
        {
            string name = FilterParser.FormatName(column);
            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem((column.Name + "  " + column.TypeDisplay).Replace("&", "&&")) { Enabled = false });

            if (column.IsComparable)
                menu.Items.Add("Filter:  = …", null, (s, e) => StartFilter(name + " = "));
            if (column.IsNumeric || column.Kind == ColumnKind.Date)
            {
                menu.Items.Add("Filter:  >= …", null, (s, e) => StartFilter(name + " >= "));
                menu.Items.Add("Filter:  <= …", null, (s, e) => StartFilter(name + " <= "));
            }
            if (column.Kind == ColumnKind.Text || column.Kind == ColumnKind.LongText)
                menu.Items.Add("Filter:  contains …", null, (s, e) => StartFilter(name + " like "));
            if (column.IsNullable)
            {
                menu.Items.Add("Filter:  is null", null, (s, e) => AppendFilter(name + " is null"));
                menu.Items.Add("Filter:  is not null", null, (s, e) => AppendFilter(name + " is not null"));
            }
            if (appliedFilter.Length > 0)
                menu.Items.Add("Clear filter", null, (s, e) => ApplyFilter(""));

            if (column.IsComparable)
            {
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(new ToolStripMenuItem("Sort ascending", null, (s, e) => SortBy(column, false)) { Checked = sortColumn == column && !sortDescending });
                menu.Items.Add(new ToolStripMenuItem("Sort descending", null, (s, e) => SortBy(column, true)) { Checked = sortColumn == column && sortDescending });
            }

            if (!column.IsPrimaryKey && VisibleColumnCount > 1)
            {
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Hide column", null, (s, e) => SetColumnVisible(Table.IndexOf(column.Name), false));
            }
            ShowAndDispose(menu, grid, grid.PointToClient(Cursor.Position));
        }

        /// <summary>Koşulun başını filtre kutusuna yazar; kullanıcı değeri tamamlayıp Enter'a basar.</summary>
        private void StartFilter(string beginning)
        {
            filterBox.Text = CanExtendFilter() ? appliedFilter.Trim() + " and " + beginning : beginning;
            filterBox.Focus();
            filterBox.SelectionStart = filterBox.TextLength;
            filterBox.SelectionLength = 0;
        }

        private void ShowSortGlyph()
        {
            foreach (DataGridViewColumn c in grid.Columns)
                c.HeaderCell.SortGlyphDirection = Table.Columns[c.Index] != sortColumn ? SortOrder.None
                    : sortDescending ? SortOrder.Descending : SortOrder.Ascending;
        }

        private void OnCellMouseDown(object sender, DataGridViewCellMouseEventArgs e)
        {
            Node node = NodeAt(e.RowIndex);
            if (node == null) return;

            if (e.Button == MouseButtons.Right)
            {
                grid.Focus();
                SelectRow(e.RowIndex);
                if (!node.IsMore && e.ColumnIndex >= 0)
                    ShowCellMenu(Table.Columns[e.ColumnIndex], node, grid, grid.PointToClient(Cursor.Position));
                return;
            }

            if (picking)
            {
                if (e.ColumnIndex >= 0) PickLater(Table.Columns[e.ColumnIndex]);
                return;
            }

            // Aynı satıra tıklamak da bu gridi yeniden "süzen" yapabilsin.
            clicked = true;
            QueueNotify();

            if (e.Clicks == 1 && (node.IsMore || (IsTreeColumn(e.ColumnIndex) && ExpanderBounds(node).Contains(e.Location))))
                BeginInvoke(new Action(() => Toggle(node)));
        }

        private void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            Node node = grid.CurrentCell == null ? null : NodeAt(grid.CurrentCell.RowIndex);

            if (HandleEditKey(grid, e)) { }
            else if (e.KeyCode == Keys.F5) Reload();
            else if (e.KeyCode == Keys.C && e.Control && CurrentNode != null)
            {
                object value = ValueOf(CurrentNode, grid.CurrentCell.ColumnIndex);
                Copy(value == null ? "NULL" : ValueText.ToDisplay(value, Table.Columns[grid.CurrentCell.ColumnIndex]));
            }
            else if (tree != null && node != null && (e.KeyCode == Keys.Add || e.KeyCode == Keys.Oemplus))
            { if (node.IsMore || !node.Expanded) Toggle(node); }
            else if (tree != null && node != null && (e.KeyCode == Keys.Subtract || e.KeyCode == Keys.OemMinus))
            { if (node.Expanded) Toggle(node); }
            else return;

            e.Handled = e.SuppressKeyPress = true;
        }

        private void FormatCell(object sender, DataGridViewCellFormattingEventArgs e)
        {
            Node node = NodeAt(e.RowIndex);
            if (node == null || node.IsMore || e.ColumnIndex < 0) return;
            if (node.IsOrphan) e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Ui.Orphan;
            e.Value = ValueOf(node, e.ColumnIndex);
            Format(e, Table.Columns[e.ColumnIndex], IsEdited(node, e.ColumnIndex));
        }

        private static void Format(DataGridViewCellFormattingEventArgs e, ColumnInfo column, bool edited)
        {
            if (edited)
            {
                e.CellStyle.BackColor = e.CellStyle.SelectionBackColor = EditedBack;
                if (e.Value is string text && text.Length > 200) e.Value = text.Substring(0, 200) + "…";
            }
            if (e.Value == null || e.Value is ClippedValue)
            {
                e.CellStyle.ForeColor = Ui.Muted;
                e.CellStyle.SelectionForeColor = Ui.Muted;
            }
            e.Value = ValueText.ToDisplay(e.Value, column);
            e.FormattingApplied = true;
        }

        // ---------- Çizim ----------

        private bool IsTreeColumn(int index) =>
            tree != null && index >= 0 && FirstVisibleColumn?.Index == index;

        private Rectangle ExpanderBounds(Node node)
        {
            int size = Ui.Px(11);
            return new Rectangle(Ui.Px(6) + node.Level * Ui.Px(18) - Ui.Px(2), 0, size + Ui.Px(5), grid.RowTemplate.Height);
        }

        /// <summary>Fare şu an düğümün aç/kapa kutusunun üstünde mi?</summary>
        private bool IsOnExpander(Node node)
        {
            Rectangle cell = grid.GetCellDisplayRectangle(FirstVisibleColumn.Index, IndexOf(node), false);
            Point mouse = grid.PointToClient(Cursor.Position);
            return ExpanderBounds(node).Contains(mouse.X - cell.X, mouse.Y - cell.Y);
        }

        private void PaintCell(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex == -1 && e.ColumnIndex >= 0 && Table.Columns[e.ColumnIndex].IsPrimaryKey)
            {
                e.Paint(e.CellBounds, DataGridViewPaintParts.All);
                PaintKey(e.Graphics, new Rectangle(e.CellBounds.Right - Ui.Px(34), e.CellBounds.Top, Ui.Px(16), e.CellBounds.Height));
                e.Handled = true;
                return;
            }

            Node node = NodeAt(e.RowIndex);
            if (node == null) return;

            if (e.ColumnIndex == -1)
            {
                // Satır başlığı: ok simgesi numarayı kapatmasın diye yalnızca numara çizilir.
                e.PaintBackground(e.CellBounds, true);
                TextRenderer.DrawText(e.Graphics, Convert.ToString(e.Value), e.CellStyle.Font, e.CellBounds,
                    (e.State & DataGridViewElementStates.Selected) != 0 ? Color.Black : Ui.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                e.Handled = true;
                return;
            }

            if (!IsTreeColumn(e.ColumnIndex)) return;

            e.Paint(e.CellBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);

            Graphics g = e.Graphics;
            GraphicsState state = g.Save();
            g.SetClip(e.CellBounds, CombineMode.Intersect);

            int size = Ui.Px(11) | 1;
            int x = e.CellBounds.Left + Ui.Px(6) + node.Level * Ui.Px(18);
            int middle = e.CellBounds.Top + e.CellBounds.Height / 2;

            using (var guide = new Pen(Ui.InactiveLine) { DashStyle = DashStyle.Dot })
            {
                for (int level = 1; level <= node.Level; level++)
                {
                    int gx = e.CellBounds.Left + Ui.Px(6) + (level - 1) * Ui.Px(18) + size / 2;
                    g.DrawLine(guide, gx, e.CellBounds.Top, gx, e.CellBounds.Bottom);
                    if (level == node.Level) g.DrawLine(guide, gx, middle, x - Ui.Px(1), middle);
                }
            }

            if (node.HasChildren && !node.IsMore)
            {
                var box = new Rectangle(x, middle - size / 2, size - 1, size - 1);
                using (var pen = new Pen(Ui.Accent))
                {
                    g.FillRectangle(Brushes.White, box);
                    g.DrawRectangle(pen, box);
                    int m = size / 2, pad = Ui.Px(3);
                    g.DrawLine(pen, box.Left + pad, box.Top + m, box.Right - pad, box.Top + m);
                    if (!node.Expanded) g.DrawLine(pen, box.Left + m, box.Top + pad, box.Left + m, box.Bottom - pad);
                }
            }

            bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
            string text = node.IsMore ? "Load more…" : Convert.ToString(e.FormattedValue) + (node.IsCycle ? "  (cycle)" : "");
            Color color = node.IsMore ? Ui.Accent : node.IsCycle ? Ui.Error : selected ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor;
            int textLeft = x + size + Ui.Px(4);
            var bounds = new Rectangle(textLeft, e.CellBounds.Top, Math.Max(0, e.CellBounds.Right - textLeft), e.CellBounds.Height - 1);
            TextRenderer.DrawText(g, text, e.CellStyle.Font, bounds, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);

            g.Restore(state);
            e.Handled = true;
        }

        private static void PaintKey(Graphics g, Rectangle area)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = area.Width / 16f, y = area.Top + area.Height / 2f;
            using (var pen = new Pen(Ui.Accent, 1.4f * s))
            {
                g.DrawEllipse(pen, area.Left + s, y - 3 * s, 6 * s, 6 * s);
                g.DrawLine(pen, area.Left + 7 * s, y, area.Left + 15 * s, y);
                g.DrawLine(pen, area.Left + 14 * s, y, area.Left + 14 * s, y + 3 * s);
                g.DrawLine(pen, area.Left + 11 * s, y, area.Left + 11 * s, y + 3 * s);
            }
            g.SmoothingMode = old;
        }

        private void PaintHeader(object sender, PaintEventArgs e)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
            string master = Driver == null ? "" : Driver.Parent.Table.DisplayName + " ▸ ";
            string name = Table.DisplayName;
            var area = new Rectangle(BarPx(78), 0, header.Width - BarPx(156), header.Height);

            using (var bold = new Font(header.Font, FontStyle.Bold))
            {
                int nameWidth = TextRenderer.MeasureText(e.Graphics, name, bold, Size.Empty, flags).Width;
                int masterWidth = master.Length == 0 ? 0 : TextRenderer.MeasureText(e.Graphics, master, header.Font, Size.Empty, flags).Width;
                if (nameWidth + masterWidth > area.Width) masterWidth = Math.Max(0, area.Width - nameWidth);

                int x = area.Left + Math.Max(0, (area.Width - nameWidth - masterWidth) / 2);
                if (masterWidth > 0)
                    TextRenderer.DrawText(e.Graphics, master, header.Font, new Rectangle(x, 0, masterWidth, area.Height), Ui.Muted, flags | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(e.Graphics, name, bold,
                    new Rectangle(x + masterWidth, 0, Math.Min(nameWidth, area.Width), area.Height), Color.FromArgb(40, 50, 60), flags | TextFormatFlags.EndEllipsis);
            }
        }

        private void PaintGrip(object sender, PaintEventArgs e)
        {
            if (IsMaximized) return;
            using (var brush = new SolidBrush(Ui.Accent))
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j <= i; j++)
                        e.Graphics.FillRectangle(brush, footer.Width - Ui.Px(5 + j * 4), footer.Height - Ui.Px(5 + (2 - i) * 4), Ui.Px(2), Ui.Px(2));
        }

        // ---------- Taşıma ve boyutlandırma ----------

        private void DragTo(int x, int y)
        {
            Point origin = Parent is ScrollableControl s ? s.AutoScrollPosition : Point.Empty;
            Location = new Point(Math.Max(origin.X, x), Math.Max(origin.Y, y));
            Parent?.Invalidate();
            Parent?.Update();
        }

        private void HookResize()
        {
            bool resizing = false;
            Point start = Point.Empty;
            Size original = Size.Empty;

            bool OnGrip(Point p) => !IsMaximized && p.X > footer.Width - Ui.Px(18) && p.Y > footer.Height - Ui.Px(18);

            footer.MouseDown += (s, e) =>
            {
                grid.Focus();
                if (e.Button != MouseButtons.Left || !OnGrip(e.Location)) return;
                resizing = true;
                start = Cursor.Position;
                original = Size;
            };
            footer.MouseMove += (s, e) =>
            {
                footer.Cursor = resizing || OnGrip(e.Location) ? Cursors.SizeNWSE : Cursors.Default;
                if (!resizing) return;
                Size = new Size(original.Width + Cursor.Position.X - start.X, original.Height + Cursor.Position.Y - start.Y);
                Parent?.Invalidate();
            };
            footer.MouseUp += (s, e) => resizing = false;
        }

        protected override void OnEnter(EventArgs e)
        {
            base.OnEnter(e);
            Activated?.Invoke(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                generation++;
                filling = true;     // grid kapanırken seçimi temizler; o olaylar işlenmesin
                editNode = null;
                options.Changed -= OnOptionsChanged;
                currentQuery?.Cancel();
                rowTimer.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

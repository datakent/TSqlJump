#nullable disable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace TSqlJump.Diagram
{
    /// <summary>
    /// Container'ları ve aralarındaki ilişki çizgilerini taşıyan alan.
    /// Bir detay aynı anda tek bir master'a göre süzülür: en son hangi master'da gezinildiyse ona göre.
    /// </summary>
    public sealed partial class DiagramCanvas : Panel
    {
        private readonly List<TableContainer> containers = new List<TableContainer>();
        private readonly List<Relation> relations = new List<Relation>();
        private readonly HashSet<string> adding = new HashSet<string>();
        private readonly ToolTip tip = new ToolTip();
        private Func<DbConnection> connectionFactory;
        private List<ForeignKeyInfo> foreignKeys = new List<ForeignKeyInfo>();
        private Relation hovered;
        private Point panStart, panOrigin;
        private bool panning, panned;
        private int session;

        public DiagramCanvas()
        {
            AutoScroll = true;
            AllowDrop = true;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Ui.Canvas;
        }

        public DiagramOptions Options { get; } = new DiagramOptions();

        public event Action<string> Error;

        public int TableCount => containers.Count;

        /// <summary>Açık düzenleme kutularını kapatır; kaydedilmemiş veri değişikliği olan tabloları döndürür.</summary>
        public List<string> FinishEditing() =>
            containers.Where(c => c.FinishEditing()).Select(c => c.Table.DisplayName).ToList();

        /// <summary>Kaydedilmemiş veri değişikliği varsa sorar. false: kullanıcı vazgeçti.</summary>
        public bool ConfirmLosingEdits()
        {
            List<string> changed = FinishEditing();
            return changed.Count == 0 || MessageBox.Show(this,
                "These tables have changes that were not saved to the database:\r\n\r\n" + string.Join("\r\n", changed) + "\r\n\r\nDiscard the changes?",
                "Unsaved changes", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
        }

        /// <summary>Diyagrama tablo eklendi ya da çıkarıldı.</summary>
        public event EventHandler TablesChanged;

        /// <summary>Bir tablo penceresinin başlığına sağ tıklandı.</summary>
        public event Action<TableName, Control, Point> TableMenuRequested;

        public TableState GetState(TableName name)
        {
            if (Find(name) != null) return TableState.OnDiagram;
            return foreignKeys.Any(f => !f.IsSelfReference &&
                    ((name.Is(f.Parent.Schema, f.Parent.Name) && Find(f.Child) != null) ||
                     (name.Is(f.Child.Schema, f.Child.Name) && Find(f.Parent) != null)))
                ? TableState.Related : TableState.None;
        }

        public void Connect(Func<DbConnection> factory, List<ForeignKeyInfo> keys)
        {
            Clear();
            connectionFactory = factory;
            foreignKeys = keys;
        }

        public void Clear()
        {
            session++;
            adding.Clear();
            StopPicking();
            DismissResult();
            RestoreMaximized();
            foreach (TableContainer c in containers) { Controls.Remove(c); c.Dispose(); }
            containers.Clear();
            relations.Clear();
            Invalidate();
            TablesChanged?.Invoke(this, EventArgs.Empty);
        }

        // ---------- Tablo ekleme / çıkarma ----------

        /// <param name="at">Bırakılan nokta (ekran alanına göre). null ise uygun boş yer bulunur.</param>
        public async Task AddTableAsync(TableName name, Point? at = null)
        {
            if (connectionFactory == null) return;

            TableContainer existing = Find(name);
            if (existing != null)
            {
                if (existing == maximized) return;
                RestoreMaximized();
                Reveal(existing);
                return;
            }

            string key = Sql.Quote(name.Schema) + Sql.Quote(name.Name);
            if (!adding.Add(key)) return;

            int mine = session;
            Func<DbConnection> factory = connectionFactory;
            TableInfo table;
            try
            {
                table = await Task.Run(() => new SchemaReader(factory).ReadTable(name));
            }
            catch (Exception ex)
            {
                if (mine == session && !IsDisposed) Error?.Invoke(ex.Message);
                return;
            }
            finally { if (mine == session) adding.Remove(key); }

            if (mine != session || IsDisposed) return;

            RestoreMaximized();
            TableContainer container = CreateContainer(table);
            AddRelations(container);
            container.Location = at ?? FindFreePlace(container);
            Controls.Add(container);
            Reveal(container);
            Invalidate();
            container.LoadFirstPage();
            TablesChanged?.Invoke(this, EventArgs.Empty);
        }

        private TableContainer CreateContainer(TableInfo table)
        {
            var container = new TableContainer(table, foreignKeys, connectionFactory, Options);
            container.RowChanged += OnRowChanged;
            container.Activated += (s, e) => Activate(container);
            container.CloseRequested += (s, e) => Remove(container);
            container.RelatedRequested += (s, e) => ShowRelatedMenu(container);
            container.MaximizeRequested += (s, e) => ToggleMaximized(container);
            container.ColumnPicked += column => Pick(container, column);
            container.TitleMenuRequested += (source, location) => TableMenuRequested?.Invoke(new TableName(table.Schema, table.Name), source, location);
            container.Picking = IsPicking;
            containers.Add(container);
            return container;
        }

        // ---------- Tam ekran ----------

        private TableContainer maximized;
        private Point scrollBeforeMaximize;

        private void ToggleMaximized(TableContainer container)
        {
            if (container == maximized) { RestoreMaximized(); return; }
            RestoreMaximized();
            if (Parent == null) return;

            // Diyagramın üstüne, kaydırılan alanın dışına alınır; böylece kaydırma ve öteki tablolar etkilenmez.
            Point scroll = AutoScrollPosition;
            scrollBeforeMaximize = new Point(-scroll.X, -scroll.Y);
            maximized = container;
            container.SetMaximized(new Rectangle(container.Left - scroll.X, container.Top - scroll.Y, container.Width, container.Height));
            Controls.Remove(container);
            Parent.Controls.Add(container);
            FitMaximized();
            container.BringToFront();
            container.Select();
        }

        private void FitMaximized()
        {
            if (maximized != null && maximized.Parent != this) maximized.Bounds = Bounds;
        }

        /// <summary>Diyagram alanı boyut değiştirince tam ekran container da uyar.</summary>
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            FitMaximized();
        }

        private void RestoreMaximized()
        {
            if (maximized == null) return;

            TableContainer container = maximized;
            maximized = null;
            Rectangle normal = container.NormalBounds.Value;
            container.SetMaximized(null);
            container.Parent?.Controls.Remove(container);
            Controls.Add(container);
            Point scroll = AutoScrollPosition;
            container.Bounds = new Rectangle(normal.X + scroll.X, normal.Y + scroll.Y, normal.Width, normal.Height);
            container.BringToFront();
            AutoScrollPosition = scrollBeforeMaximize;
            container.Select();
            Invalidate();
        }

        public bool IsEmpty => containers.Count == 0;

        private TableContainer Find(TableName name) =>
            containers.FirstOrDefault(c => name.Is(c.Table.Schema, c.Table.Name));

        private void AddRelations(TableContainer added)
        {
            foreach (ForeignKeyInfo fk in foreignKeys)
            {
                if (fk.IsSelfReference) continue;   // tek grid içinde ağaç olarak gösterilir

                TableContainer parent = Find(fk.Parent), child = Find(fk.Child);
                if (parent == null || child == null || (parent != added && child != added)) continue;

                var relation = new Relation { ForeignKey = fk, Parent = parent, Child = child };
                relations.Add(relation);
                if (child.Driver == null && !WouldLoop(relation))
                    child.SetDriver(relation);
            }
        }

        private void Remove(TableContainer container)
        {
            if (container == maximized) RestoreMaximized();
            if (container == pickedTable) StopPicking();
            if (result != null && (container == Find(result.Parent) || container == Find(result.Child))) DismissResult();
            containers.Remove(container);
            var restricted = relations.Where(r => r.Child == container && r.Join != JoinMode.Left).Select(r => r.Parent).Distinct().ToList();
            relations.RemoveAll(r => r.Parent == container || r.Child == container);
            UpdateRequiredDetails();

            var orphans = containers.Where(c => c.Driver != null && c.Driver.Parent == container).ToList();
            Controls.Remove(container);
            container.Dispose();

            foreach (TableContainer child in orphans)
            {
                child.SetDriver(null);
                child.SetDriver(relations.FirstOrDefault(r => r.Child == child && !WouldLoop(r)));
                child.LoadFirstPage();
            }
            foreach (TableContainer parent in restricted) parent.LoadFirstPage();
            hovered = null;
            Invalidate();
            TablesChanged?.Invoke(this, EventArgs.Empty);
        }

        // ---------- Otomatik filtre ----------

        private void OnRowChanged(object sender, RowChangedEventArgs e)
        {
            var parent = (TableContainer)sender;

            foreach (Relation relation in relations.Where(r => r.Parent == parent).ToList())
            {
                // Kayıt düzenlendi ama bağın kolonlarına dokunulmadı: detaylar olduğu gibi kalır.
                if (e.ChangedColumns != null && !relation.ForeignKey.ParentColumns.Any(e.ChangedColumns.Contains)) continue;

                bool switched = false;

                // İki tablo arasında birden fazla FK varsa kullanıcının seçtiği çizgi korunur.
                if (e.ByUser && relation.Child.Driver?.Parent != parent && !WouldLoop(relation))
                {
                    relation.Child.SetDriver(relation);
                    switched = true;
                }

                if (relation.IsActive && (switched || e.DifferentRow))
                    relation.Child.LoadFirstPage();
            }
            Invalidate();
        }

        /// <summary>Inner / Right bağların master tarafındaki "detayı olmalı" koşullarını yeniler.</summary>
        private void UpdateRequiredDetails()
        {
            foreach (TableContainer container in containers)
            {
                container.RequiredDetails.Clear();
                container.RequiredDetails.AddRange(relations
                    .Where(r => r.Parent == container && r.Join != JoinMode.Left).Select(r => r.ForeignKey));
            }
        }

        private void SetJoin(Relation relation, JoinMode mode)
        {
            if (relation.Join == mode) return;
            relation.Join = mode;
            UpdateRequiredDetails();
            relation.Parent.LoadFirstPage();    // etkin bağda detay, master yüklenince peşinden gelir
            Invalidate();
        }

        private void RemoveRelation(Relation relation)
        {
            bool wasActive = relation.IsActive;
            relations.Remove(relation);
            if (result != null && result.HasSameColumns(relation.ForeignKey)) DismissResult();
            hovered = null;
            UpdateRequiredDetails();

            if (wasActive)
            {
                relation.Child.SetDriver(null);
                relation.Child.SetDriver(relations.FirstOrDefault(r => r.Child == relation.Child && !WouldLoop(r)));
                relation.Child.LoadFirstPage();
            }
            if (relation.Join != JoinMode.Left) relation.Parent.LoadFirstPage();
            Invalidate();
        }

        /// <summary>Kullanıcının kendi kurduğu, yalnızca diyagramda var olan ilişki.</summary>
        public void NewRelation(TableContainer start = null)
        {
            if (containers.Count == 0) { Error?.Invoke("Add the tables to the diagram first."); return; }

            TableContainer master = start ?? containers.FirstOrDefault(c => c.Active) ?? containers[0];
            TableContainer detail = containers.LastOrDefault(c => c != master) ?? master;

            using (var form = new RelationForm(containers.Select(c => c.Table), master.Table, detail.Table))
            {
                if (form.ShowDialog(FindForm()) != DialogResult.OK) return;

                AddVirtualRelation(form.Result, form.Join);
            }
        }

        private void ShowRelationMenu(Relation relation, Point location)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem(relation.ToString().Replace("&", "&&")) { Enabled = false });
            menu.Items.Add(new ToolStripMenuItem("Filter details through this relation", null, (s, e) => ToggleRelation(relation)) { Checked = relation.IsActive });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Left: all master rows", null, (s, e) => SetJoin(relation, JoinMode.Left)) { Checked = relation.Join == JoinMode.Left });
            menu.Items.Add(new ToolStripMenuItem("Inner: only masters with details", null, (s, e) => SetJoin(relation, JoinMode.Inner)) { Checked = relation.Join == JoinMode.Inner });
            menu.Items.Add(new ToolStripMenuItem("Right: also details without a master", null, (s, e) => SetJoin(relation, JoinMode.Right)) { Checked = relation.Join == JoinMode.Right });

            if (relation.ForeignKey.IsVirtual)
            {
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Swap master and detail", null, (s, e) => ReverseRelation(relation));
                menu.Items.Add("Remove relation", null, (s, e) => RemoveRelation(relation));
            }

            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(this, location);
        }

        // ---------- Kaydetme / açma ----------

        public XDocument Save()
        {
            Point origin = AutoScrollPosition;
            return new XDocument(new XElement("diagram", new XAttribute("version", DiagramFile.Version),
                containers.Select(c => c.SaveState(origin)),
                relations.Select(r => new XElement("relation",
                    new XAttribute("join", r.Join), new XAttribute("active", r.IsActive),
                    r.ForeignKey.IsVirtual ? new XAttribute("virtual", true) : null,
                    DiagramFile.SaveName("masterTable", r.ForeignKey.Parent), DiagramFile.SaveName("detailTable", r.ForeignKey.Child),
                    DiagramFile.SaveColumns(r.ForeignKey)))));
        }

        /// <returns>Veritabanında artık bulunmadığı için atlananlar.</returns>
        public async Task<List<string>> OpenAsync(XDocument document)
        {
            XElement root = document.Root;
            if (root == null || root.Name != "diagram") throw new FormatException("This is not a diagram file.");
            if (((int?)root.Attribute("version") ?? 0) > DiagramFile.Version) throw new FormatException("This diagram was saved by a newer version.");
            if (connectionFactory == null) throw new InvalidOperationException("Connect to a database first.");

            Func<DbConnection> factory = connectionFactory;
            int mine = session;
            var skipped = new List<string>();
            var states = root.Elements("table").ToList();

            var tables = await Task.Run(() =>
            {
                var reader = new SchemaReader(factory);
                return states.Select(state =>
                {
                    TableName name = DiagramFile.ReadName(state);
                    try { return reader.ReadTable(name); }
                    catch (InvalidOperationException) { lock (skipped) skipped.Add("table " + name); return null; }
                }).ToList();
            });
            if (IsDisposed || mine != session) return skipped;

            Clear();
            SuspendLayout();

            for (int i = 0; i < states.Count; i++)
            {
                if (tables[i] == null || Find(new TableName(tables[i].Schema, tables[i].Name)) != null) continue;
                TableContainer container = CreateContainer(tables[i]);
                container.RestoreState(states[i]);
                container.SettleAfterLoad = true;
                container.Location = new Point(Ui.Px(Math.Max(0, (int?)states[i].Attribute("x") ?? 0)), Ui.Px(Math.Max(0, (int?)states[i].Attribute("y") ?? 0)));
                AddRelations(container);
                Controls.Add(container);
            }

            // FK'lar yukarıda kendiliğinden bulundu; şimdi kayıtlı durumları uygulanır.
            foreach (TableContainer container in containers) container.SetDriver(null);
            var active = new List<Relation>();
            var known = new List<Relation>();

            foreach (XElement saved in root.Elements("relation"))
            {
                TableName parentName = DiagramFile.ReadName(saved.Element("masterTable")), childName = DiagramFile.ReadName(saved.Element("detailTable"));
                TableContainer parent = parentName == null ? null : Find(parentName), child = childName == null ? null : Find(childName);
                if (parent == null || child == null) continue;   // tablosu zaten atlandı

                ForeignKeyInfo fk = DiagramFile.ReadColumns(saved, parent.Table, child.Table);
                Relation relation = fk == null ? null : relations.FirstOrDefault(r => r.ForeignKey.HasSameColumns(fk));

                if (relation == null && fk != null && ((bool?)saved.Attribute("virtual") ?? false))
                {
                    relation = new Relation { ForeignKey = fk, Parent = parent, Child = child };
                    relations.Add(relation);
                }
                if (relation == null) { skipped.Add("relation " + parentName + " → " + childName); continue; }

                relation.Join = Enum.TryParse((string)saved.Attribute("join"), out JoinMode join) ? join : JoinMode.Left;
                known.Add(relation);
                if ((bool?)saved.Attribute("active") ?? false) active.Add(relation);
            }

            // Kayıttan sonra veritabanına eklenmiş FK'lar da boşta kalan detayları süzebilir.
            foreach (Relation relation in active.Concat(relations.Except(known)))
                if (relation.Child.Driver == null && !WouldLoop(relation)) relation.Child.SetDriver(relation);

            // Çizgi uçlarının sırası dosyadaki gibi kalsın.
            List<Relation> ordered = known.Distinct().Concat(relations.Except(known)).ToList();
            relations.Clear();
            relations.AddRange(ordered);

            UpdateRequiredDetails();
            ResumeLayout(true);
            Invalidate();
            TablesChanged?.Invoke(this, EventArgs.Empty);

            // Detaylar, master'ları yüklenince peşlerinden yüklenir.
            foreach (TableContainer container in containers.Where(c => c.Driver == null).ToList()) container.LoadFirstPage();
            return skipped;
        }

        /// <summary>Bu bağ etkin olursa süzme zinciri kendi üstüne döner mi?</summary>
        private static bool WouldLoop(Relation relation)
        {
            for (TableContainer c = relation.Parent; c != null; c = c.Driver?.Parent)
                if (c == relation.Child) return true;
            return false;
        }

        private void ToggleRelation(Relation relation)
        {
            if (relation.IsActive) relation.Child.SetDriver(null);
            else if (WouldLoop(relation)) { Error?.Invoke("This relation would filter the tables in a loop."); return; }
            else relation.Child.SetDriver(relation);

            relation.Child.LoadFirstPage();
            Invalidate();
        }

        private void Activate(TableContainer container)
        {
            foreach (TableContainer c in containers) c.Active = c == container;
            if (Controls.GetChildIndex(container, false) > 0) container.BringToFront();
        }

        private void Reveal(TableContainer container)
        {
            // Odak arama kutusunda kalır; peş peşe tablo eklenebilsin.
            Activate(container);
            Point position = AutoScrollPosition;
            Rectangle view = ClientRectangle;
            int x = -position.X, y = -position.Y;
            if (container.Right > view.Right) x += container.Right - view.Right + Ui.Px(20);
            if (container.Left < 0 || container.Width > view.Width) x = container.Left - position.X - Ui.Px(20);
            if (container.Bottom > view.Bottom) y += container.Bottom - view.Bottom + Ui.Px(20);
            if (container.Top < 0 || container.Height > view.Height) y = container.Top - position.Y - Ui.Px(20);
            AutoScrollPosition = new Point(Math.Max(0, x), Math.Max(0, y));
            Invalidate();
        }

        // ---------- Yerleşim ----------

        /// <summary>
        /// İlişkili tablo bağlı olduğu tablonun yanına, orası doluysa ekrandaki en yakın boşluğa konur. İlişkisiz tablo
        /// ekrandaki ilk boşluğa gider: önce sağa, sığmazsa alt sıraya. Ekranda yer yoksa aşağı doğru ilk boş yere iner.
        /// </summary>
        private Point FindFreePlace(TableContainer added)
        {
            int gap = Ui.Px(80);
            Relation up = relations.FirstOrDefault(r => r.Child == added), down = relations.FirstOrDefault(r => r.Parent == added);
            List<Rectangle> others = containers.Where(c => c != added).Select(c => c.Bounds).ToList();
            if (others.Count == 0) return new Point(Ui.Px(24), Ui.Px(24));

            Point? beside = up != null ? new Point(up.Parent.Right + gap, up.Parent.Top)
                : down != null ? new Point(down.Child.Left - gap - added.Width, down.Child.Top) : (Point?)null;
            bool reachable = beside != null && beside.Value.X >= AutoScrollPosition.X;     // diyagramın sol kenarından öteye kaydırılamaz
            if (reachable && !others.Any(new Rectangle(beside.Value, added.Size).IntersectsWith)) return beside.Value;

            List<Point> visible = VisiblePlaces(added.Size, others);
            if (visible.Count > 0)
                return beside == null ? visible[0] : visible.OrderBy(p => Distance(p, beside.Value)).First();

            // Yeni sıra, ekranda görünen tabloların en solundan başlar.
            Rectangle last = others[others.Count - 1];
            int left = others.Where(o => o.Left >= 0 && o.Left < ClientSize.Width).Select(o => o.Left).DefaultIfEmpty(last.Left).Min();
            var place = new Rectangle(reachable ? beside.Value : new Point(left, last.Bottom + Ui.Px(40)), added.Size);
            for (int hit; (hit = others.FindIndex(place.IntersectsWith)) >= 0;)
                place.Y = others[hit].Bottom + Ui.Px(40);
            return place.Location;
        }

        /// <summary>Tablonun şu an ekranda bütünüyle görüneceği boş yerler, yukarıdan aşağı ve soldan sağa. Mevcut tablolarla hizalı olanlar öndedir.</summary>
        private List<Point> VisiblePlaces(Size size, List<Rectangle> others)
        {
            int margin = Ui.Px(24), gap = Ui.Px(40);
            var view = ClientRectangle;
            // Bağ çizgileri için geniş aralık yeğlenir; sığmıyorsa dar aralık da olur.
            var lefts = others.Select(o => o.Left).Concat(others.Select(o => o.Right + 2 * gap)).Concat(new[] { margin }).OrderBy(x => x)
                .Concat(others.Select(o => o.Right + gap).OrderBy(x => x)).Distinct().ToList();
            var alignedTops = others.Select(o => o.Top).Concat(others.Select(o => o.Bottom + gap)).Distinct().OrderBy(y => y);

            return alignedTops.Concat(new[] { margin })
                .SelectMany(y => lefts.Select(x => new Rectangle(new Point(x, y), size)))
                .Where(place => view.Contains(place) && !others.Any(Rectangle.Inflate(place, margin, margin).IntersectsWith))
                .Select(place => place.Location).ToList();
        }

        private static double Distance(Point a, Point b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

        private void ShowRelatedMenu(TableContainer container)
        {
            var menu = new ContextMenuStrip();
            AddGroup(menu, "Master tables", foreignKeys.Where(f => !f.IsSelfReference && f.Child.Is(container.Table.Schema, container.Table.Name)), f => f.Parent, f => f.ChildColumns);
            AddGroup(menu, "Detail tables", foreignKeys.Where(f => !f.IsSelfReference && f.Parent.Is(container.Table.Schema, container.Table.Name)), f => f.Child, f => f.ChildColumns);
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("New relation…", null, (s, e) => NewRelation(container));

            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(container.RelatedAnchor, new Point(0, container.RelatedAnchor.Height));
        }

        private void AddGroup(ContextMenuStrip menu, string title, IEnumerable<ForeignKeyInfo> keys,
            Func<ForeignKeyInfo, TableName> target, Func<ForeignKeyInfo, List<string>> columns)
        {
            List<ForeignKeyInfo> list = keys.OrderBy(k => target(k).ToString()).ToList();
            if (list.Count == 0) return;

            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem(title) { Enabled = false });
            foreach (ForeignKeyInfo fk in list)
            {
                TableName name = target(fk);
                string text = (name + "  (" + string.Join(", ", columns(fk)) + ")").Replace("&", "&&");
                menu.Items.Add(new ToolStripMenuItem(text, null, async (s, e) => await AddTableAsync(name)) { Checked = Find(name) != null });
            }
        }

        // ---------- Çizgiler ----------

        private sealed class Route : IDisposable
        {
            public GraphicsPath Path = new GraphicsPath();
            public PointF From, To, Middle;
            public int FromSide, ToSide;    // +1: sağ kenar, -1: sol kenar
            public void Dispose() => Path.Dispose();
        }

        private Route GetRoute(Relation relation)
        {
            Rectangle a = relation.Parent.Bounds, b = relation.Child.Bounds;
            var route = new Route();

            if (b.Left >= a.Right) { route.FromSide = 1; route.ToSide = -1; }
            else if (a.Left >= b.Right) { route.FromSide = -1; route.ToSide = 1; }
            else route.FromSide = route.ToSide = 1;     // üst üste duruyorlarsa ikisinin de sağından dolaş

            route.From = EdgePoint(relation, relation.Parent, a, route.FromSide);
            route.To = EdgePoint(relation, relation.Child, b, route.ToSide);

            float reach = Math.Max(Ui.Px(30), Math.Abs(route.To.X - route.From.X) / 2);
            float around = Math.Max(a.Right, b.Right) + Ui.Px(90);
            bool sameSide = route.FromSide == route.ToSide;
            var c1 = new PointF(sameSide ? around : route.From.X + route.FromSide * reach, route.From.Y);
            var c2 = new PointF(sameSide ? around : route.To.X + route.ToSide * reach, route.To.Y);
            route.Path.AddBezier(route.From, c1, c2, route.To);
            route.Middle = new PointF((route.From.X + 3 * c1.X + 3 * c2.X + route.To.X) / 8, (route.From.Y + 3 * c1.Y + 3 * c2.Y + route.To.Y) / 8);
            return route;
        }

        /// <summary>Aynı container'a gelen çizgilerin uçlarını kenar boyunca dağıtır.</summary>
        private PointF EdgePoint(Relation relation, TableContainer container, Rectangle bounds, int side)
        {
            var own = relations.Where(r => r.Parent == container || r.Child == container).ToList();
            float step = Math.Min(Ui.Px(26), (bounds.Height - Ui.Px(40)) / (float)Math.Max(1, own.Count));
            float y = bounds.Top + bounds.Height / 2f + (own.IndexOf(relation) - (own.Count - 1) / 2f) * step;
            return new PointF(side > 0 ? bounds.Right : bounds.Left, y);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;

            if (containers.Count == 0)
            {
                TextRenderer.DrawText(g, "Search for a table (Ctrl+F) and press Enter, or drag it here.", Font, ClientRectangle, Ui.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (Relation relation in relations)
                using (Route route = GetRoute(relation))
                    PaintRelation(g, relation, route);
        }

        private void PaintRelation(Graphics g, Relation relation, Route route)
        {
            Color color = relation == hovered ? Ui.ActiveBorder : relation.IsActive ? Ui.Line : Ui.InactiveLine;
            float s = Ui.Px(100) / 100f;

            using (var pen = new Pen(color, (relation == hovered ? 2.4f : 1.7f) * s))
            {
                if (relation.ForeignKey.IsVirtual) pen.DashPattern = new[] { 5f, 3.5f };
                g.DrawPath(pen, route.Path);
                pen.DashStyle = DashStyle.Solid;

                One(g, pen, route.From, route.FromSide, s);                                  // master: 1
                if (relation.ForeignKey.IsOneToOne) One(g, pen, route.To, route.ToSide, s);  // detay: 1
                else
                {
                    float tip = route.To.X + route.ToSide * 13 * s;                          // detay: N (kaz ayağı)
                    g.DrawLine(pen, tip, route.To.Y, route.To.X, route.To.Y - 6 * s);
                    g.DrawLine(pen, tip, route.To.Y, route.To.X, route.To.Y + 6 * s);
                }

                Label(g, "1", route.From, route.FromSide, color, s);
                Label(g, relation.ForeignKey.IsOneToOne ? "1" : "N", route.To, route.ToSide, color, s);

                if (relation.IsActive)
                    PaintArrow(g, route, color, s);
                if (relation.Join != JoinMode.Left)
                    PaintJoin(g, relation.Join == JoinMode.Inner ? "inner" : "right", route.Middle, color, s);
            }
        }

        private static void One(Graphics g, Pen pen, PointF at, int side, float s)
        {
            float x = at.X + side * 8 * s;
            g.DrawLine(pen, x, at.Y - 6 * s, x, at.Y + 6 * s);
        }

        private void Label(Graphics g, string text, PointF at, int side, Color color, float s)
        {
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, Font, brush, at.X + side * 19 * s, at.Y - 10 * s, format);
        }

        private void PaintJoin(Graphics g, string text, PointF middle, Color color, float s)
        {
            SizeF size = g.MeasureString(text, Font);
            var area = new RectangleF(middle.X - size.Width / 2 - 2 * s, middle.Y + 8 * s, size.Width + 4 * s, size.Height + 2 * s);
            using (var back = new SolidBrush(Color.White))
            using (var pen = new Pen(color))
            using (var brush = new SolidBrush(color))
            {
                g.FillRectangle(back, area);
                g.DrawRectangle(pen, area.X, area.Y, area.Width, area.Height);
                g.DrawString(text, Font, brush, area.X + 2 * s, area.Y + s);
            }
        }

        private static void PaintArrow(Graphics g, Route route, Color color, float s)
        {
            // Süzme yönü: master'dan detaya
            GraphicsState state = g.Save();
            float dx = route.To.X - route.From.X, dy = route.To.Y - route.From.Y;
            float angle = route.FromSide == route.ToSide ? (dy >= 0 ? 90 : -90) : (float)(Math.Atan2(dy, dx / 2) * 180 / Math.PI);
            g.TranslateTransform(route.Middle.X, route.Middle.Y);
            g.RotateTransform(angle);
            using (var brush = new SolidBrush(color))
                g.FillPolygon(brush, new[] { new PointF(6 * s, 0), new PointF(-5 * s, -5 * s), new PointF(-5 * s, 5 * s) });
            g.Restore(state);
        }

        private Relation HitTest(Point point)
        {
            using (var wide = new Pen(Color.Black, Ui.Px(14)))
                foreach (Relation relation in relations)
                    using (Route route = GetRoute(relation))
                        if (route.Path.IsOutlineVisible(point, wide)) return relation;
            return null;
        }

        // ---------- Fare ----------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                Relation relation = HitTest(e.Location);
                if (relation != null) ShowRelationMenu(relation, e.Location);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            panning = true;
            panned = false;
            panStart = e.Location;
            panOrigin = AutoScrollPosition;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (panning)
            {
                int dx = e.X - panStart.X, dy = e.Y - panStart.Y;
                if (!panned && Math.Abs(dx) + Math.Abs(dy) < Ui.Px(5)) return;
                panned = true;
                AutoScrollPosition = new Point(-panOrigin.X - dx, -panOrigin.Y - dy);
                Invalidate();
                return;
            }

            Relation hit = HitTest(e.Location);
            if (hit == hovered) return;
            hovered = hit;
            Cursor = hit == null ? Cursors.Default : Cursors.Hand;
            tip.SetToolTip(this, hit == null ? null : hit.ForeignKey.Describe() + Environment.NewLine +
                (hit.IsActive ? "Click: stop filtering through this relation" : "Click: filter through this relation") + Environment.NewLine + "Right-click: join type and more");
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!panning) return;
            panning = false;
            Relation hit = panned ? null : HitTest(e.Location);
            if (hit != null) ToggleRelation(hit);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hovered == null) return;
            hovered = null;
            Invalidate();
        }

        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }

        /// <summary>Odak değişince panel kendiliğinden kaymasın.</summary>
        protected override Point ScrollToControl(Control activeControl) => DisplayRectangle.Location;

        protected override void OnDragEnter(DragEventArgs e)
        {
            e.Effect = connectionFactory != null && e.Data.GetDataPresent(typeof(TableName)) ? DragDropEffects.Copy : DragDropEffects.None;
            base.OnDragEnter(e);
        }

        protected override async void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            if (!(e.Data.GetData(typeof(TableName)) is TableName name)) return;
            Point p = PointToClient(new Point(e.X, e.Y));
            await AddTableAsync(name, new Point(Math.Max(AutoScrollPosition.X, p.X - Ui.Px(40)), Math.Max(AutoScrollPosition.Y, p.Y - Ui.Px(12))));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { session++; tip.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

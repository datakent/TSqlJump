#nullable disable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    /// <summary>Diyagrama özel bağların kurulması: iki kolona tıklayarak ("1..2") ya da yapıştırılan sorgudan.</summary>
    public sealed partial class DiagramCanvas
    {
        // ---------- Bağ tanımı ----------

        /// <summary>
        /// İki kolon kümesinden bağ üretir. Kayıtları tekil olan taraf master olur;
        /// ikisi de tekilse 1-1'dir, belli değilse ilk verilen taraf master sayılır.
        /// </summary>
        private static ForeignKeyInfo Link(TableInfo first, IList<ColumnInfo> firstColumns, TableInfo second, IList<ColumnInfo> secondColumns)
        {
            bool firstUnique = first.IsUnique(firstColumns), secondUnique = second.IsUnique(secondColumns);
            bool swap = secondUnique && !firstUnique;
            var fk = new ForeignKeyInfo
            {
                Name = "",
                IsVirtual = true,
                IsOneToOne = first != second && firstUnique && secondUnique,
                Parent = swap ? new TableName(second.Schema, second.Name) : new TableName(first.Schema, first.Name),
                Child = swap ? new TableName(first.Schema, first.Name) : new TableName(second.Schema, second.Name)
            };
            fk.ParentColumns.AddRange((swap ? secondColumns : firstColumns).Select(c => c.Name));
            fk.ChildColumns.AddRange((swap ? firstColumns : secondColumns).Select(c => c.Name));
            return fk;
        }

        private Relation FindRelation(ForeignKeyInfo fk)
        {
            ForeignKeyInfo reversed = fk.Reverse();
            return relations.FirstOrDefault(r => r.ForeignKey.HasSameColumns(fk) || r.ForeignKey.HasSameColumns(reversed));
        }

        private bool AddVirtualRelation(ForeignKeyInfo fk, JoinMode join)
        {
            if (fk.IsSelfReference)
            {
                Find(fk.Parent).AddTree(fk, true);
                return true;
            }

            if (FindRelation(fk) != null)
            {
                Error?.Invoke("This relation is already on the diagram.");
                return false;
            }

            var relation = new Relation { ForeignKey = fk, Parent = Find(fk.Parent), Child = Find(fk.Child), Join = join };
            relations.Add(relation);
            UpdateRequiredDetails();
            if (WouldLoop(relation)) Error?.Invoke("The relation was added, but it does not filter: it would close a loop.");
            else relation.Child.SetDriver(relation);

            if (relation.Join != JoinMode.Left) relation.Parent.LoadFirstPage();
            else relation.Child.LoadFirstPage();
            Invalidate();
            return true;
        }

        /// <summary>Kullanıcının kurduğu bağda master ile detayın yerini değiştirir.</summary>
        private void ReverseRelation(Relation relation)
        {
            RemoveRelation(relation);
            AddVirtualRelation(relation.ForeignKey.Reverse(), relation.Join);
        }

        // ---------- "1..2" ----------

        private TableContainer pickedTable;
        private ColumnInfo pickedColumn;

        public bool IsPicking { get; private set; }

        /// <summary>Seçim başladı, ilerledi ya da bitti.</summary>
        public event EventHandler PickingChanged;

        /// <summary>Kullanıcıya şu anda ne yapması gerektiğini söyler.</summary>
        public string PickingHint =>
            pickedColumn == null ? "1   Click the first column" : "2   " + pickedTable.Table.DisplayName + "." + pickedColumn.Name + "   →   click the column to link it to";

        private ForeignKeyInfo result;      // "1..2" ile son kurulan bağ
        private bool resultSwapped;

        /// <summary>Kurulan bağın yönünü ve yön tahminse nedenini söyler; gösterilecek bağ yoksa null.</summary>
        public string PickingResult
        {
            get
            {
                if (result == null) return null;

                TableInfo master = Find(result.Parent).Table, detail = Find(result.Child).Table;
                bool masterUnique = master.IsUnique(result.ParentColumns.Select(master.FindColumn).ToList());
                bool detailUnique = detail.IsUnique(result.ChildColumns.Select(detail.FindColumn).ToList());
                bool tree = result.IsSelfReference;

                // Tekil olmayan master'a "1" demek yanıltır; o durumda sayılar yazılmaz.
                string text = (tree ? master.DisplayName + " tree:   " + result.ParentColumns[0] : master.DisplayName) + (masterUnique ? " (1)" : "") + "   →   " +
                    (tree ? result.ChildColumns[0] : detail.DisplayName) + (!masterUnique ? "" : detailUnique ? " (1)" : " (N)");
                if (resultSwapped || masterUnique != detailUnique) return text;
                return text + "        " + (masterUnique ? "Both columns are unique" : "No unique column") + ", first click is " + (tree ? "the parent" : "master");
            }
        }

        /// <summary>Veritabanındaki bir FK'ya karşılık gelen ağaç çevrilemez.</summary>
        public bool CanSwapResult => result != null && (!result.IsSelfReference || !foreignKeys.Any(f => f.HasSameColumns(result)));

        public void SwapResult()
        {
            if (!CanSwapResult) return;

            ForeignKeyInfo old = result;
            result = old.Reverse();
            resultSwapped = true;
            PickingChanged?.Invoke(this, EventArgs.Empty);

            if (old.IsSelfReference) Find(old.Parent).ReverseTree(old);
            else ReverseRelation(FindRelation(old));
        }

        public void DismissResult()
        {
            if (result == null) return;
            result = null;
            PickingChanged?.Invoke(this, EventArgs.Empty);
        }

        public void StartPicking()
        {
            if (containers.Count == 0) { Error?.Invoke("Add the tables to the diagram first."); return; }

            RestoreMaximized();     // ikinci tablo görünür olsun
            foreach (TableContainer c in containers) { c.FinishEditing(); c.Picking = true; }
            result = null;
            IsPicking = true;
            Focus();                // Esc diyagrama gelsin
            PickingChanged?.Invoke(this, EventArgs.Empty);
        }

        public void StopPicking()
        {
            if (!IsPicking) return;
            EndPicking();
            PickingChanged?.Invoke(this, EventArgs.Empty);
        }

        private void EndPicking()
        {
            IsPicking = false;
            pickedTable?.MarkPicked(null);
            pickedTable = null;
            pickedColumn = null;
            foreach (TableContainer c in containers) c.Picking = false;
        }

        private void Pick(TableContainer container, ColumnInfo column)
        {
            if (!IsPicking) return;
            if (!column.IsComparable) { Error?.Invoke(column.Name + " (" + column.TypeDisplay + ") cannot be used in a relation."); return; }

            if (pickedColumn == null)
            {
                pickedTable = container;
                pickedColumn = column;
                container.MarkPicked(column);
                PickingChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (pickedTable == container && pickedColumn == column)     // aynı kolona yeniden tıklamak seçimi geri alır
            {
                container.MarkPicked(null);
                pickedTable = null;
                pickedColumn = null;
                PickingChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (!pickedColumn.CanCompareWith(column))
            {
                Error?.Invoke(pickedColumn.Name + " (" + pickedColumn.TypeDisplay + ") and " + column.Name + " (" + column.TypeDisplay + ") cannot be compared.");
                return;
            }

            ForeignKeyInfo fk = Link(pickedTable.Table, new[] { pickedColumn }, container.Table, new[] { column });
            EndPicking();
            if (fk.IsSelfReference || FindRelation(fk) == null)
            {
                result = fk;
                resultSwapped = false;
            }
            PickingChanged?.Invoke(this, EventArgs.Empty);
            AddVirtualRelation(fk, JoinMode.Left);
        }

        // ---------- Sorgudan ----------

        private sealed class QueryRelation
        {
            public QuerySource First, Second;
            public readonly List<ColumnInfo> FirstColumns = new List<ColumnInfo>();
            public readonly List<ColumnInfo> SecondColumns = new List<ColumnInfo>();
            public QuerySource Joined;
            public JoinMode Join;
            public ForeignKeyInfo ForeignKey;

            /// <summary>Sorgudaki JOIN yönünü master'a göre çevirir: "detay LEFT JOIN master" bütün detayları tutar.</summary>
            public JoinMode JoinFor(bool masterIsJoined)
            {
                if (!masterIsJoined || Join == JoinMode.Inner) return Join;
                return Join == JoinMode.Left ? JoinMode.Right : JoinMode.Left;
            }
        }

        /// <summary>Sorgudaki tabloları ve bağları diyagrama ekler. Diyagramda zaten olanlar yerinde kalır.</summary>
        /// <param name="resolve">Sorgudaki adın veritabanındaki karşılığı; yoksa null.</param>
        /// <returns>Ne eklendiğinin özeti; bu sırada diyagram değiştiyse null.</returns>
        public async Task<string> AddQueryAsync(SqlLinkReader query, Func<QuerySource, TableName> resolve)
        {
            if (connectionFactory == null) throw new InvalidOperationException("Connect to a database first.");

            var names = new Dictionary<QuerySource, TableName>();
            foreach (QuerySource source in query.Sources)
            {
                TableName name = resolve(source);
                if (name != null) names[source] = name;
            }

            int mine = session;
            Func<DbConnection> factory = connectionFactory;
            List<TableName> missing = names.Values.Where(n => Find(n) == null).GroupBy(Sql.Quote).Select(g => g.First()).ToList();
            List<TableInfo> read = await Task.Run(() => { var reader = new SchemaReader(factory); return missing.Select(reader.ReadTable).ToList(); });
            if (IsDisposed || mine != session) return null;

            RestoreMaximized();
            List<TableInfo> added = read.Where(t => Find(new TableName(t.Schema, t.Name)) == null).ToList();
            var tables = names.ToDictionary(p => p.Key,
                p => Find(p.Value)?.Table ?? added.First(t => p.Value.Is(t.Schema, t.Name)));

            List<QueryRelation> wanted = FindQueryRelations(query, tables, out int unused);
            var fresh = new List<TableContainer>();
            var reload = new HashSet<TableContainer>();

            // Tablolar tek tek eklenenlerle aynı yoldan geçsin diye burada yerleşim bekletilmez (SuspendLayout yok).
            foreach (TableInfo table in MastersFirst(added, wanted))
            {
                TableContainer container = CreateContainer(table);
                fresh.Add(container);
                AddRelations(container);
                foreach (QueryRelation w in wanted) AddQueryRelation(w, wanted, fresh, reload);
                container.ShowOnly(SelectedColumns(query, tables, table, wanted));
                container.SettleAfterLoad = true;
                container.Location = FindFreePlace(container);
                Controls.Add(container);
                reload.Add(container);
            }

            foreach (QueryRelation w in wanted)
            {
                if (w.ForeignKey.IsSelfReference) continue;
                AddQueryRelation(w, wanted, fresh, reload);     // ikisi de zaten diyagramda olan tablolar
                Relation relation = FindRelation(w.ForeignKey);
                bool masterIsJoined = w.Joined != null && tables[w.Joined] == relation.Parent.Table;
                JoinMode join = w.JoinFor(masterIsJoined);
                if (relation.Join == join) continue;
                relation.Join = join;
                reload.Add(relation.Parent);
            }
            UpdateRequiredDetails();

            foreach (QueryRelation w in wanted.Where(w => w.ForeignKey.IsSelfReference))
                Find(w.ForeignKey.Parent).AddTree(w.ForeignKey, true);

            // Detaylar, master'ları yüklenince peşlerinden yüklenir.
            foreach (TableContainer container in reload.Where(c => !HasMasterIn(c, reload)).ToList()) container.LoadFirstPage();
            if (fresh.Count > 0) Reveal(fresh[0]);
            Invalidate();
            TablesChanged?.Invoke(this, EventArgs.Empty);

            return "From the query: " + Count(fresh.Count, "new table") + ", " + Count(wanted.Count, "link") +
                (unused == 0 ? "" : ". " + Count(unused, "condition") + " could not be used as a link");
        }

        /// <summary>Sorgunun SELECT'inde bu tablodan istenen kolonlar; hepsi istendiyse null. Hiçbiri yazılmadıysa bağ kolonları.</summary>
        private static List<ColumnInfo> SelectedColumns(SqlLinkReader query, Dictionary<QuerySource, TableInfo> tables, TableInfo table, List<QueryRelation> wanted)
        {
            if (tables.Any(t => t.Value == table && t.Key.AllColumns)) return null;

            var columns = new List<ColumnInfo>();
            foreach (QueryColumn selected in query.Selected)
                if (FindColumn(selected, tables, out QuerySource source, out ColumnInfo column) && tables[source] == table) columns.Add(column);

            if (columns.Count == 0)
                foreach (QueryRelation relation in wanted)
                {
                    if (tables[relation.First] == table) columns.AddRange(relation.FirstColumns);
                    if (tables[relation.Second] == table) columns.AddRange(relation.SecondColumns);
                }
            return columns;
        }

        private static string Count(int count, string noun) => count + " " + noun + (count == 1 ? "" : "s");

        private static bool HasMasterIn(TableContainer container, HashSet<TableContainer> set)
        {
            for (TableContainer c = container.Driver?.Parent; c != null; c = c.Driver?.Parent)
                if (set.Contains(c)) return true;
            return false;
        }

        private void AddQueryRelation(QueryRelation added, List<QueryRelation> all, List<TableContainer> fresh, HashSet<TableContainer> reload)
        {
            ForeignKeyInfo fk = added.ForeignKey;
            if (fk.IsSelfReference || FindRelation(fk) != null) return;

            TableContainer parent = Find(fk.Parent), child = Find(fk.Child);
            if (parent == null || child == null) return;

            var relation = new Relation { ForeignKey = fk, Parent = parent, Child = child };
            relations.Add(relation);
            // Yeni gelen detayı, sorguda geçmeyen bir FK yerine sorgudaki bağ süzer.
            bool free = child.Driver == null || (fresh.Contains(child) && !all.Any(w => w.ForeignKey.HasSameColumns(child.Driver.ForeignKey)));
            if (!free || WouldLoop(relation)) return;
            child.SetDriver(relation);
            reload.Add(child);
        }

        private List<QueryRelation> FindQueryRelations(SqlLinkReader query, Dictionary<QuerySource, TableInfo> tables, out int unused)
        {
            var found = new List<QueryRelation>();
            unused = 0;

            foreach (QueryLink link in query.Links)
            {
                if (!FindColumn(link.Left, tables, out QuerySource a, out ColumnInfo x) ||
                    !FindColumn(link.Right, tables, out QuerySource b, out ColumnInfo y) ||
                    a == b || !x.IsComparable || !y.IsComparable || !x.CanCompareWith(y) || (tables[a] == tables[b] && x == y))
                {
                    unused++;
                    continue;
                }

                // Sorguda önce yazılan tablo birinci taraf olsun.
                if (query.Sources.IndexOf(b) < query.Sources.IndexOf(a))
                {
                    QuerySource s = a; a = b; b = s;
                    ColumnInfo c = x; x = y; y = c;
                }

                QueryRelation relation = found.FirstOrDefault(r => r.First == a && r.Second == b);
                if (relation == null) found.Add(relation = new QueryRelation { First = a, Second = b });
                if (relation.Joined == null && link.Joined != null && (link.Joined == a || link.Joined == b))
                {
                    relation.Joined = link.Joined;
                    relation.Join = link.Join;
                }
                else if (relation.Joined == null) relation.Join = JoinMode.Inner;

                if (relation.FirstColumns.Contains(x) || relation.SecondColumns.Contains(y)) continue;
                relation.FirstColumns.Add(x);
                relation.SecondColumns.Add(y);
            }

            // Aynı bağ sorguda birden çok kez geçebilir (UNION, birden çok sorgu, farklı takma adlar).
            var result = new List<QueryRelation>();
            foreach (QueryRelation relation in found)
            {
                ForeignKeyInfo fk = Link(tables[relation.First], relation.FirstColumns, tables[relation.Second], relation.SecondColumns);
                ForeignKeyInfo reversed = fk.Reverse();
                relation.ForeignKey = foreignKeys.FirstOrDefault(f => f.HasSameColumns(fk) || f.HasSameColumns(reversed)) ?? fk;
                if (!result.Any(r => r.ForeignKey.HasSameColumns(relation.ForeignKey) || r.ForeignKey.HasSameColumns(relation.ForeignKey.Reverse())))
                    result.Add(relation);
            }
            return result;
        }

        private static bool FindColumn(QueryColumn column, Dictionary<QuerySource, TableInfo> tables, out QuerySource source, out ColumnInfo info)
        {
            source = null;
            info = null;
            foreach (QuerySource candidate in column.Sources)
            {
                ColumnInfo match = tables.TryGetValue(candidate, out TableInfo table) ? table.FindColumn(column.Name) : null;
                if (match == null) continue;
                if (source != null) return false;   // tablosu yazılmamış ve birden çok tabloda var
                source = candidate;
                info = match;
            }
            return source != null;
        }

        /// <summary>Yerleşim soldan sağa aksın diye master'lar detaylarından önce eklenir.</summary>
        private IEnumerable<TableInfo> MastersFirst(List<TableInfo> added, List<QueryRelation> wanted)
        {
            var links = foreignKeys.Concat(wanted.Select(w => w.ForeignKey)).Where(f => !f.IsSelfReference).ToList();
            var left = new List<TableInfo>(added);
            while (left.Count > 0)
            {
                TableInfo next = left.FirstOrDefault(t => !links.Any(f => f.Child.Is(t.Schema, t.Name) &&
                    left.Any(m => m != t && f.Parent.Is(m.Schema, m.Name)))) ?? left[0];
                left.Remove(next);
                yield return next;
            }
        }
    }
}

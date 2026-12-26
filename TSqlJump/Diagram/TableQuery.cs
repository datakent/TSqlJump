#nullable disable
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;

namespace TSqlJump.Diagram
{
    /// <summary>Uzun metin/ikili kolonların yerine gelen kısaltılmış değer.</summary>
    public sealed class ClippedValue
    {
        public ClippedValue(string text) { Text = text; }
        public string Text { get; }
        public override string ToString() => Text;
    }

    /// <summary>Diyagramdaki bağlardan gelen koşullar.</summary>
    public sealed class QueryScope
    {
        /// <summary>Bu tabloyu süzen bağ; yoksa null.</summary>
        public ForeignKeyInfo Master { get; set; }

        /// <summary>Master satırdaki değerler, Master.ChildColumns ile aynı sırada. Seçili satır yoksa null.</summary>
        public List<object> MasterValues { get; set; }

        /// <summary>Right: master'ı olmayan kayıtlar da gelsin.</summary>
        public bool IncludeOrphans { get; set; }

        /// <summary>Inner / Right: yalnızca bu detaylarda kaydı olan satırlar gelsin.</summary>
        public List<ForeignKeyInfo> RequiredDetails { get; } = new List<ForeignKeyInfo>();

        /// <summary>Master tarafta seçim yok ve yetimler de istenmiyor: sorguya gerek yok.</summary>
        public bool IsEmpty => Master != null && MasterValues == null && !IncludeOrphans;
    }

    public sealed class PageResult
    {
        public List<object[]> Rows { get; } = new List<object[]>();

        /// <summary>Ağaç sorgularında Rows ile aynı sırada: satırın alt kaydı var mı?</summary>
        public List<bool> HasChildren { get; } = new List<bool>();

        public bool HasMore { get; set; }
    }

    /// <summary>
    /// Bir container'ın sorgusu. Yalnızca SELECT üretir; filtre, master bağı ve sayfalama sunucuda çalışır.
    /// Kurulduktan sonra değişmez, bu yüzden arka planda güvenle çalıştırılabilir.
    /// </summary>
    public sealed class TableQuery
    {
        private const int ClipLength = 200;

        // Koşullarda "bu tablonun takma adı" yerine geçer: dış sorguda c, ağaç alt sorgusunda p olur.
        private const string Self = "\u0001";

        private readonly TableInfo table;
        private readonly string where;
        private readonly string orderBy;
        private readonly ForeignKeyInfo tree;
        private readonly List<SqlArgument> arguments = new List<SqlArgument>();
        private readonly object sync = new object();
        private DbCommand running;
        private bool cancelled;

        /// <param name="tree">Kendine bağlı FK verilirse yalnızca en üst düğümler gelir.</param>
        public TableQuery(TableInfo table, string filter, QueryScope scope,
            ColumnInfo sortColumn, bool sortDescending, ForeignKeyInfo tree = null)
            : this(table, filter, scope, sortColumn, sortDescending, tree, false)
        {
        }

        /// <summary>Ağaçta bir düğümün doğrudan alt kayıtları.</summary>
        public static TableQuery ForChildren(TableInfo table, ForeignKeyInfo tree, object[] parentRow,
            ColumnInfo sortColumn, bool sortDescending)
        {
            var scope = new QueryScope
            {
                Master = tree,
                MasterValues = tree.ParentColumns.Select(c => parentRow[table.IndexOf(c)]).ToList()
            };

            return new TableQuery(table, null, scope, sortColumn, sortDescending, tree, true);
        }

        private TableQuery(TableInfo table, string filter, QueryScope scope,
            ColumnInfo sortColumn, bool sortDescending, ForeignKeyInfo tree, bool childrenOnly)
        {
            this.table = table;
            this.tree = tree;

            var conditions = new List<string>();

            if (scope?.Master != null)
                conditions.Add(MasterCondition(scope));

            if (scope != null)
                foreach (ForeignKeyInfo detail in scope.RequiredDetails)
                    conditions.Add("EXISTS (SELECT 1 FROM " + Sql.Quote(detail.Child) + " AS d WHERE " +
                        Join("d", detail.ChildColumns, Self, detail.ParentColumns) + ")");

            string userFilter = FilterParser.Parse(filter, table, arguments);
            if (userFilter != null)
                conditions.Add(userFilter);

            if (tree != null && childrenOnly)
            {
                // Kendisini gösteren kök satır, kendi altında tekrar görünmesin.
                conditions.Add("NOT (" + Join("c", tree.ChildColumns, "c", tree.ParentColumns) + ")");
            }
            else if (tree != null)
            {
                // En üst düğüm: koşullara uyan ama üst kaydı uymayan (ya da olmayan) satır.
                // Böylece filtre derindeki bir kaydı bulduğunda o kayıt da en üstte listelenir.
                // Niteliksiz kolon adları alt sorguda p'ye bağlandığı için koşullar aynen kullanılabilir.
                string same = string.Concat(conditions.Select(x => x + " AND ")).Replace(Self, "p");
                conditions.Add("(" + Join("c", tree.ChildColumns, "c", tree.ParentColumns) +
                    " OR NOT EXISTS (SELECT 1 FROM " + table.QuotedName + " AS p WHERE " + same +
                    Join("p", tree.ParentColumns, "c", tree.ChildColumns) + "))");
            }

            where = conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions).Replace(Self, "c");

            var order = new List<string>();
            if (sortColumn != null && sortColumn.IsComparable)
                order.Add(Sql.Quote(sortColumn.Name) + (sortDescending ? " DESC" : " ASC"));

            order.AddRange(table.Columns
                .Where(c => c.OrderOrdinal > 0 && c != sortColumn)
                .OrderBy(c => c.OrderOrdinal)
                .Select(c => Sql.Quote(c.Name)));

            orderBy = order.Count == 0 ? "(SELECT NULL)" : string.Join(", ", order);
        }

        private string MasterCondition(QueryScope scope)
        {
            string match = null, orphan = null;

            if (scope.MasterValues != null)
                match = string.Join(" AND ", scope.Master.ChildColumns.Select((column, i) =>
                {
                    arguments.Add(new SqlArgument(scope.MasterValues[i], table.Columns[table.IndexOf(column)]));
                    return Sql.Quote(column) + " = @p" + (arguments.Count - 1);
                }));

            if (scope.IncludeOrphans)
                orphan = "NOT EXISTS (SELECT 1 FROM " + Sql.Quote(scope.Master.Parent) + " AS m WHERE " +
                    Join("m", scope.Master.ParentColumns, Self, scope.Master.ChildColumns) + ")";

            if (match == null) return orphan ?? "1 = 0";
            return orphan == null ? match : "(" + match + " OR " + orphan + ")";
        }

        private static string Join(string leftAlias, IList<string> left, string rightAlias, IList<string> right) =>
            string.Join(" AND ", left.Select((l, i) =>
                leftAlias + "." + Sql.Quote(l) + " = " + rightAlias + "." + Sql.Quote(right[i])));

        public PageResult ReadPage(Func<DbConnection> factory, long offset, int size)
        {
            // Bir satır fazla istenir: sonraki sayfa olup olmadığı COUNT beklemeden bilinir.
            string hasChildren = tree == null ? "" :
                ", CASE WHEN EXISTS (SELECT 1 FROM " + table.QuotedName + " AS k WHERE " +
                Join("k", tree.ChildColumns, "c", tree.ParentColumns) +
                " AND NOT (" + Join("k", tree.ChildColumns, "k", tree.ParentColumns) + ")) THEN 1 ELSE 0 END";

            string sql = "SELECT " + string.Join(", ", table.Columns.Select(SelectExpression)) + hasChildren +
                " FROM " + table.QuotedName + " AS c" + where +
                " ORDER BY " + orderBy +
                " OFFSET " + offset + " ROWS FETCH NEXT " + (size + 1) + " ROWS ONLY;";

            var page = new PageResult();

            Execute(factory, sql, command =>
            {
                using (DbDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        if (page.Rows.Count == size)
                        {
                            page.HasMore = true;
                            break;
                        }

                        var values = new object[table.Columns.Count];
                        for (int i = 0; i < values.Length; i++)
                            values[i] = reader.IsDBNull(i) ? null : Clip(reader.GetValue(i), table.Columns[i]);

                        page.Rows.Add(values);
                        page.HasChildren.Add(tree != null && reader.GetInt32(values.Length) == 1);
                    }
                }
            });

            return page;
        }

        public long ReadCount(Func<DbConnection> factory)
        {
            long count = 0;
            Execute(factory, "SELECT COUNT_BIG(*) FROM " + table.QuotedName + " AS c" + where + ";",
                command => count = Convert.ToInt64(command.ExecuteScalar()));
            return count;
        }

        public void Cancel()
        {
            lock (sync)
            {
                cancelled = true;
                try { running?.Cancel(); }
                catch (Exception) { /* sorgu tam bu anda bitmiş olabilir */ }
            }
        }

        private void Execute(Func<DbConnection> factory, string sql, Action<DbCommand> run)
        {
            using (DbConnection connection = factory())
            {
                if (connection.State != ConnectionState.Open)
                    connection.Open();

                using (DbCommand command = connection.CreateCommand())
                {
                    // Başkasının kilidinde ekranı süresiz bekletme.
                    command.CommandText = "SET LOCK_TIMEOUT 5000; " + sql;
                    command.CommandTimeout = 30;

                    for (int i = 0; i < arguments.Count; i++)
                        AddParameter(command, "@p" + i, arguments[i].Value, arguments[i].Column);

                    lock (sync)
                    {
                        if (cancelled)
                            throw new OperationCanceledException();
                        running = command;
                    }

                    try { run(command); }
                    finally { lock (sync) running = null; }
                }
            }
        }

        internal static void AddParameter(DbCommand command, string name, object value, ColumnInfo column)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name;

            // varchar kolona nvarchar parametre index kullanımını bozabilir.
            if (value is string)
                parameter.DbType = column != null && (column.TypeName == "varchar" || column.TypeName == "char")
                    ? DbType.AnsiString : DbType.String;
            else if (value is DateTime)
                parameter.DbType = column != null && (column.TypeName == "datetime" || column.TypeName == "smalldatetime")
                    ? DbType.DateTime : DbType.DateTime2;

            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        internal static string SelectExpression(ColumnInfo column)
        {
            string name = Sql.Quote(column.Name);

            switch (column.Kind)
            {
                case ColumnKind.LongText:
                    return "LEFT(CONVERT(nvarchar(max), " + name + "), " + (ClipLength + 1) + ")";
                case ColumnKind.LongBinary:
                    return "DATALENGTH(" + name + ")";
                case ColumnKind.Other:
                    return column.TypeName == "sql_variant"
                        ? "LEFT(CONVERT(nvarchar(4000), " + name + "), " + (ClipLength + 1) + ")"
                        : "LEFT(" + name + ".ToString(), " + (ClipLength + 1) + ")";
                default:
                    return name;
            }
        }

        internal static object Clip(object value, ColumnInfo column)
        {
            if (column.Kind == ColumnKind.LongBinary)
                return new ClippedValue("<binary, " + value + " bytes>");

            if ((column.Kind == ColumnKind.LongText || column.Kind == ColumnKind.Other) &&
                value is string text && text.Length > ClipLength)
                return new ClippedValue(text.Substring(0, ClipLength) + "…");

            return value;
        }
    }
}

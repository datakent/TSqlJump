#nullable disable
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TSqlJump.Diagram
{
    public sealed class CellEdit
    {
        /// <summary>Kullanıcı düzenlemeye başladığında veritabanındaki değer; çakışma buna göre anlaşılır.</summary>
        public object Original { get; set; }
        public object Value { get; set; }
    }

    /// <summary>Bir satırın kaydedilmemiş değişiklikleri. Satır, sayfa değişse de anahtarıyla bulunur.</summary>
    public sealed class RowEdit
    {
        /// <summary>Satırın bütün değerleri; yalnızca anahtar kolonları kullanılır.</summary>
        public object[] Row { get; set; }

        /// <summary>Kolon sırası → değişiklik.</summary>
        public SortedDictionary<int, CellEdit> Cells { get; } = new SortedDictionary<int, CellEdit>();
    }

    /// <summary>Kaydederken görülen çakışma: satır silinmiş ya da değeri bu arada başkası değiştirmiş.</summary>
    public sealed class EditConflict
    {
        public RowEdit Edit { get; set; }
        public bool RowMissing { get; set; }
        public int Column { get; set; }
        public object Current { get; set; }
    }

    public sealed class SaveResult
    {
        /// <summary>Boş değilse hiçbir şey kaydedilmemiştir.</summary>
        public List<EditConflict> Conflicts { get; } = new List<EditConflict>();

        /// <summary>Kaydedilen satırların veritabanındaki son hali (grid değerleri biçiminde).</summary>
        public Dictionary<RowEdit, object[]> Rows { get; } = new Dictionary<RowEdit, object[]>();

        /// <summary>Veritabanının yazılandan farklı sakladığı değerler (yuvarlama, karakter kaybı, trigger).</summary>
        public List<string> Notices { get; } = new List<string>();
    }

    /// <summary>Değişiklikleri UPDATE ile yazar. INSERT, DELETE ya da şema değişikliği üretmez.</summary>
    public static class TableWriter
    {
        /// <summary>Tablo düzenlenemiyorsa nedeni, düzenlenebiliyorsa null.</summary>
        public static string WhyReadOnly(TableInfo table)
        {
            List<ColumnInfo> key = Key(table);
            if (key.Count == 0) return "This table has no primary key or unique index, so a single row cannot be identified. It stays read-only.";
            return key.All(c => c.IsComparable) ? null
                : "The key of this table has a type that cannot be compared here. It stays read-only.";
        }

        /// <summary>Kolon düzenlenemiyorsa nedeni, düzenlenebiliyorsa null.</summary>
        public static string WhyReadOnly(ColumnInfo column)
        {
            if (column.OrderOrdinal > 0) return column.Name + " identifies the row, so it cannot be edited.";
            if (column.IsGenerated) return column.Name + " is filled in by SQL Server, so it cannot be edited.";
            return column.Kind == ColumnKind.Other || column.Kind == ColumnKind.Binary || column.Kind == ColumnKind.LongBinary
                ? column.Name + " (" + column.TypeDisplay + ") cannot be edited here." : null;
        }

        private static List<ColumnInfo> Key(TableInfo table) =>
            table.Columns.Where(c => c.OrderOrdinal > 0).OrderBy(c => c.OrderOrdinal).ToList();

        public static bool SameKey(TableInfo table, object[] a, object[] b)
        {
            List<ColumnInfo> key = Key(table);
            return key.Count > 0 && key.All(c => SameValue(a[table.IndexOf(c.Name)], b[table.IndexOf(c.Name)]));
        }

        /// <summary>Birebir karşılaştırır; büyük/küçük harf farkı da değişiklik sayılır.</summary>
        public static bool SameValue(object a, object b)
        {
            if (a is byte[] x && b is byte[] y) return x.SequenceEqual(y);
            if (IsInteger(a) && IsInteger(b))
                return Convert.ToInt64(a, CultureInfo.InvariantCulture) == Convert.ToInt64(b, CultureInfo.InvariantCulture);
            return Equals(a, b);
        }

        private static bool IsInteger(object value) => value is long || value is int || value is short || value is byte;

        // ---------- Önizleme ----------

        /// <summary>Kaydedince çalışacak UPDATE'lerin okunabilir hali. Gerçek çalıştırmada değerler parametredir.</summary>
        public static string BuildScript(TableInfo table, IEnumerable<RowEdit> edits)
        {
            var sql = new StringBuilder();
            foreach (RowEdit edit in edits)
            {
                if (sql.Length > 0) sql.AppendLine();
                sql.Append("UPDATE ").AppendLine(table.QuotedName);

                int left = edit.Cells.Count;
                string start = "SET ";
                foreach (KeyValuePair<int, CellEdit> cell in edit.Cells)
                {
                    ColumnInfo column = table.Columns[cell.Key];
                    sql.Append(start).Append(Sql.Quote(column.Name)).Append(" = ").Append(Literal(cell.Value.Value, column))
                       .Append(--left > 0 ? "," : "").Append("   -- was ").AppendLine(Comment(cell.Value.Original, column));
                    start = "    ";
                }

                sql.Append("WHERE ").Append(string.Join(" AND ", Key(table).Select(c =>
                {
                    object value = edit.Row[table.IndexOf(c.Name)];
                    return Sql.Quote(c.Name) + (value == null ? " IS NULL" : " = " + Literal(value, c));
                }))).AppendLine(";");
            }
            return sql.ToString();
        }

        /// <summary>Yorum tek satırda kalmalı; yoksa eski değerin devamı SQL olarak çalışabilirdi.</summary>
        private static string Comment(object value, ColumnInfo column)
        {
            string text = new string(Literal(value, column).Select(c => char.IsControl(c) || c == '\u2028' || c == '\u2029' ? ' ' : c).ToArray());
            return text.Length > 80 ? text.Substring(0, 80) + "…" : text;
        }

        private static string Literal(object value, ColumnInfo column)
        {
            CultureInfo invariant = CultureInfo.InvariantCulture;
            switch (value)
            {
                case null: return "NULL";
                case string text: return "N'" + text.Replace("'", "''") + "'";
                case bool bit: return bit ? "1" : "0";
                case byte[] _: return ValueText.ToDisplay(value, column);
                case DateTime date when column.TypeName == "date": return "'" + date.ToString("yyyyMMdd", invariant) + "'";
                case DateTime date when column.TypeName == "datetime2": return "'" + date.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", invariant) + "'";
                case DateTime date: return "'" + date.ToString("yyyy-MM-ddTHH:mm:ss.fff", invariant) + "'";
                case DateTimeOffset offset: return "'" + offset.ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", invariant) + "'";
                case double d: return d.ToString("R", invariant);
                case float f: return f.ToString("R", invariant);
                case Guid _:
                case TimeSpan _: return "'" + value + "'";
                default: return Convert.ToString(value, invariant);
            }
        }

        // ---------- Veritabanı ----------

        /// <summary>Uzun metnin kısaltılmamış hali. Satır artık yoksa false.</summary>
        public static bool TryReadValue(Func<DbConnection> factory, TableInfo table, object[] row, int column, out object value)
        {
            using (DbConnection connection = Open(factory))
            {
                object[] values = ReadValues(connection, null, table, row, new[] { column }, "");
                value = values?[0];
                return values != null;
            }
        }

        /// <summary>İkili değerin yalnızca başını okur. Satır yoksa false, değer NULL ise null.</summary>
        public static bool TryReadHead(Func<DbConnection> factory, TableInfo table, object[] row, int column, int length, out byte[] head)
        {
            using (DbConnection connection = Open(factory))
            {
                object[] values = ReadOne(connection, null, table, row,
                    new[] { "CONVERT(varbinary(max), SUBSTRING(" + Sql.Quote(table.Columns[column].Name) + ", 1, " + length + "))" }, "");
                head = values?[0] as byte[];
                return values != null;
            }
        }

        /// <summary>İkili değeri belleğe toplamadan akışa yazar. Satır yoksa ya da değer NULL ise false.</summary>
        /// <param name="length">Yazılacak bayt sayısı; sonuna kadar için -1.</param>
        public static bool TryCopyValue(Func<DbConnection> factory, TableInfo table, object[] row, int column, Stream target, long offset, long length)
        {
            using (DbConnection connection = Open(factory))
            using (DbCommand command = NewCommand(connection, null))
            {
                command.CommandText = "SELECT " + Sql.Quote(table.Columns[column].Name) + " FROM " + table.QuotedName +
                    " WHERE " + KeyCondition(command, table, row) + ";";
                using (DbDataReader reader = command.ExecuteReader(CommandBehavior.SequentialAccess))
                {
                    if (!reader.Read() || reader.IsDBNull(0)) return false;

                    var buffer = new byte[81920];
                    long end = length < 0 ? long.MaxValue : offset + length;
                    while (offset < end)
                    {
                        int read = (int)reader.GetBytes(0, offset, buffer, 0, (int)Math.Min(buffer.Length, end - offset));
                        if (read == 0) break;
                        target.Write(buffer, 0, read);
                        offset += read;
                    }
                    return true;
                }
            }
        }

        /// <summary>
        /// Hepsi ya da hiçbiri: satırlar kilitlenip eski değerleriyle karşılaştırılır, çakışma yoksa
        /// hepsi tek transaction içinde yazılır.
        /// </summary>
        public static SaveResult Save(Func<DbConnection> factory, TableInfo table, IList<RowEdit> edits)
        {
            var result = new SaveResult();
            using (DbConnection connection = Open(factory))
            using (DbTransaction transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                foreach (RowEdit edit in edits)
                {
                    int[] columns = edit.Cells.Keys.ToArray();
                    object[] current = ReadValues(connection, transaction, table, edit.Row, columns, " WITH (UPDLOCK)");
                    if (current == null)
                    {
                        result.Conflicts.Add(new EditConflict { Edit = edit, RowMissing = true });
                        continue;
                    }

                    for (int i = 0; i < columns.Length; i++)
                        if (!SameValue(current[i], edit.Cells[columns[i]].Original))
                            result.Conflicts.Add(new EditConflict { Edit = edit, Column = columns[i], Current = current[i] });
                }
                if (result.Conflicts.Count > 0) return result;      // commit yok: hiçbir şey yazılmadı

                foreach (RowEdit edit in edits)
                    Update(connection, transaction, table, edit);

                foreach (RowEdit edit in edits)
                {
                    object[] row = ReadRow(connection, transaction, table, edit.Row);
                    if (row == null) continue;      // trigger satırı silmiş ya da anahtarını değiştirmiş olabilir
                    result.Rows.Add(edit, row);

                    int[] columns = edit.Cells.Keys.ToArray();
                    object[] stored = ReadValues(connection, transaction, table, edit.Row, columns, "");
                    for (int i = 0; i < columns.Length; i++)
                    {
                        ColumnInfo column = table.Columns[columns[i]];
                        if (column.TypeName != "xml" && !SameStored(stored[i], edit.Cells[columns[i]].Value, column))
                            result.Notices.Add(column.Name + " was stored as " + Comment(stored[i], column));
                    }
                }

                transaction.Commit();
            }
            return result;
        }

        private static bool SameStored(object stored, object sent, ColumnInfo column) =>
            (column.TypeName == "char" || column.TypeName == "nchar") && stored is string a && sent is string b
                ? a.TrimEnd(' ') == b.TrimEnd(' ') : SameValue(stored, sent);

        private static void Update(DbConnection connection, DbTransaction transaction, TableInfo table, RowEdit edit)
        {
            using (DbCommand command = NewCommand(connection, transaction))
            {
                string set = string.Join(", ", edit.Cells.Select((cell, i) =>
                {
                    // Metin hep nvarchar gider; varchar kolonun kendi karakter kümesine çevirmek sunucunun işidir.
                    ColumnInfo column = table.Columns[cell.Key];
                    TableQuery.AddParameter(command, "@v" + i, cell.Value.Value, cell.Value.Value is string ? null : column);
                    return Sql.Quote(column.Name) + " = @v" + i;
                }));

                DbParameter count = command.CreateParameter();
                count.ParameterName = "@count";
                count.DbType = DbType.Int32;
                count.Direction = ParameterDirection.Output;
                command.Parameters.Add(count);

                command.CommandText = "UPDATE " + table.QuotedName + " SET " + set + " WHERE " + KeyCondition(command, table, edit.Row) +
                    "; SET @count = @@ROWCOUNT;";
                command.ExecuteNonQuery();

                if (!(count.Value is int updated) || updated != 1)
                    throw new InvalidOperationException("The UPDATE did not match exactly one row. Nothing was saved.");
            }
        }

        private static object[] ReadValues(DbConnection connection, DbTransaction transaction, TableInfo table, object[] row, int[] columns, string hint) =>
            ReadOne(connection, transaction, table, row, columns.Select(i => FullExpression(table.Columns[i])), hint);

        /// <summary>Değerin kısaltılmamış hali. Tanınmayan tipler metne sunucuda çevrilir.</summary>
        private static string FullExpression(ColumnInfo column)
        {
            string name = Sql.Quote(column.Name);
            if (column.Kind == ColumnKind.LongText) return "CONVERT(nvarchar(max), " + name + ")";
            if (column.Kind != ColumnKind.Other) return name;
            return column.TypeName == "sql_variant" ? "CONVERT(nvarchar(4000), " + name + ")" : name + ".ToString()";
        }

        private static object[] ReadRow(DbConnection connection, DbTransaction transaction, TableInfo table, object[] row) =>
            ReadOne(connection, transaction, table, row, table.Columns.Select(TableQuery.SelectExpression), "")
                ?.Select((v, i) => v == null ? null : TableQuery.Clip(v, table.Columns[i])).ToArray();

        private static object[] ReadOne(DbConnection connection, DbTransaction transaction, TableInfo table, object[] row,
            IEnumerable<string> expressions, string hint)
        {
            using (DbCommand command = NewCommand(connection, transaction))
            {
                command.CommandText = "SELECT " + string.Join(", ", expressions) + " FROM " + table.QuotedName + hint +
                    " WHERE " + KeyCondition(command, table, row) + ";";
                using (DbDataReader reader = command.ExecuteReader())
                {
                    if (!reader.Read()) return null;
                    return Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetValue(i)).ToArray();
                }
            }
        }

        private static string KeyCondition(DbCommand command, TableInfo table, object[] row) =>
            string.Join(" AND ", Key(table).Select((column, i) =>
            {
                object value = row[table.IndexOf(column.Name)];
                if (value == null) return Sql.Quote(column.Name) + " IS NULL";
                TableQuery.AddParameter(command, "@k" + i, value, column);
                return Sql.Quote(column.Name) + " = @k" + i;
            }));

        private static DbConnection Open(Func<DbConnection> factory)
        {
            DbConnection connection = factory();
            try
            {
                if (connection.State != ConnectionState.Open) connection.Open();
                using (DbCommand command = NewCommand(connection, null))
                {
                    // Başkasının kilidinde ekranı süresiz bekletme; hata olursa transaction yarım kalmasın.
                    command.CommandText = "SET LOCK_TIMEOUT 5000; SET XACT_ABORT ON;";
                    command.ExecuteNonQuery();
                }
                return connection;
            }
            catch { connection.Dispose(); throw; }
        }

        private static DbCommand NewCommand(DbConnection connection, DbTransaction transaction)
        {
            DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 30;
            return command;
        }
    }
}

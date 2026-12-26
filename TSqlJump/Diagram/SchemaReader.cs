#nullable disable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;

namespace TSqlJump.Diagram
{
    /// <summary>Arama listesinde gösterilen tablo özeti.</summary>
    public sealed class TableSummary
    {
        public TableName Name { get; set; }
        public long Rows { get; set; }
        public int Columns { get; set; }
        public int Relations { get; set; }
        public bool IsTree { get; set; }
    }

    /// <summary>Tablo, kolon ve FK bilgilerini sistem görünümlerinden okur.</summary>
    public sealed class SchemaReader
    {
        private readonly Func<DbConnection> connectionFactory;

        /// <param name="connectionFactory">Her çağrıda doğru veritabanına bakan, kapalı ya da açık YENİ bir bağlantı döndürür.</param>
        public SchemaReader(Func<DbConnection> connectionFactory)
        {
            this.connectionFactory = connectionFactory;
        }

        public List<TableSummary> ReadTables()
        {
            var result = new List<TableSummary>();

            // Satır sayısı sys.partitions'tan gelir: tablo taranmaz, büyük veritabanında da hızlıdır (yaklaşık değerdir).
            Read(@"SELECT s.name, t.name,
                          ISNULL((SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0, 1)), 0),
                          (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id),
                          (SELECT COUNT(*) FROM sys.foreign_keys f WHERE t.object_id IN (f.parent_object_id, f.referenced_object_id)),
                          (SELECT COUNT(*) FROM sys.foreign_keys f WHERE f.parent_object_id = t.object_id AND f.referenced_object_id = t.object_id)
                   FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
                   WHERE t.is_ms_shipped = 0
                   ORDER BY CASE WHEN s.name = 'dbo' THEN 0 ELSE 1 END, s.name, t.name;",
                null,
                r => result.Add(new TableSummary
                {
                    Name = new TableName(r.GetString(0), r.GetString(1)),
                    Rows = r.GetInt64(2),
                    Columns = r.GetInt32(3),
                    Relations = r.GetInt32(4),
                    IsTree = r.GetInt32(5) > 0
                }));
            return result;
        }

        public string ReadDatabaseName()
        {
            string name = "";
            Read("SELECT DB_NAME();", null, r => name = r.GetString(0));
            return name;
        }

        public List<ForeignKeyInfo> ReadForeignKeys()
        {
            var byId = new Dictionary<int, ForeignKeyInfo>();

            Read(@"SELECT fk.object_id, fk.name, ps.name, pt.name, cs.name, ct.name, pc.name, cc.name,
                          CASE WHEN EXISTS (
                              SELECT 1 FROM sys.indexes i
                              WHERE i.object_id = fk.parent_object_id AND i.is_unique = 1
                                AND i.has_filter = 0 AND i.is_disabled = 0
                                AND NOT EXISTS (
                                    SELECT 1 FROM sys.index_columns ic
                                    WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
                                      AND NOT EXISTS (
                                          SELECT 1 FROM sys.foreign_key_columns x
                                          WHERE x.constraint_object_id = fk.object_id
                                            AND x.parent_column_id = ic.column_id))
                          ) THEN 1 ELSE 0 END
                   FROM sys.foreign_keys fk
                   JOIN sys.foreign_key_columns k ON k.constraint_object_id = fk.object_id
                   JOIN sys.tables pt ON pt.object_id = fk.referenced_object_id
                   JOIN sys.schemas ps ON ps.schema_id = pt.schema_id
                   JOIN sys.tables ct ON ct.object_id = fk.parent_object_id
                   JOIN sys.schemas cs ON cs.schema_id = ct.schema_id
                   JOIN sys.columns pc ON pc.object_id = k.referenced_object_id AND pc.column_id = k.referenced_column_id
                   JOIN sys.columns cc ON cc.object_id = k.parent_object_id AND cc.column_id = k.parent_column_id
                   ORDER BY fk.name, fk.object_id, k.constraint_column_id;",
                null,
                r =>
                {
                    int id = r.GetInt32(0);
                    if (!byId.TryGetValue(id, out ForeignKeyInfo fk))
                    {
                        fk = new ForeignKeyInfo
                        {
                            Name = r.GetString(1),
                            Parent = new TableName(r.GetString(2), r.GetString(3)),
                            Child = new TableName(r.GetString(4), r.GetString(5)),
                            IsOneToOne = r.GetInt32(8) == 1
                        };
                        byId.Add(id, fk);
                    }
                    fk.ParentColumns.Add(r.GetString(6));
                    fk.ChildColumns.Add(r.GetString(7));
                });

            return byId.Values.OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        }

        public TableInfo ReadTable(TableName name)
        {
            var table = new TableInfo { Schema = name.Schema, Name = name.Name };

            // ob: sayfalamada sabit sıra için PK, o yoksa filtresiz ilk unique index.
            Read(@"SELECT c.name, COALESCE(bt.name, ty.name), c.max_length, c.precision, c.scale, c.is_nullable,
                          CASE WHEN ob.is_primary_key = 1 THEN CAST(ISNULL(ic.key_ordinal, 0) AS int) ELSE 0 END,
                          CAST(ISNULL(ic.key_ordinal, 0) AS int),
                          -- GeneratedAlwaysType eski sürümlerde NULL döner; sys.columns'taki kolon ise orada hiç yoktur.
                          CASE WHEN c.is_identity = 1 OR c.is_computed = 1 OR c.system_type_id = 189
                                 OR ISNULL(COLUMNPROPERTY(c.object_id, c.name, 'GeneratedAlwaysType'), 0) <> 0 THEN 1 ELSE 0 END,
                          CASE WHEN EXISTS (
                              SELECT 1 FROM sys.indexes i
                              JOIN sys.index_columns k ON k.object_id = i.object_id AND k.index_id = i.index_id AND k.key_ordinal > 0
                              WHERE i.object_id = c.object_id AND i.is_unique = 1 AND i.has_filter = 0 AND i.is_disabled = 0
                              GROUP BY i.index_id
                              HAVING COUNT(*) = 1 AND MAX(k.column_id) = c.column_id) THEN 1 ELSE 0 END
                   FROM sys.tables t
                   JOIN sys.schemas s ON s.schema_id = t.schema_id
                   JOIN sys.columns c ON c.object_id = t.object_id
                   JOIN sys.types ty ON ty.user_type_id = c.user_type_id
                   LEFT JOIN sys.types bt ON bt.user_type_id = c.system_type_id AND ty.is_assembly_type = 0
                   OUTER APPLY (SELECT TOP (1) i.index_id, i.is_primary_key
                                FROM sys.indexes i
                                WHERE i.object_id = t.object_id AND i.is_unique = 1 AND i.has_filter = 0 AND i.is_disabled = 0
                                ORDER BY i.is_primary_key DESC, i.index_id) ob
                   LEFT JOIN sys.index_columns ic ON ic.object_id = t.object_id AND ic.index_id = ob.index_id
                                                 AND ic.column_id = c.column_id AND ic.key_ordinal > 0
                   WHERE s.name = @schema AND t.name = @name
                   ORDER BY c.column_id;",
                cmd =>
                {
                    TableQuery.AddParameter(cmd, "@schema", name.Schema, null);
                    TableQuery.AddParameter(cmd, "@name", name.Name, null);
                },
                r =>
                {
                    string type = r.GetString(1);
                    int length = r.GetInt16(2);
                    table.Columns.Add(new ColumnInfo
                    {
                        Name = r.GetString(0),
                        TypeName = type,
                        TypeDisplay = DisplayType(type, length, r.GetByte(3), r.GetByte(4)),
                        Kind = KindOf(type, length),
                        IsNullable = r.GetBoolean(5),
                        KeyOrdinal = r.GetInt32(6),
                        OrderOrdinal = r.GetInt32(7),
                        IsGenerated = r.GetInt32(8) == 1,
                        IsUnique = r.GetInt32(9) == 1,
                        MaxLength = length <= 0 ? 0 : type == "nchar" || type == "nvarchar" ? length / 2
                            : type == "char" || type == "varchar" ? length : 0
                    });
                });

            if (table.Columns.Count == 0)
                throw new InvalidOperationException("Table '" + name + "' was not found or is not accessible.");

            return table;
        }

        private void Read(string sql, Action<DbCommand> prepare, Action<DbDataReader> onRow)
        {
            using (DbConnection connection = connectionFactory())
            {
                if (connection.State != System.Data.ConnectionState.Open)
                    connection.Open();

                using (DbCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    prepare?.Invoke(command);

                    using (DbDataReader reader = command.ExecuteReader())
                        while (reader.Read())
                            onRow(reader);
                }
            }
        }

        private static ColumnKind KindOf(string type, int length)
        {
            switch (type)
            {
                case "char": case "varchar": case "nchar": case "nvarchar":
                    return length == -1 ? ColumnKind.LongText : ColumnKind.Text;
                case "text": case "ntext": case "xml":
                    return ColumnKind.LongText;
                case "tinyint": case "smallint": case "int": case "bigint":
                    return ColumnKind.Integer;
                case "decimal": case "numeric": case "money": case "smallmoney":
                    return ColumnKind.Decimal;
                case "float": case "real":
                    return ColumnKind.Float;
                case "bit":
                    return ColumnKind.Bit;
                case "date": case "datetime": case "datetime2": case "smalldatetime":
                    return ColumnKind.Date;
                case "time":
                    return ColumnKind.Time;
                case "datetimeoffset":
                    return ColumnKind.DateTimeOffset;
                case "uniqueidentifier":
                    return ColumnKind.Guid;
                case "binary": case "varbinary": case "timestamp": case "rowversion":
                    return length == -1 ? ColumnKind.LongBinary : ColumnKind.Binary;
                case "image":
                    return ColumnKind.LongBinary;
                default:
                    return ColumnKind.Other;   // geography, hierarchyid, sql_variant, CLR tipleri
            }
        }

        private static string DisplayType(string type, int length, byte precision, byte scale)
        {
            switch (type)
            {
                case "nchar": case "nvarchar":
                    return type + "(" + (length == -1 ? "max" : (length / 2).ToString()) + ")";
                case "char": case "varchar": case "binary": case "varbinary":
                    return type + "(" + (length == -1 ? "max" : length.ToString()) + ")";
                case "decimal": case "numeric":
                    return type + "(" + precision + "," + scale + ")";
                default:
                    return type;
            }
        }
    }
}

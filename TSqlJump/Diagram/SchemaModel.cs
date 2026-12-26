#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace TSqlJump.Diagram
{
    public enum ColumnKind { Text, LongText, Integer, Decimal, Float, Bit, Date, Time, DateTimeOffset, Guid, Binary, LongBinary, Other }

    public sealed class ColumnInfo
    {
        public string Name { get; set; }
        public string TypeName { get; set; }      // int, nvarchar ...
        public string TypeDisplay { get; set; }   // nvarchar(40) ...
        public ColumnKind Kind { get; set; }
        public bool IsNullable { get; set; }
        public int KeyOrdinal { get; set; }       // PK içindeki sırası, PK değilse 0
        public int OrderOrdinal { get; set; }     // sabit sıralama için kullanılan unique index içindeki sırası

        /// <summary>char/varchar için karakter sınırı; sınırsız ya da başka tipse 0.</summary>
        public int MaxLength { get; set; }

        /// <summary>Değerini SQL Server üretir: identity, hesaplanan kolon, rowversion, dönem kolonu.</summary>
        public bool IsGenerated { get; set; }

        public bool IsPrimaryKey => KeyOrdinal > 0;

        /// <summary>Tek başına PK ya da unique index: aynı değer iki satırda bulunamaz.</summary>
        public bool IsUnique { get; set; }

        public bool IsNumeric => Kind == ColumnKind.Integer || Kind == ColumnKind.Decimal || Kind == ColumnKind.Float;

        /// <summary>ORDER BY ve = ile doğrudan kullanılabilen tipler.</summary>
        public bool IsComparable =>
            Kind != ColumnKind.LongText && Kind != ColumnKind.LongBinary && Kind != ColumnKind.Other;

        /// <summary>İki kolon bir bağda = ile karşılaştırılabilir mi?</summary>
        public bool CanCompareWith(ColumnInfo other) => Kind == other.Kind || (IsNumeric && other.IsNumeric);
    }

    public sealed class TableInfo
    {
        public string Schema { get; set; }
        public string Name { get; set; }
        public List<ColumnInfo> Columns { get; } = new List<ColumnInfo>();

        public string DisplayName => TableName.Display(Schema, Name);
        public string QuotedName => Sql.Quote(Schema) + "." + Sql.Quote(Name);

        /// <summary>Bu kolonlardaki değerler tabloda en çok bir satır gösterir mi?</summary>
        public bool IsUnique(ICollection<ColumnInfo> columns) =>
            columns.Any(c => c.IsUnique) || (Columns.Any(c => c.IsPrimaryKey) && Columns.Where(c => c.IsPrimaryKey).All(columns.Contains));

        public int IndexOf(string column) =>
            Columns.FindIndex(c => string.Equals(c.Name, column, StringComparison.Ordinal));

        public ColumnInfo FindColumn(string name) =>
            Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal))
            ?? Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.CurrentCultureIgnoreCase))
            ?? Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Tablonun şema + ad kimliği.</summary>
    [Serializable]   // sürükle-bırak ile taşınıyor
    public sealed class TableName
    {
        public TableName(string schema, string name) { Schema = schema; Name = name; }

        public string Schema { get; }
        public string Name { get; }

        public bool Is(string schema, string name) => Schema == schema && Name == name;

        public static string Display(string schema, string name) =>
            string.Equals(schema, "dbo", StringComparison.OrdinalIgnoreCase) ? name : schema + "." + name;

        public override string ToString() => Display(Schema, Name);
    }

    /// <summary>Master (Parent) ve detay (Child) tablo arasındaki FK. Kolon listeleri aynı sıradadır.</summary>
    public sealed class ForeignKeyInfo
    {
        public string Name { get; set; }
        public TableName Parent { get; set; }
        public TableName Child { get; set; }
        public List<string> ParentColumns { get; } = new List<string>();
        public List<string> ChildColumns { get; } = new List<string>();

        /// <summary>Detay tarafındaki FK kolonları unique ise ilişki 1-1'dir.</summary>
        public bool IsOneToOne { get; set; }

        /// <summary>Kullanıcının diyagramda kurduğu ilişki. Veritabanında karşılığı yoktur, hiçbir zaman ALTER üretmez.</summary>
        public bool IsVirtual { get; set; }

        /// <summary>Tablo kendisine bağlı (ör. Employees.ReportsTo): çizgi yerine ağaç görünümü.</summary>
        public bool IsSelfReference => Parent.Is(Child.Schema, Child.Name);

        public bool HasSameColumns(ForeignKeyInfo other) =>
            Parent.Is(other.Parent.Schema, other.Parent.Name) && Child.Is(other.Child.Schema, other.Child.Name) &&
            ParentColumns.Zip(ChildColumns, Tuple.Create).OrderBy(x => x.Item2, StringComparer.Ordinal)
                .SequenceEqual(other.ParentColumns.Zip(other.ChildColumns, Tuple.Create).OrderBy(x => x.Item2, StringComparer.Ordinal));

        /// <summary>Kullanıcı bağının master ile detayı yer değiştirmiş hali.</summary>
        public ForeignKeyInfo Reverse()
        {
            var reversed = new ForeignKeyInfo { Name = Name, IsVirtual = IsVirtual, IsOneToOne = IsOneToOne, Parent = Child, Child = Parent };
            reversed.ParentColumns.AddRange(ChildColumns);
            reversed.ChildColumns.AddRange(ParentColumns);
            return reversed;
        }

        public string Describe() =>
            (IsVirtual ? "Diagram-only relation" : Name) + (IsOneToOne ? "  (1-1)" : "  (1-N)") + Environment.NewLine +
            string.Join(Environment.NewLine, ParentColumns.Select((p, i) =>
                Parent + "." + p + "  →  " + Child + "." + ChildColumns[i]));
    }

    /// <summary>
    /// İki ayrı gridde JOIN türünün anlamı:
    ///   Left  : bütün master kayıtları görünür.
    ///   Inner : yalnızca detayı olan master kayıtları görünür.
    ///   Right : Inner gibi, ayrıca master'ı olmayan (yetim) detaylar da detay gridinde görünür.
    /// </summary>
    public enum JoinMode { Left, Inner, Right }

    public static class Sql
    {
        public static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

        public static string Quote(TableName table) => Quote(table.Schema) + "." + Quote(table.Name);
    }
}

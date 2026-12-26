#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TSqlJump.Diagram
{
    public sealed class FilterException : Exception
    {
        public FilterException(string message) : base(message) { }
    }

    public sealed class SqlArgument
    {
        public SqlArgument(object value, ColumnInfo column) { Value = value; Column = column; }

        public object Value { get; }
        public ColumnInfo Column { get; }
    }

    /// <summary>
    /// Filtre kutusundaki metni WHERE koşuluna çevirir. Kullanıcının yazdığı değerler SQL metnine
    /// hiç girmez, hep parametre olur; kolon adları da yalnızca tablonun gerçek kolonlarından gelir.
    ///   Country = Germany and Freight > 50
    ///   [Company Name] like %market%      Region is null
    ///   berlin                            (operatör yoksa bütün metin kolonlarında arar)
    /// </summary>
    public static class FilterParser
    {
        private static readonly Regex Condition = new Regex(
            @"\G\s*(?<col>\[(?:[^\]]|\]\])+\]|[\w$#@]+)\s*" +
            @"(?<op>is\s+not\s+null\b|is\s+null\b|not\s+like\b|like\b|<>|!=|>=|<=|=|>|<)\s*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex And = new Regex(@"\G\s*and\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex NextAnd = new Regex(@"\s+and\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string Parse(string text, TableInfo table, IList<SqlArgument> arguments)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0)
                return null;

            if (!Condition.Match(text, 0).Success)
                return SearchEverywhere(text, table, arguments);

            var parts = new List<string>();
            int position = 0;

            while (true)
            {
                Match m = Condition.Match(text, position);
                if (!m.Success)
                    throw new FilterException("Expected: Column operator value, near '" + text.Substring(position).Trim() + "'");

                position = m.Index + m.Length;

                string name = m.Groups["col"].Value;
                if (name[0] == '[')
                    name = name.Substring(1, name.Length - 2).Replace("]]", "]");

                ColumnInfo column = table.FindColumn(name)
                    ?? throw new FilterException("Unknown column: " + name);

                string op = Regex.Replace(m.Groups["op"].Value, @"\s+", " ").ToUpperInvariant();

                if (op == "IS NULL" || op == "IS NOT NULL")
                    parts.Add(Sql.Quote(column.Name) + " " + op);
                else
                    parts.Add(Compare(column, op, ReadValue(text, ref position), arguments));

                if (position >= text.Length)
                    break;

                Match and = And.Match(text, position);
                if (!and.Success)
                    throw new FilterException("Expected 'and' near '" + text.Substring(position).Trim() + "'");

                position += and.Length;
            }

            return string.Join(" AND ", parts);
        }

        public static string FormatName(ColumnInfo column) =>
            Regex.IsMatch(column.Name, @"^[\w$#@]+$") ? column.Name : Sql.Quote(column.Name);

        /// <summary>Hücre menüsü için, Parse'ın geri okuyabileceği bir koşul metni üretir.</summary>
        public static string Format(ColumnInfo column, string op, object value)
        {
            string name = FormatName(column);

            if (value == null || value == DBNull.Value)
                return name + (op == "=" ? " is null" : " is not null");

            if (column.IsNumeric)
                return name + " " + op + " " + ValueText.ToFilter(value, column);

            return name + " " + op + " '" + ValueText.ToFilter(value, column).Replace("'", "''") + "'";
        }

        private static string ReadValue(string text, ref int position)
        {
            if (position >= text.Length)
                throw new FilterException("A value is missing after the operator.");

            if (text[position] == '\'')
            {
                var value = new StringBuilder();
                for (int i = position + 1; i < text.Length; i++)
                {
                    if (text[i] != '\'') { value.Append(text[i]); continue; }
                    if (i + 1 < text.Length && text[i + 1] == '\'') { value.Append('\''); i++; continue; }

                    position = i + 1;
                    return value.ToString();
                }
                throw new FilterException("The closing quote is missing.");
            }

            Match next = NextAnd.Match(text, position);
            int end = next.Success ? next.Index : text.Length;
            string bare = text.Substring(position, end - position).Trim();
            position = end;
            return bare;
        }

        private static string Compare(ColumnInfo column, string op, string value, IList<SqlArgument> arguments)
        {
            string name = Sql.Quote(column.Name);

            if (op == "LIKE" || op == "NOT LIKE")
            {
                if (column.Kind == ColumnKind.Binary || column.Kind == ColumnKind.LongBinary || column.Kind == ColumnKind.Other)
                    throw new FilterException("LIKE is not supported on " + column.Name + " (" + column.TypeDisplay + ").");

                string pattern = value.IndexOf('%') >= 0 ? value : "%" + value + "%";
                string source = column.Kind == ColumnKind.Text ? name : "CONVERT(nvarchar(max), " + name + ")";
                return source + " " + op + " " + Add(arguments, pattern, column.Kind == ColumnKind.Text ? column : null);
            }

            if (column.Kind == ColumnKind.LongText)
                return "CONVERT(nvarchar(max), " + name + ") " + op + " " + Add(arguments, value, null);

            if (!column.IsComparable)
                throw new FilterException(column.Name + " (" + column.TypeDisplay + ") can only be filtered with 'is null'.");

            if (!TryConvert(column, value, out object typed))
                throw new FilterException("'" + value + "' is not a valid " + column.TypeDisplay + " value for " + column.Name + ".");

            return name + " " + op + " " + Add(arguments, typed, column);
        }

        private static string SearchEverywhere(string text, TableInfo table, IList<SqlArgument> arguments)
        {
            var parts = new List<string>();
            string pattern = "%" + text.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";

            foreach (ColumnInfo column in table.Columns)
            {
                if (column.Kind == ColumnKind.Text)
                    parts.Add(Sql.Quote(column.Name) + " LIKE " + Add(arguments, pattern, column));
                else if (column.IsNumeric && TryConvert(column, text, out object number))
                    parts.Add(Sql.Quote(column.Name) + " = " + Add(arguments, number, column));
            }

            if (parts.Count == 0)
                throw new FilterException("No column can be searched for this text. Use: Column = value");

            return "(" + string.Join(" OR ", parts) + ")";
        }

        private static string Add(IList<SqlArgument> arguments, object value, ColumnInfo column)
        {
            arguments.Add(new SqlArgument(value, column));
            return "@p" + (arguments.Count - 1);
        }

        private static readonly string[] IsoDates =
        {
            "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
            "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyyMMdd"
        };

        internal static bool TryConvert(ColumnInfo column, string text, out object value)
        {
            CultureInfo invariant = CultureInfo.InvariantCulture, local = CultureInfo.CurrentCulture;
            value = null;

            switch (column.Kind)
            {
                case ColumnKind.Text:
                    value = text;
                    return true;

                case ColumnKind.Integer:
                    if (!long.TryParse(text, NumberStyles.AllowLeadingSign, invariant, out long integer)) return false;
                    value = integer;
                    return true;

                case ColumnKind.Decimal:
                    // Önce 1.5, olmazsa yerel yazım (1,5)
                    if (!decimal.TryParse(text, NumberStyles.Float, invariant, out decimal dec) &&
                        !decimal.TryParse(text, NumberStyles.Float, local, out dec)) return false;
                    value = dec;
                    return true;

                case ColumnKind.Float:
                    if (!double.TryParse(text, NumberStyles.Float, invariant, out double dbl) &&
                        !double.TryParse(text, NumberStyles.Float, local, out dbl)) return false;
                    value = column.TypeName == "real" ? (object)(float)dbl : dbl;
                    return true;

                case ColumnKind.Bit:
                    if (text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase)) value = true;
                    else if (text == "0" || text.Equals("false", StringComparison.OrdinalIgnoreCase)) value = false;
                    return value != null;

                case ColumnKind.Date:
                    if (!DateTime.TryParseExact(text, IsoDates, invariant, DateTimeStyles.None, out DateTime date) &&
                        !DateTime.TryParse(text, local, DateTimeStyles.None, out date)) return false;
                    if ((column.TypeName == "datetime" && date.Year < 1753) ||
                        (column.TypeName == "smalldatetime" && (date.Year < 1900 || date.Year > 2078))) return false;
                    value = date;
                    return true;

                case ColumnKind.Time:
                    if (!TimeSpan.TryParse(text, invariant, out TimeSpan time)) return false;
                    value = time;
                    return true;

                case ColumnKind.DateTimeOffset:
                    if (!DateTimeOffset.TryParse(text, invariant, DateTimeStyles.None, out DateTimeOffset offset)) return false;
                    value = offset;
                    return true;

                case ColumnKind.Guid:
                    if (!Guid.TryParse(text, out Guid guid)) return false;
                    value = guid;
                    return true;

                case ColumnKind.Binary:
                    string hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text.Substring(2) : text;
                    if (hex.Length % 2 != 0 || !hex.All(Uri.IsHexDigit)) return false;
                    value = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
                    return true;

                default:
                    return false;
            }
        }
    }

    /// <summary>Değerlerin ekranda ve filtre metninde yazılışı.</summary>
    public static class ValueText
    {
        public static string ToDisplay(object value, ColumnInfo column)
        {
            switch (value)
            {
                case null:
                case DBNull _:
                    return "NULL";
                case byte[] bytes:
                    return "0x" + BitConverter.ToString(bytes).Replace("-", "");
                case DateTime date when column.TypeName == "date" || (date.TimeOfDay == TimeSpan.Zero && column.TypeName != "datetime2"):
                    return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                case DateTime date:
                    return date.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
                case DateTimeOffset offset:
                    return offset.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture);
                case string text:
                    return text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
                case ClippedValue clipped:
                    return ToDisplay(clipped.Text, column);
                default:
                    return Convert.ToString(value, CultureInfo.CurrentCulture);
            }
        }

        /// <summary>Düzenleme kutusundaki yazılış: ekrandakiyle aynı biçimde ama kayıpsız.</summary>
        public static string ToEdit(object value, ColumnInfo column)
        {
            switch (value)
            {
                case null: return "";
                case string text: return text;
                case double d: return d.ToString("R", CultureInfo.CurrentCulture);
                case float f: return f.ToString("R", CultureInfo.CurrentCulture);
                default: return ToDisplay(value, column);
            }
        }

        /// <summary>Kullanıcının hücreye yazdığını kolonun tipine çevirir.</summary>
        public static bool TryParse(string text, ColumnInfo column, out object value, out string error)
        {
            error = null;
            bool isText = column.Kind == ColumnKind.Text || column.Kind == ColumnKind.LongText;

            if (!isText && text.Trim().Length == 0)
            {
                value = null;
                if (!column.IsNullable) error = column.Name + " cannot be empty.";
            }
            else if (isText)
            {
                value = text;
                if (column.MaxLength > 0 && text.Length > column.MaxLength)
                    error = column.Name + " can hold " + column.MaxLength + " characters, this text has " + text.Length + ".";
            }
            else if (!FilterParser.TryConvert(column, text.Trim(), out value))
                error = "'" + text + "' is not a valid " + column.TypeDisplay + " value for " + column.Name + ".";
            return error == null;
        }

        public static string ToFilter(object value, ColumnInfo column)
        {
            switch (value)
            {
                case string text: return text;
                case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                case float f: return f.ToString("R", CultureInfo.InvariantCulture);
                case IFormattable formattable when column.IsNumeric: return formattable.ToString(null, CultureInfo.InvariantCulture);
                default: return ToDisplay(value, column);
            }
        }
    }
}

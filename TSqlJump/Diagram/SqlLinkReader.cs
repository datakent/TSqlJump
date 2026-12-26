#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TSqlJump.Diagram
{
    /// <summary>Sorguda geçen bir tablo. Aynı tablo farklı takma adlarla birden çok kez geçebilir.</summary>
    public sealed class QuerySource
    {
        public string Database { get; set; }   // yazılmadıysa null
        public string Schema { get; set; }     // yazılmadıysa null
        public string Name { get; set; }
        public string Alias { get; set; }

        /// <summary>Alt sorgu, CTE, fonksiyon, geçici tablo ya da değişken: diyagrama konamaz.</summary>
        public bool IsDerived { get; set; }

        /// <summary>SELECT listesi yok ya da * yazılmış: bütün kolonlar istenmiş. false ise istenenler SqlLinkReader.Selected'dadır.</summary>
        public bool AllColumns { get; set; } = true;

        public override string ToString() => string.Join(".", new[] { Database, Schema, Name }.Where(p => p != null));
    }

    /// <summary>Bağın bir ucu. Kolonun başına tablo yazılmadıysa kolonu taşıyabilecek bütün tablolar adaydır.</summary>
    public sealed class QueryColumn
    {
        public List<QuerySource> Sources { get; set; }
        public string Name { get; set; }

        public override string ToString() => (Sources.Count == 1 ? Sources[0].Name + "." : "") + Name;
    }

    /// <summary>ON ya da WHERE içindeki "kolon = kolon" eşitliği.</summary>
    public sealed class QueryLink
    {
        public QueryColumn Left { get; set; }
        public QueryColumn Right { get; set; }

        /// <summary>Bağın ait olduğu JOIN'in sağındaki tablo; WHERE'den geldiyse null.</summary>
        public QuerySource Joined { get; set; }

        /// <summary>JOIN'in yazıldığı haliyle türü: solundakiler, sağındaki tabloya göre.</summary>
        public JoinMode Join { get; set; }

        public override string ToString() => Left + " = " + Right;
    }

    /// <summary>
    /// Yapıştırılan sorgudan tabloları ve aralarındaki eşitlikleri çıkarır. Sorgu çalıştırılmaz.
    /// Yalnızca AND ile bağlı, yalın "a.x = b.y" koşulları bağ sayılır; OR, NOT, CASE ve fonksiyonlu olanlar atlanır.
    /// </summary>
    public sealed class SqlLinkReader
    {
        private enum TokenKind { Word, Quoted, Text, Number, Symbol, End }

        private struct Token
        {
            public TokenKind Kind;
            public string Text;
            public bool Is(string word) => Kind == TokenKind.Word && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);
            public bool IsSymbol(string symbol) => Kind == TokenKind.Symbol && Text == symbol;
            public bool IsName => Kind == TokenKind.Quoted || (Kind == TokenKind.Word && !Reserved.Contains(Text));
        }

        private sealed class Scope
        {
            public Scope Parent;
            public readonly List<QuerySource> Sources = new List<QuerySource>();
            public readonly List<string[]> Selected = new List<string[]>();     // SELECT listesindeki adlar: { tablo ya da null, kolon ya da "*" }
        }

        /// <summary>Koşul ağacının parçası: tek bir sözcük ya da parantez içi.</summary>
        private sealed class Item
        {
            public Token Token;
            public List<Item> Group;    // parantezse içi
            public bool Opaque;         // alt sorgu ya da CASE: içine bakılmaz
        }

        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "FROM", "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "ON", "GROUP", "ORDER", "HAVING",
            "UNION", "EXCEPT", "INTERSECT", "OPTION", "FOR", "WITH", "AS", "AND", "OR", "NOT", "INSERT", "UPDATE", "DELETE", "MERGE",
            "INTO", "SET", "VALUES", "USING", "WHEN", "THEN", "ELSE", "END", "CASE", "DECLARE", "EXEC", "EXECUTE", "IF", "WHILE",
            "BEGIN", "GO", "RETURN", "PIVOT", "UNPIVOT", "TABLESAMPLE", "CREATE", "ALTER", "DROP", "TRUNCATE", "PRINT", "USE",
            "IN", "IS", "NULL", "LIKE", "BETWEEN", "EXISTS", "DISTINCT", "TOP", "BY", "COLLATE"
        };

        private static readonly HashSet<string> EndsCondition = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "FROM", "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "ON", "GROUP", "ORDER", "HAVING",
            "UNION", "EXCEPT", "INTERSECT", "OPTION", "FOR", "WITH", "INSERT", "UPDATE", "DELETE", "MERGE", "SET", "WHEN", "DECLARE",
            "EXEC", "EXECUTE", "IF", "WHILE", "BEGIN", "END", "GO", "RETURN", "PIVOT", "UNPIVOT", "WINDOW", "OUTPUT", "USING",
            "CREATE", "ALTER", "DROP", "TRUNCATE", "PRINT", "USE", "ELSE"
        };

        private static readonly HashSet<string> EndsSelectList = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FROM", "INTO", "WHERE", "GROUP", "HAVING", "ORDER", "UNION", "EXCEPT", "INTERSECT", "OPTION", "FOR", "SELECT",
            "INSERT", "UPDATE", "DELETE", "DECLARE", "GO"
        };

        private static readonly HashSet<string> OldHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NOLOCK", "READUNCOMMITTED", "READPAST", "HOLDLOCK", "UPDLOCK", "ROWLOCK", "PAGLOCK", "TABLOCK", "TABLOCKX", "XLOCK",
            "NOWAIT", "INDEX", "FASTFIRSTROW", "READCOMMITTED", "REPEATABLEREAD", "SERIALIZABLE", "NOEXPAND"
        };

        private readonly List<Token> tokens;
        private readonly List<Scope> selects = new List<Scope>();
        private readonly HashSet<string> cteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int at;
        private int depth;

        /// <summary>Bozuk ya da kötü niyetli metin yığını taşırmasın.</summary>
        private const int MaxDepth = 200;

        private SqlLinkReader(string sql) { tokens = Tokenize(sql); }

        public List<QuerySource> Sources { get; } = new List<QuerySource>();
        public List<QueryLink> Links { get; } = new List<QueryLink>();

        /// <summary>SELECT listelerinde (ifadelerin içinde de) geçen kolonlar.</summary>
        public List<QueryColumn> Selected { get; } = new List<QueryColumn>();

        public static SqlLinkReader Read(string sql)
        {
            var reader = new SqlLinkReader(sql ?? "");
            while (reader.Current.Kind != TokenKind.End)
            {
                reader.ReadBlock(null);
                if (reader.Current.Kind != TokenKind.End) reader.at++;   // eşi olmayan kapatma parantezi
            }

            // Tablolar SELECT listesinden sonra yazıldığı için kolonlar en sonda çözülür.
            foreach (QuerySource source in reader.selects.SelectMany(s => s.Sources)) source.AllColumns = false;
            foreach (Scope scope in reader.selects) reader.ResolveSelected(scope);
            return reader;
        }

        // ---------- Sözcüklere ayırma ----------

        private static List<Token> Tokenize(string s)
        {
            var result = new List<Token>();
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }

                if (c == '-' && i + 1 < s.Length && s[i + 1] == '-')
                {
                    while (i < s.Length && s[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    int level = 1;      // T-SQL'de blok yorumlar iç içe olabilir
                    i += 2;
                    while (i < s.Length && level > 0)
                    {
                        if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '/') { level--; i += 2; }
                        else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*') { level++; i += 2; }
                        else i++;
                    }
                    continue;
                }

                if (c == '\'' || c == '"' || c == '[')
                {
                    char close = c == '[' ? ']' : c;
                    var text = new StringBuilder();
                    for (i++; i < s.Length; i++)
                    {
                        if (s[i] != close) { text.Append(s[i]); continue; }
                        if (i + 1 < s.Length && s[i + 1] == close) { text.Append(close); i++; continue; }
                        break;
                    }
                    i++;
                    result.Add(new Token { Kind = c == '\'' ? TokenKind.Text : TokenKind.Quoted, Text = text.ToString() });
                    continue;
                }

                int start = i;
                if (char.IsLetter(c) || c == '_' || c == '@' || c == '#')
                {
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '@' || s[i] == '#' || s[i] == '$')) i++;
                    string word = s.Substring(start, i - start);
                    if (i < s.Length && s[i] == '\'' && string.Equals(word, "N", StringComparison.OrdinalIgnoreCase)) continue;   // N'metin'
                    result.Add(new Token { Kind = TokenKind.Word, Text = word });
                }
                else if (char.IsDigit(c))
                {
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.')) i++;
                    result.Add(new Token { Kind = TokenKind.Number, Text = s.Substring(start, i - start) });
                }
                else
                {
                    // <=, >=, <>, !=, *=, += gibi işaretler eşitlik sayılmasın diye bütün tutulur.
                    i++;
                    if ("<>!*+-/%&|^".IndexOf(c) >= 0 && i < s.Length && (s[i] == '=' || (c == '<' && s[i] == '>'))) i++;
                    result.Add(new Token { Kind = TokenKind.Symbol, Text = s.Substring(start, i - start) });
                }
            }
            return result;
        }

        private Token Current => Peek(0);

        private Token Peek(int offset) =>
            at + offset < tokens.Count ? tokens[at + offset] : new Token { Kind = TokenKind.End, Text = "" };

        private bool Take(string word)
        {
            if (!Current.Is(word)) return false;
            at++;
            return true;
        }

        // ---------- Sorgu ----------

        /// <summary>Kapatma parantezine (ya da metnin sonuna) kadar okur; parantezi tüketmez.</summary>
        private void ReadBlock(Scope parent)
        {
            if (++depth > MaxDepth) { at = tokens.Count; depth--; return; }

            var scope = new Scope { Parent = parent };
            while (Current.Kind != TokenKind.End && !Current.IsSymbol(")"))
            {
                Token token = Current;
                if (token.IsSymbol("(")) { ReadParentheses(scope); continue; }

                at++;
                if (token.Is("SELECT"))
                {
                    scope = new Scope { Parent = parent };
                    ReadSelectList(scope);
                }
                else if (token.Is("DELETE") || token.Is("INSERT") || token.IsSymbol(";")) scope = new Scope { Parent = parent };
                else if (token.Is("WITH"))
                {
                    if (Current.IsName) ReadCtes(parent);
                }
                else if (token.Is("UPDATE"))
                {
                    // Hedef çoğu zaman FROM'daki takma addır; tablolar FROM'dan alınır.
                    scope = new Scope { Parent = parent };
                    ReadPath();
                }
                else if (token.Is("MERGE"))
                {
                    scope = new Scope { Parent = parent };
                    Take("INTO");
                    ReadSource(scope);
                }
                else if (token.Is("FROM") || token.Is("USING")) ReadFrom(scope);
                else if (token.Is("WHERE")) FindLinks(ReadCondition(scope), scope, null, JoinMode.Inner);
            }
            depth--;
        }

        private void ReadSelectList(Scope scope)
        {
            selects.Add(scope);
            while (Current.Is("DISTINCT") || Current.Is("ALL")) at++;
            if (Take("TOP"))
            {
                if (Current.IsSymbol("(")) SkipParentheses(); else at++;
                Take("PERCENT");
                if (Current.Is("WITH") && Peek(1).Is("TIES")) at += 2;
            }

            int level = 0;
            bool itemStart = true, afterValue = false;      // değerden hemen sonra gelen ad takma addır
            while (Current.Kind != TokenKind.End && !Current.IsSymbol(";"))
            {
                Token token = Current;
                if (level == 0 && (token.IsSymbol(")") || (token.Kind == TokenKind.Word && EndsSelectList.Contains(token.Text)))) return;

                if (token.IsSymbol("("))
                {
                    if (!StartsQuery()) { at++; level++; itemStart = afterValue = false; continue; }
                    ReadParentheses(scope);
                    itemStart = false;
                    afterValue = true;
                }
                else if (token.IsSymbol(")")) { at++; level--; afterValue = true; }
                else if (token.IsSymbol("*") && itemStart && level == 0) { at++; scope.Selected.Add(new[] { null, "*" }); }
                else if (token.Is("AS"))
                {
                    at++;       // takma ad ya da CAST'in tipi
                    if (Current.Kind == TokenKind.Word || Current.Kind == TokenKind.Quoted || Current.Kind == TokenKind.Text) at++;
                    afterValue = true;
                }
                else if (token.IsName)
                {
                    bool alias = afterValue || (itemStart && level == 0 && Peek(1).IsSymbol("="));
                    ReadSelectedName(scope, alias);
                    itemStart = false;
                    afterValue = true;
                }
                else
                {
                    at++;
                    itemStart = level == 0 && token.IsSymbol(",");
                    afterValue = token.Kind == TokenKind.Number || token.Kind == TokenKind.Text || token.Is("END") || token.Is("NULL");
                }
            }
        }

        private void ReadSelectedName(Scope scope, bool alias)
        {
            List<string> path = ReadPath();
            bool star = Current.IsSymbol("*") && at > 0 && tokens[at - 1].IsSymbol(".");
            if (star) at++;
            else if (Current.IsSymbol("(")) return;      // fonksiyon adı; içindekiler ayrıca okunur

            if (star) path.Add("*");
            string name = path[path.Count - 1];
            if (!alias && name != null && !name.StartsWith("@", StringComparison.Ordinal))
                scope.Selected.Add(new[] { path.Count > 1 ? path[path.Count - 2] : null, name });
        }

        private void ResolveSelected(Scope scope)
        {
            foreach (string[] item in scope.Selected)
            {
                var sources = new List<QuerySource>();
                if (item[0] == null) sources.AddRange(scope.Sources.Where(s => !s.IsDerived));
                for (Scope s = scope; item[0] != null && s != null && sources.Count == 0; s = s.Parent)
                    sources.AddRange(s.Sources.Where(x => Same(x.Alias ?? x.Name, item[0])).Take(1));

                if (item[1] != "*") Selected.Add(new QueryColumn { Name = item[1], Sources = sources });
                else foreach (QuerySource source in sources) source.AllColumns = true;
            }
        }

        /// <summary>FROM'dan sonrası: tablolar, JOIN'ler ve ON koşulları. Bunlardan olmayan ilk sözcükte durur.</summary>
        private void ReadFrom(Scope scope)
        {
            QuerySource joined = ReadSource(scope);
            var join = JoinMode.Inner;
            bool cross = false;
            var open = new Stack<Tuple<QuerySource, JoinMode>>();   // a JOIN b JOIN c ON ... ON ...

            while (true)
            {
                Token token = Current;
                if (token.Is("INNER") || token.Is("OUTER")) at++;
                else if (token.Is("CROSS")) { at++; cross = true; }
                else if (token.Is("LEFT") || token.Is("FULL")) { at++; join = JoinMode.Left; }   // FULL'ün diyagramdaki en yakını Left
                else if (token.Is("RIGHT")) { at++; join = JoinMode.Right; }
                else if (token.Is("HASH") || token.Is("LOOP") || token.Is("MERGE") && Peek(1).Is("JOIN")) at++;
                else if (token.Is("JOIN"))
                {
                    at++;
                    joined = ReadSource(scope);
                    if (!cross) open.Push(Tuple.Create(joined, join));
                    join = JoinMode.Inner;
                    cross = false;
                }
                else if (token.Is("APPLY") || token.IsSymbol(","))
                {
                    at++;
                    joined = ReadSource(scope);
                    cross = false;
                }
                else if (token.Is("ON"))
                {
                    at++;
                    Tuple<QuerySource, JoinMode> target = open.Count > 0 ? open.Pop() : Tuple.Create(joined, JoinMode.Inner);
                    FindLinks(ReadCondition(scope), scope, target.Item1, target.Item2);
                }
                else if (token.Is("PIVOT") || token.Is("UNPIVOT") || token.Is("TABLESAMPLE"))
                {
                    at++;
                    while (Current.Kind == TokenKind.Word && !Current.IsSymbol("(")) at++;
                    if (Current.IsSymbol("(")) SkipParentheses();
                    Take("AS");
                    if (Current.IsName) at++;
                }
                else return;
            }
        }

        /// <summary>FROM dışında karşılaşılan parantez: alt sorguysa okunur, değilse içindeki alt sorgular aranır.</summary>
        private void ReadParentheses(Scope scope)
        {
            at++;
            if (StartsQuery()) ReadBlock(scope);
            else
            {
                if (++depth > MaxDepth) at = tokens.Count;
                while (Current.Kind != TokenKind.End && !Current.IsSymbol(")"))
                    if (Current.IsSymbol("(")) ReadParentheses(scope); else at++;
                depth--;
            }
            at++;
        }

        private bool StartsQuery()
        {
            int i = 0;
            while (Peek(i).IsSymbol("(")) i++;
            return Peek(i).Is("SELECT") || (i == 0 && Peek(0).Is("WITH"));
        }

        private void SkipParentheses()
        {
            int level = 0;
            do
            {
                if (Current.IsSymbol("(")) level++;
                else if (Current.IsSymbol(")")) level--;
                at++;
            } while (level > 0 && Current.Kind != TokenKind.End);
        }

        private void ReadCtes(Scope parent)
        {
            while (Current.IsName)
            {
                cteNames.Add(Current.Text);
                at++;
                if (Current.IsSymbol("(")) SkipParentheses();
                if (!Take("AS") || !Current.IsSymbol("(")) return;
                at++;
                ReadBlock(parent);
                at++;
                if (!Current.IsSymbol(",")) return;
                at++;
            }
        }

        private List<string> ReadPath()
        {
            var parts = new List<string>();
            while (Current.IsName || (parts.Count > 0 && Current.Kind == TokenKind.Word))
            {
                parts.Add(Current.Text);
                at++;
                if (!Current.IsSymbol(".")) break;
                at++;
                if (Current.IsSymbol(".")) { parts.Add(null); at++; }   // veritabanı..tablo
            }
            return parts;
        }

        private QuerySource ReadSource(Scope scope)
        {
            QuerySource source;

            if (Current.IsSymbol("("))
            {
                bool query = StartsQuery(), values = Peek(1).Is("VALUES");
                if (!query && !values)
                {
                    // FROM (a JOIN b ON ...) : aynı kapsamın parçası
                    at++;
                    int before = scope.Sources.Count;
                    if (++depth > MaxDepth) at = tokens.Count;
                    ReadFrom(scope);
                    while (Current.Kind != TokenKind.End && !Current.IsSymbol(")"))
                        if (Current.IsSymbol("(")) SkipParentheses(); else at++;
                    depth--;
                    at++;
                    return scope.Sources.Count > before ? scope.Sources[before] : null;
                }
                source = new QuerySource { IsDerived = true, Name = "" };
                if (query) { at++; ReadBlock(scope); at++; } else SkipParentheses();
            }
            else
            {
                List<string> path = ReadPath();
                if (path.Count == 0 || path[path.Count - 1] == null) return null;
                int n = path.Count;
                source = new QuerySource
                {
                    Name = path[n - 1],
                    Schema = n > 1 ? path[n - 2] : null,
                    Database = n > 2 ? path[n - 3] : null
                };
                source.IsDerived = n > 3 || source.Name.StartsWith("@", StringComparison.Ordinal) || source.Name.StartsWith("#", StringComparison.Ordinal) ||
                    (n == 1 && cteNames.Contains(source.Name));

                if (Current.IsSymbol("("))
                {
                    if (!OldHints.Contains(Peek(1).Text)) source.IsDerived = true;     // tablo döndüren fonksiyon
                    SkipParentheses();
                }
            }

            if (Current.Is("FOR") && Peek(1).Is("SYSTEM_TIME"))
                while (Current.Kind == TokenKind.Word && !Current.Is("AS") && !Current.Is("JOIN") && !Current.Is("WHERE") || Current.Kind == TokenKind.Text) at++;

            bool named = Take("AS");
            if (Current.Kind == TokenKind.Quoted || (Current.IsName && !Current.Is("APPLY")) || (named && Current.Kind == TokenKind.Word))
            {
                source.Alias = Current.Text;
                at++;
                if (Current.IsSymbol("(")) SkipParentheses();   // t(kolon, kolon) ya da eski tip ipucu
            }
            if (Current.Is("WITH") && Peek(1).IsSymbol("(")) { at++; SkipParentheses(); }

            scope.Sources.Add(source);
            Sources.Add(source);
            return source;
        }

        // ---------- Koşullar ----------

        private List<Item> ReadCondition(Scope scope, bool nested = false)
        {
            var items = new List<Item>();
            if (++depth > MaxDepth) { at = tokens.Count; depth--; return items; }

            while (Current.Kind != TokenKind.End && !Current.IsSymbol(")") && !Current.IsSymbol(";"))
            {
                Token token = Current;
                bool function = (token.Is("LEFT") || token.Is("RIGHT")) && Peek(1).IsSymbol("(");

                if (token.Is("CASE"))
                {
                    int level = 0;
                    do
                    {
                        if (Current.Is("CASE")) level++;
                        else if (Current.Is("END")) level--;
                        if (Current.IsSymbol("(")) ReadParentheses(scope); else at++;
                    } while (level > 0 && Current.Kind != TokenKind.End);
                    items.Add(new Item { Token = token, Opaque = true });
                    continue;
                }
                if (!nested && ((token.Kind == TokenKind.Word && !function && EndsCondition.Contains(token.Text)) || token.IsSymbol(","))) break;

                at++;
                if (!token.IsSymbol("(")) { items.Add(new Item { Token = token }); continue; }

                if (StartsQuery()) { ReadBlock(scope); items.Add(new Item { Token = token, Opaque = true }); }
                else items.Add(new Item { Token = token, Group = ReadCondition(scope, true) });
                at++;
            }
            depth--;
            return items;
        }

        private void FindLinks(List<Item> items, Scope scope, QuerySource joined, JoinMode join)
        {
            if (items.Any(i => i.Token.Is("OR"))) return;

            var term = new List<Item>();
            foreach (Item item in items.Concat(new[] { (Item)null }))
            {
                if (item != null && !item.Token.Is("AND")) { term.Add(item); continue; }

                if (term.Count == 1 && term[0].Group != null) FindLinks(term[0].Group, scope, joined, join);
                else ReadLink(term, scope, joined, join);
                term.Clear();
            }
        }

        private void ReadLink(List<Item> term, Scope scope, QuerySource joined, JoinMode join)
        {
            int collate = term.FindIndex(i => i.Token.Is("COLLATE"));
            if (collate >= 0 && collate + 2 == term.Count) term = term.Take(collate).ToList();

            int equal = term.FindIndex(i => i.Token.IsSymbol("="));
            if (equal < 0) return;
            QueryColumn left = ReadColumn(term.Take(equal).ToList(), scope), right = ReadColumn(term.Skip(equal + 1).ToList(), scope);
            if (left != null && right != null)
                Links.Add(new QueryLink { Left = left, Right = right, Joined = joined, Join = join });
        }

        private static QueryColumn ReadColumn(List<Item> items, Scope scope)
        {
            // ad ( . ad )*
            if (items.Count % 2 == 0) return null;
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (item.Group != null || item.Opaque) return null;
                if (i % 2 == 1 ? !item.Token.IsSymbol(".") : !(item.Token.IsName || (i > 0 && item.Token.Kind == TokenKind.Word))) return null;
            }

            string name = items[items.Count - 1].Token.Text;
            if (name.StartsWith("@", StringComparison.Ordinal)) return null;

            if (items.Count == 1)
                return new QueryColumn { Name = name, Sources = scope.Sources.Where(s => !s.IsDerived).ToList() };

            string table = items[items.Count - 3].Token.Text, schema = items.Count > 4 ? items[items.Count - 5].Token.Text : null;
            for (Scope s = scope; s != null; s = s.Parent)
            {
                QuerySource source = s.Sources.FirstOrDefault(x => schema == null
                    ? Same(x.Alias ?? x.Name, table)
                    : x.Alias == null && Same(x.Name, table) && (x.Schema == null || Same(x.Schema, schema)));
                if (source != null) return source.IsDerived ? null : new QueryColumn { Name = name, Sources = new List<QuerySource> { source } };
            }
            return null;
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}

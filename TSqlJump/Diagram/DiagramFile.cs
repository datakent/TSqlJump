#nullable disable
using System;
using System.Linq;
using System.Xml.Linq;

namespace TSqlJump.Diagram
{
    /// <summary>
    /// Diyagram dosyasının ortak parçaları. Dosyada yalnızca yerleşim, ayar ve ilişki tanımı bulunur;
    /// sunucu adı, kullanıcı, şifre ya da tablo verisi yazılmaz (filtre metni yazılır).
    /// </summary>
    internal static class DiagramFile
    {
        public const int Version = 1;

        public static object[] SaveColumns(ForeignKeyInfo fk) =>
            new object[] { new XAttribute("oneToOne", fk.IsOneToOne) }
                .Concat(fk.ParentColumns.Select((p, i) => (object)new XElement("pair",
                    new XAttribute("master", p), new XAttribute("detail", fk.ChildColumns[i])))).ToArray();

        /// <summary>Kolonlardan biri artık yoksa null.</summary>
        public static ForeignKeyInfo ReadColumns(XElement element, TableInfo parent, TableInfo child)
        {
            var fk = new ForeignKeyInfo
            {
                Name = "",
                IsVirtual = true,
                IsOneToOne = (bool?)element.Attribute("oneToOne") ?? false,
                Parent = new TableName(parent.Schema, parent.Name),
                Child = new TableName(child.Schema, child.Name)
            };

            foreach (XElement pair in element.Elements("pair"))
            {
                string master = (string)pair.Attribute("master") ?? "", detail = (string)pair.Attribute("detail") ?? "";
                if (parent.IndexOf(master) < 0 || child.IndexOf(detail) < 0) return null;
                fk.ParentColumns.Add(master);
                fk.ChildColumns.Add(detail);
            }
            return fk.ParentColumns.Count == 0 ? null : fk;
        }

        public static XElement SaveName(string element, TableName name) =>
            new XElement(element, new XAttribute("schema", name.Schema), new XAttribute("name", name.Name));

        public static TableName ReadName(XElement element) =>
            element == null ? null : new TableName((string)element.Attribute("schema") ?? "", (string)element.Attribute("name") ?? "");
    }
}

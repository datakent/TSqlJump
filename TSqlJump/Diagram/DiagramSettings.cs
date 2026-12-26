#nullable disable
using System;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace TSqlJump.Diagram
{
    /// <summary>Kullanıcının diyagram tercihlerini küçük bir XML dosyasında saklar. Bağlantı bilgisi içermez.</summary>
    public static class DiagramSettings
    {
        /// <summary>Kayıtlı tercihleri görünüme uygular ve sonraki değişiklikleri aynı dosyaya yazar.</summary>
        public static void Attach(DiagramView view, string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    XElement root = XDocument.Load(file).Root;
                    view.RelatedFirst = (bool?)root.Attribute("relatedFirst") ?? false;
                    view.ReviewBeforeSave = (bool?)root.Attribute("reviewBeforeSave") ?? true;
                    view.Zebra = (bool?)root.Attribute("zebra") ?? false;
                    view.TextScale = (double?)root.Attribute("textScale") ?? 1;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is FormatException) { }

            view.RelatedFirstChanged += (s, e) => Save(view, file);
            view.OptionsChanged += (s, e) => Save(view, file);
        }

        private static void Save(DiagramView view, string file)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                new XDocument(new XElement("dataDiagram",
                    new XAttribute("relatedFirst", view.RelatedFirst),
                    new XAttribute("reviewBeforeSave", view.ReviewBeforeSave),
                    new XAttribute("zebra", view.Zebra),
                    new XAttribute("textScale", view.TextScale))).Save(file);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}

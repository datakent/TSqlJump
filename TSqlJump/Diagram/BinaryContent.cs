#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace TSqlJump.Diagram
{
    /// <summary>İkili bir değerin ne dosyası olduğunu ilk baytlarından tanır.</summary>
    internal sealed class BinaryContent
    {
        /// <summary>Tanımak için okunan baş kısım.</summary>
        public const int HeadLength = 64 * 1024;

        private BinaryContent(string description, string extension)
        {
            Description = description;
            Extension = extension;
        }

        public string Description { get; }

        /// <summary>Noktasız; tanınmayan içerikte "bin".</summary>
        public string Extension { get; }

        /// <summary>Access'ten kalma OLE zarfının içindeki dosyanın başladığı yer; zarf yoksa 0.</summary>
        public int Offset { get; private set; }

        /// <summary>Zarfın içindeki dosyanın uzunluğu; zarf yoksa -1.</summary>
        public long Length { get; private set; } = -1;

        public bool IsWrapped => Offset > 0;

        public static BinaryContent Detect(byte[] head)
        {
            if (TryUnwrap(head, out int offset, out long length))
            {
                BinaryContent inner = Recognise(head.Skip(offset).ToArray());
                if (inner != null)
                {
                    inner.Offset = offset;
                    inner.Length = length;
                    return inner;
                }
            }
            return Recognise(head) ?? new BinaryContent("Binary data", "bin");
        }

        private static BinaryContent Recognise(byte[] b)
        {
            if (Has(b, 0, "\u0089PNG\r\n\u001a\n")) return new BinaryContent("PNG picture", "png");
            if (Has(b, 0, "\u00ff\u00d8\u00ff")) return new BinaryContent("JPEG picture", "jpg");
            if (Has(b, 0, "GIF87a") || Has(b, 0, "GIF89a")) return new BinaryContent("GIF picture", "gif");
            if (Has(b, 0, "BM") && Has(b, 6, "\0\0\0\0")) return new BinaryContent("Bitmap picture", "bmp");
            if (Has(b, 0, "II*\0") || Has(b, 0, "MM\0*")) return new BinaryContent("TIFF picture", "tif");
            if (Has(b, 0, "RIFF") && Has(b, 8, "WEBP")) return new BinaryContent("WebP picture", "webp");
            if (Has(b, 0, "RIFF") && Has(b, 8, "WAVE")) return new BinaryContent("Wave sound", "wav");
            if (Has(b, 0, "\0\0\u0001\0") && b.Length > 5 && b[4] > 0 && b[5] == 0) return new BinaryContent("Icon", "ico");
            if (Has(b, 0, "\u0001\0\0\0") && Has(b, 40, " EMF")) return new BinaryContent("Enhanced metafile", "emf");
            if (Has(b, 0, "\u00d7\u00cd\u00c6\u009a")) return new BinaryContent("Windows metafile", "wmf");
            if (Has(b, 0, "%PDF-")) return new BinaryContent("PDF document", "pdf");
            if (Has(b, 0, "{\\rtf")) return new BinaryContent("Rich text document", "rtf");
            if (Has(b, 0, "<?xml") || Has(b, 0, "\u00ef\u00bb\u00bf<?xml")) return new BinaryContent("XML file", "xml");
            if (Has(b, 0, "ID3")) return new BinaryContent("MP3 sound", "mp3");
            if (Has(b, 4, "ftyp"))
                return Has(b, 8, "hei") ? new BinaryContent("HEIC picture", "heic") : new BinaryContent("MP4 video", "mp4");
            if (Has(b, 0, "PK\u0003\u0004"))
            {
                string names = Latin(b);
                if (names.Contains("word/")) return new BinaryContent("Word document", "docx");
                if (names.Contains("xl/")) return new BinaryContent("Excel workbook", "xlsx");
                if (names.Contains("ppt/")) return new BinaryContent("PowerPoint presentation", "pptx");
                return new BinaryContent("ZIP archive", "zip");
            }
            if (Has(b, 0, "\u00d0\u00cf\u0011\u00e0\u00a1\u00b1\u001a\u00e1"))
            {
                // Eski Office dosyaları aynı kapta durur; türü içindeki akışın adı söyler.
                string names = Latin(b).Replace("\0", "");
                if (names.Contains("WordDocument")) return new BinaryContent("Word document", "doc");
                if (names.Contains("Workbook")) return new BinaryContent("Excel workbook", "xls");
                if (names.Contains("PowerPoint Document")) return new BinaryContent("PowerPoint presentation", "ppt");
                if (names.Contains("__substg1.0_")) return new BinaryContent("Outlook message", "msg");
                return null;
            }
            if (Has(b, 0, "7z\u00bc\u00af\u0027\u001c")) return new BinaryContent("7-Zip archive", "7z");
            if (Has(b, 0, "Rar!\u001a\u0007")) return new BinaryContent("RAR archive", "rar");
            if (Has(b, 0, "\u001f\u008b\u0008")) return new BinaryContent("GZip archive", "gz");
            return null;
        }

        /// <summary>Northwind resimlerindeki gibi: 0x1C15 imzası, nesne başlığı, sınıf adı ve asıl dosya.</summary>
        private static bool TryUnwrap(byte[] head, out int offset, out long length)
        {
            offset = 0;
            length = -1;
            if (!Has(head, 0, "\u0015\u001c")) return false;
            try
            {
                using (var reader = new BinaryReader(new MemoryStream(head)))
                {
                    reader.ReadUInt16();
                    reader.BaseStream.Position = reader.ReadUInt16();
                    reader.ReadUInt32();                            // OLE sürümü
                    if (reader.ReadUInt32() != 2) return false;     // 2: gömülü nesne
                    for (int i = 0; i < 3; i++)                     // sınıf, konu, öğe adları
                    {
                        uint size = reader.ReadUInt32();
                        if (size > 1024) return false;
                        reader.BaseStream.Position += size;
                    }
                    length = reader.ReadUInt32();
                    offset = (int)reader.BaseStream.Position;
                    return length > 0 && offset < head.Length;
                }
            }
            catch (EndOfStreamException) { return false; }
        }

        private static string Latin(byte[] bytes) => Encoding.GetEncoding(28591).GetString(bytes);

        private static bool Has(byte[] bytes, int at, string signature)
        {
            if (bytes.Length < at + signature.Length) return false;
            for (int i = 0; i < signature.Length; i++)
                if (bytes[at + i] != signature[i]) return false;
            return true;
        }
    }
}

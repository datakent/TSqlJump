#nullable disable
using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    // Araç çubuğundan seçilen görünüş: yazı boyutu ve zebra. Container'ın çubukları gridlerin yarısı kadar büyür.
    public sealed partial class TableContainer
    {
        private double textScale = 1;       // gridlere şu an uygulanmış olan
        private Font gridFont;              // null: container'ın kendi yazısı
        private Font barFont;               // başlık, filtre ve alt çubuk; null: container'ın kendi yazısı
        private bool zebra;

        /// <summary>Yazıyla birlikte büyüyen grid ölçüsü.</summary>
        private int GridPx(int value) => (int)Math.Round(Ui.Px(value) * textScale);

        /// <summary>Çubuklar gridin yarısı kadar büyür: grid 1.5x iken 1.25x.</summary>
        private double BarScale => 1 + (textScale - 1) / 2;

        private int BarPx(int value) => (int)Math.Round(Ui.Px(value) * BarScale);

        private void ApplyLook()
        {
            if (zebra != options.Zebra)
            {
                zebra = options.Zebra;
                grid.Invalidate();
                record.Invalidate();
            }
            if (textScale == options.TextScale) return;

            CloseEditor(true);
            double oldScale = textScale;
            textScale = options.TextScale;

            Font old = gridFont;
            Font font = gridFont = new Font(Font.FontFamily, (float)(Font.SizeInPoints * textScale));
            editor.Font = font;
            placing = true;     // hatalı değer yüzünden açık kalan kutu, ölçüler değişirken kapanmasın
            try
            {
                ScaleGrid(grid, font, oldScale);
                ScaleGrid(record, font, oldScale);
            }
            finally { placing = false; }
            old?.Dispose();

            Font oldBar = barFont;
            barFont = new Font(Font.FontFamily, (float)(Font.SizeInPoints * BarScale));
            foreach (Control bar in new Control[] { header, filterBar, footer, message, editBar }) bar.Font = barFont;
            ScaleBars();
            oldBar?.Dispose();
            FollowCell();
        }

        private void ScaleBars()
        {
            SuspendLayout();
            foreach (GlyphButton button in header.Controls.OfType<GlyphButton>().Concat(new[] { clearFilterButton, refreshButton }))
                button.Size = new Size(BarPx(22), BarPx(22));
            foreach (Button button in new[] { saveButton, showSqlButton, discardButton }) button.MinimumSize = new Size(0, BarPx(25));

            header.Height = filterBar.Height = footer.Height = BarPx(28);
            message.Height = BarPx(22);
            editBar.Height = BarPx(30);
            PlaceHeader();
            PlaceFilter();
            PlaceFooter();
            ResumeLayout(true);
            foreach (Control bar in new Control[] { header, filterBar, footer, message, editBar }) bar.Invalidate(true);
        }

        private void PlaceHeader()
        {
            int y = BarPx(3);
            columnsButton.Location = new Point(BarPx(4), y);
            viewButton.Location = new Point(BarPx(28), y);
            lockButton.Location = new Point(BarPx(52), y);
            relatedButton.Location = new Point(header.Width - BarPx(74), y);
            maximizeButton.Location = new Point(header.Width - BarPx(50), y);
            closeButton.Location = new Point(header.Width - BarPx(26), y);
        }

        private void PlaceFilter()
        {
            filterBox.SetBounds(Ui.Px(3), BarPx(2), filterBar.Width - BarPx(29) - Ui.Px(3), filterBox.Height);
            clearFilterButton.Location = new Point(filterBar.Width - BarPx(26), BarPx(3));
        }

        private void PlaceFooter()
        {
            topLabel.SetBounds(BarPx(5), 0, BarPx(30), footer.Height);
            pageSizeBox.SetBounds(BarPx(36), BarPx(3), BarPx(56), pageSizeBox.Height);
            refreshButton.Location = new Point(footer.Width - BarPx(42), BarPx(3));
            PlaceNavigator();
        }

        private void ScaleGrid(DataGridView g, Font font, double oldScale)
        {
            g.Font = g.DefaultCellStyle.Font = g.ColumnHeadersDefaultCellStyle.Font = g.RowHeadersDefaultCellStyle.Font = font;
            g.ColumnHeadersHeight = GridPx(25);
            g.RowTemplate.Height = GridPx(23);
            foreach (DataGridViewRow row in g.Rows) row.Height = g.RowTemplate.Height;
            if (g.RowHeadersVisible) g.RowHeadersWidth = GridPx(48);

            foreach (DataGridViewColumn column in g.Columns)
            {
                int width = Math.Max(GridPx(30), (int)Math.Round(NormalWidth(column, oldScale) * textScale));
                column.MinimumWidth = Math.Min(column.MinimumWidth, GridPx(30));
                if (column.InheritedAutoSizeMode != DataGridViewAutoSizeColumnMode.Fill) column.Width = width;
                column.MinimumWidth = GridPx(30);
            }
        }

        /// <summary>Kolonun normal yazı boyutundaki genişliği; diyagram dosyasına bu yazılır.</summary>
        private int UnscaledWidth(DataGridViewColumn column) => Ui.Unscale(NormalWidth(column, textScale));

        /// <summary>Tam piksele yuvarlanır; boyutlar arasında gidip gelmek genişliği kaydırmaz.</summary>
        private static int NormalWidth(DataGridViewColumn column, double scale) => (int)Math.Round(column.Width / scale);

        /// <summary>Düzenlenen hücrenin ve "1..2" ile seçilen kolonun rengi zebranın önündedir.</summary>
        private void FormatZebra(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (!zebra || e.RowIndex % 2 != 1 || e.ColumnIndex < 0) return;
            DataGridViewColumn column = ((DataGridView)sender).Columns[e.ColumnIndex];
            if (!column.HasDefaultCellStyle || column.DefaultCellStyle.BackColor.IsEmpty) e.CellStyle.BackColor = Ui.Zebra;
        }
    }
}

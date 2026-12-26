#nullable disable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    /// <summary>İki tabloyu yalnızca diyagram üzerinde bağlama penceresi. Aynı tablo iki tarafta seçilirse ağaç tanımı olur.</summary>
    internal sealed class RelationForm : Form
    {
        private const int PairCount = 4;

        private readonly List<TableInfo> tables;
        private readonly ComboBox masterBox = NewCombo();
        private readonly ComboBox detailBox = NewCombo();
        private readonly ComboBox[] masterColumns = Enumerable.Range(0, PairCount).Select(i => NewCombo()).ToArray();
        private readonly ComboBox[] detailColumns = Enumerable.Range(0, PairCount).Select(i => NewCombo()).ToArray();
        private readonly ComboBox cardinalityBox = NewCombo();
        private readonly ComboBox joinBox = NewCombo();
        private readonly Label error = new Label { AutoSize = true, ForeColor = Ui.Error };
        private readonly Label note;
        private bool filling;

        public RelationForm(IEnumerable<TableInfo> tables, TableInfo master, TableInfo detail)
        {
            this.tables = tables.ToList();

            Text = "New relation (diagram only)";
            Font = new Font("Segoe UI", 9F);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = ShowIcon = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var layout = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Padding = new Padding(Ui.Px(12)) };
            int row = 0;
            Add(layout, row, NewLabel("Master (1)"), null, NewLabel("Detail (N)"));
            Add(layout, ++row, masterBox, NewLabel("→"), detailBox);
            Add(layout, ++row, NewLabel("Master column"), null, NewLabel("Detail column"));
            for (int i = 0; i < PairCount; i++)
                Add(layout, ++row, masterColumns[i], NewLabel("="), detailColumns[i]);
            Add(layout, ++row, NewLabel("Relation"), null, NewLabel("Join"));
            Add(layout, ++row, cardinalityBox, null, joinBox);

            note = NewLabel("");
            note.ForeColor = Ui.Muted;
            AddWide(layout, ++row, note);
            AddWide(layout, ++row, error);

            Button ok = Ui.DialogButton("Create");
            Button cancel = Ui.DialogButton("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            Button swap = Ui.DialogButton("Swap sides");
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            buttons.Controls.AddRange(new Control[] { cancel, ok, swap });
            AddWide(layout, ++row, buttons);
            Controls.Add(layout);

            cardinalityBox.Items.AddRange(new object[] { "1 - N", "1 - 1" });
            cardinalityBox.SelectedIndex = 0;
            joinBox.Items.AddRange(new object[] { "Left: all master rows", "Inner: only masters with details", "Right: also details without a master" });
            joinBox.SelectedIndex = 0;

            foreach (ComboBox box in new[] { masterBox, detailBox })
            {
                box.Items.AddRange(this.tables.Select(t => (object)t.DisplayName).ToArray());
                box.SelectedIndexChanged += (s, e) => FillColumns();
            }

            filling = true;
            masterBox.SelectedIndex = Math.Max(0, this.tables.IndexOf(master));
            detailBox.SelectedIndex = Math.Max(0, this.tables.IndexOf(detail));
            filling = false;
            FillColumns();

            ok.Click += (s, e) => Accept();
            swap.Click += (s, e) =>
            {
                filling = true;
                int m = masterBox.SelectedIndex;
                masterBox.SelectedIndex = detailBox.SelectedIndex;
                detailBox.SelectedIndex = m;
                filling = false;
                FillColumns();
            };
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public ForeignKeyInfo Result { get; private set; }
        public JoinMode Join => (JoinMode)joinBox.SelectedIndex;

        private TableInfo Master => tables[masterBox.SelectedIndex];
        private TableInfo Detail => tables[detailBox.SelectedIndex];

        private void FillColumns()
        {
            if (filling) return;

            Fill(masterColumns, Master);
            Fill(detailColumns, Detail);
            joinBox.Enabled = cardinalityBox.Enabled = Master != Detail;
            error.Text = "";
            note.Text = Master == Detail
                ? "Same table on both sides: it will be shown as a tree. The database is not changed."
                : "The database is not changed. No foreign key is created.";

            // Öneri: master PK'sı ile aynı adlı (ya da Tablo+PK adlı) detay kolonu
            int pair = 0;
            foreach (ColumnInfo key in Master.Columns.Where(c => c.IsPrimaryKey).OrderBy(c => c.KeyOrdinal).Take(PairCount))
            {
                ColumnInfo match = Master == Detail ? null
                    : Detail.FindColumn(key.Name.Equals("id", StringComparison.OrdinalIgnoreCase) ? Master.Name + "Id" : key.Name)
                      ?? Detail.FindColumn(Master.Name + "_" + key.Name)
                      ?? Detail.FindColumn(Master.Name + key.Name);
                masterColumns[pair].SelectedItem = key.Name;
                if (match != null && key.CanCompareWith(match)) detailColumns[pair].SelectedItem = match.Name;
                pair++;
            }

            List<string> detailKey = Detail.Columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            var chosen = detailColumns.Select(c => c.SelectedItem as string).ToList();
            cardinalityBox.SelectedIndex = detailKey.Count > 0 && detailKey.All(chosen.Contains) ? 1 : 0;
        }

        private static void Fill(ComboBox[] boxes, TableInfo table)
        {
            foreach (ComboBox box in boxes)
            {
                box.Items.Clear();
                box.Items.Add("");
                box.Items.AddRange(table.Columns.Where(c => c.IsComparable).Select(c => (object)c.Name).ToArray());
                box.SelectedIndex = 0;
            }
        }

        private void Accept()
        {
            var fk = new ForeignKeyInfo
            {
                Name = "",
                IsVirtual = true,
                IsOneToOne = Master != Detail && cardinalityBox.SelectedIndex == 1,
                Parent = new TableName(Master.Schema, Master.Name),
                Child = new TableName(Detail.Schema, Detail.Name)
            };

            for (int i = 0; i < PairCount; i++)
            {
                string m = masterColumns[i].SelectedItem as string ?? "", d = detailColumns[i].SelectedItem as string ?? "";
                if (m.Length == 0 && d.Length == 0) continue;
                if (m.Length == 0 || d.Length == 0) { error.Text = "Row " + (i + 1) + ": choose a column on both sides."; return; }

                ColumnInfo a = Master.Columns[Master.IndexOf(m)], b = Detail.Columns[Detail.IndexOf(d)];
                if (!a.CanCompareWith(b)) { error.Text = m + " (" + a.TypeDisplay + ") and " + d + " (" + b.TypeDisplay + ") cannot be compared."; return; }
                if (Master == Detail && m == d) { error.Text = "A column cannot be its own parent."; return; }
                if (fk.ChildColumns.Contains(d)) { error.Text = d + " is used twice."; return; }

                fk.ParentColumns.Add(m);
                fk.ChildColumns.Add(d);
            }

            if (fk.ParentColumns.Count == 0) { error.Text = "Choose at least one column pair."; return; }

            Result = fk;
            DialogResult = DialogResult.OK;
        }

        private static ComboBox NewCombo() => new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Ui.Px(230) };

        private static Label NewLabel(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(Ui.Px(3), Ui.Px(5), Ui.Px(3), Ui.Px(3)) };

        private static void Add(TableLayoutPanel layout, int row, Control left, Control middle, Control right)
        {
            layout.Controls.Add(left, 0, row);
            if (middle != null) layout.Controls.Add(middle, 1, row);
            layout.Controls.Add(right, 2, row);
        }

        private static void AddWide(TableLayoutPanel layout, int row, Control control)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 3);
        }
    }
}

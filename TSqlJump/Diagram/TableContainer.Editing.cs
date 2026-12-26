#nullable disable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    // Kilit, hücre düzenleme ve kaydetme. Değişiklikler kaydedilene kadar bellekte, satırın anahtarıyla durur;
    // bu yüzden sayfa, filtre ya da master değişince kaybolmaz.
    public sealed partial class TableContainer
    {
        private static readonly Color EditedBack = Color.FromArgb(255, 242, 196);

        private readonly DiagramOptions options;
        private readonly List<RowEdit> edits = new List<RowEdit>();
        private readonly GlyphButton lockButton = new GlyphButton(Glyph.Lock);
        private readonly Panel editBar = new Panel();
        private readonly Label editLabel = new Label();
        private readonly Button saveButton = new Button();
        private readonly Button showSqlButton = new Button { Text = "Show SQL…" };
        private readonly Button discardButton = new Button { Text = "Discard" };
        private readonly CellEditor editor = new CellEditor();
        private bool unlocked;
        private bool saving;

        // Açık düzenleme kutusu; editNode null ise kapalı
        private DataGridView editSource;
        private Node editNode;
        private int editColumn;
        private string editInitial;
        private bool placing;           // kutu yeniden yerleştirilirken kaydırma ve boyut olayları onu kapatmasın

        /// <summary>Tab, Enter ve Esc'i grid'e ya da forma kaptırmayan hücre kutusu.</summary>
        private sealed class CellEditor : TextBox
        {
            protected override bool IsInputKey(Keys keyData)
            {
                Keys key = keyData & Keys.KeyCode;
                return key == Keys.Tab || key == Keys.Enter || key == Keys.Escape || base.IsInputKey(keyData);
            }
        }

        // ---------- Kilit ----------

        private void ToggleLock()
        {
            if (unlocked)
            {
                CloseEditor(true);
                if (!ConfirmLosingEdits("Lock " + Table.DisplayName + "?")) return;
                DiscardEdits();
            }
            else
            {
                string reason = TableWriter.WhyReadOnly(Table);
                ShowMessage(reason);
                if (reason != null) return;
            }

            unlocked = !unlocked;
            lockButton.Glyph = unlocked ? Glyph.Unlock : Glyph.Lock;
            tips.SetToolTip(lockButton, unlocked ? "Editing is on. Click to lock." : LockedTip);
            grid.Invalidate();
            record.Invalidate();
        }

        private const string LockedTip = "Read-only. Click to unlock and edit cells.";

        /// <summary>Açık kutuyu kapatır; kaydedilmemiş değişiklik kaldıysa true.</summary>
        public bool FinishEditing()
        {
            CloseEditor(true);
            return edits.Count > 0;
        }

        /// <summary>Kaydedilmemiş değişiklik varsa sorar. false: kullanıcı vazgeçti.</summary>
        public bool ConfirmLosingEdits(string question)
        {
            return edits.Count == 0 || MessageBox.Show(this,
                question + "\r\n\r\n" + Count(edits.Count) + " not saved to the database will be lost.",
                "Unsaved changes", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
        }

        private static string Count(int rows) => rows == 1 ? "1 changed row" : rows + " changed rows";

        // ---------- Değişiklikler ----------

        /// <summary>Hücrenin ekrandaki değeri: varsa kaydedilmemiş olan.</summary>
        private static object ValueOf(Node node, int column) =>
            IsEdited(node, column) ? node.Edit.Cells[column].Value : node.Values[column];

        private static bool IsEdited(Node node, int column) => node.Edit != null && node.Edit.Cells.ContainsKey(column);

        private RowEdit FindEdit(object[] values) => edits.FirstOrDefault(e => TableWriter.SameKey(Table, e.Row, values));

        /// <param name="original">Veritabanındaki tam değer; gridde kısaltılmış olabilir.</param>
        private void SetValue(Node node, int column, object value, object original)
        {
            RowEdit edit = FindEdit(node.Values);
            if (edit == null) edits.Add(edit = new RowEdit { Row = node.Values });
            if (!edit.Cells.TryGetValue(column, out CellEdit cell)) edit.Cells.Add(column, cell = new CellEdit { Original = original });

            cell.Value = value;
            if (TableWriter.SameValue(cell.Value, cell.Original)) edit.Cells.Remove(column);
            ShowMessage(null);
            RefreshEdits();
        }

        private void SetValue(Node node, int column, object value) => SetValue(node, column, value, node.Values[column]);

        private void UndoCell(Node node, int column)
        {
            node.Edit.Cells.Remove(column);
            ShowMessage(null);
            RefreshEdits();
        }

        private void UndoRow(Node node)
        {
            edits.Remove(node.Edit);
            ShowMessage(null);
            RefreshEdits();
        }

        private void DiscardEdits()
        {
            CloseEditor(false);
            edits.Clear();
            ShowMessage(null);
            RefreshEdits();
        }

        private void RefreshEdits()
        {
            edits.RemoveAll(e => e.Cells.Count == 0);
            for (int i = 0; i < grid.Rows.Count; i++)
            {
                Node node = NodeAt(i);
                if (!node.IsMore) node.Edit = edits.Count == 0 ? null : FindEdit(node.Values);
            }
            grid.Invalidate();
            ShowRecord();
            ShowEditBar();
        }

        private void ShowEditBar()
        {
            editLabel.Text = Count(edits.Count);
            saveButton.Text = options.ReviewBeforeSave ? "Review and save…" : "Save";
            showSqlButton.Visible = !options.ReviewBeforeSave;
            editBar.Visible = edits.Count > 0;
            editBar.Enabled = !saving;
        }

        // ---------- Düzenleme kutusu ----------

        /// <param name="typed">Düzenlemeyi başlatan karakter; null ise eldeki değer düzenlenir.</param>
        private void BeginEdit(DataGridView source, Node node, int column, string typed)
        {
            CloseEditor(true);
            if (!unlocked || saving || node == null || node.IsMore) return;

            ColumnInfo info = Table.Columns[column];
            string reason = TableWriter.WhyReadOnly(info);
            if (reason != null) { ShowMessage(reason); return; }

            object value = ValueOf(node, column);
            if (info.Kind == ColumnKind.Bit && typed == null)
            {
                SetValue(node, column, !(value is bool bit && bit));
                return;
            }
            if (info.Kind == ColumnKind.LongText || (value is string text && text.IndexOfAny(new[] { '\r', '\n' }) >= 0))
            {
                OpenTextWindow(node, column);
                return;
            }

            ShowMessage(null);
            DataGridViewCell cell = CellOf(source, node, column);
            if (cell == null) return;
            source.CurrentCell = cell;      // görünmüyorsa kaydırır
            if (!PlaceEditor(source, node, column)) return;

            editInitial = typed == null ? ValueText.ToEdit(value, info) : null;
            editor.Text = typed ?? editInitial;
            editor.TextAlign = info.IsNumeric && source == grid ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            editor.Visible = true;
            editor.BringToFront();
            editor.Focus();
            if (typed == null) editor.SelectAll(); else editor.Select(editor.TextLength, 0);

            editSource = source;
            editColumn = column;
            editNode = node;
        }

        private DataGridViewCell CellOf(DataGridView source, Node node, int column)
        {
            int row = source == grid ? IndexOf(node) : RecordRowOf(Table.Columns[column]);
            return row < 0 ? null : source.Rows[row].Cells[source == grid ? column : 1];
        }

        /// <summary>Kutuyu hücrenin üstüne oturtur. false: hücre görünmüyor.</summary>
        private bool PlaceEditor(DataGridView source, Node node, int column)
        {
            DataGridViewCell cell = CellOf(source, node, column);
            if (cell == null) return false;

            Rectangle area = source.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, true);
            if (source == grid && IsTreeColumn(column))
            {
                int indent = Math.Min(ExpanderBounds(node).Right, Math.Max(0, area.Width - Ui.Px(60)));
                area = new Rectangle(area.Left + indent, area.Top, area.Width - indent, area.Height);
            }
            if (area.Width <= 0 || area.Height <= 0) return false;

            area.Offset(source.Location);
            area.Width = Math.Min(Math.Max(area.Width, Ui.Px(60)), Math.Max(Ui.Px(20), body.Width - area.Left));
            editor.Bounds = area;
            return true;
        }

        /// <summary>Alan değişti (pencere boyutu ya da hata satırı): kutu hücresiyle birlikte görünür kalsın.</summary>
        private void FollowCell()
        {
            if (editNode == null || placing) return;
            placing = true;
            try
            {
                DataGridViewCell cell = CellOf(editSource, editNode, editColumn);
                if (cell != null && editSource.GetRowDisplayRectangle(cell.RowIndex, true).Height < cell.OwningRow.Height && cell.RowIndex > 0)
                    editSource.FirstDisplayedScrollingRowIndex = Math.Min(cell.RowIndex, editSource.FirstDisplayedScrollingRowIndex + 2);
                if (!PlaceEditor(editSource, editNode, editColumn)) CloseEditor(true);
            }
            finally { placing = false; }
        }

        /// <summary>Yazılanı değişiklik olarak alır. false: değer geçersiz, kutu açık kaldı.</summary>
        private bool CommitEditor()
        {
            if (editNode == null) return true;

            if (editor.Text != editInitial)
            {
                if (!ValueText.TryParse(editor.Text, Table.Columns[editColumn], out object value, out string error))
                {
                    placing = true;
                    ShowMessage(error);
                    placing = false;
                    FollowCell();
                    return false;
                }
                Node node = editNode;
                HideEditor();
                SetValue(node, editColumn, value);
                return true;
            }
            HideEditor();
            return true;
        }

        /// <summary>Kutuyu her durumda kapatır; geçersiz değer alınmaz ve nedeni yazılır.</summary>
        private void CloseEditor(bool keep)
        {
            if (editNode == null || (keep && CommitEditor())) return;
            HideEditor();
        }

        private void HideEditor()
        {
            editNode = null;        // Leave olayı kutuyu ikinci kez işlemesin
            if (editor.Focused) editSource.Focus();
            editor.Visible = false;
        }

        private void OnEditorKeyDown(object sender, KeyEventArgs e)
        {
            if (editNode == null) return;
            if (e.KeyCode == Keys.Enter) CommitEditor();
            else if (e.KeyCode == Keys.Escape) { ShowMessage(null); CloseEditor(false); }
            else if (e.KeyCode == Keys.Tab)
            {
                DataGridView source = editSource;
                Node node = editNode;
                int column = editColumn;
                if (CommitEditor()) EditNext(source, node, column, e.Shift ? -1 : 1);
            }
            else return;
            e.Handled = e.SuppressKeyPress = true;
        }

        /// <summary>Tab: aynı satırda düzenlenebilen bir sonraki kolona geçer.</summary>
        private void EditNext(DataGridView source, Node node, int column, int direction)
        {
            // Kayıt görünümü tablo sırasıyla, liste ekrandaki sırayla ilerler. Bit ve uzun metin kutuda düzenlenmediği için atlanır.
            var order = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible)
                .OrderBy(c => source == grid ? c.DisplayIndex : c.Index).Select(c => c.Index).ToList();
            for (int i = order.IndexOf(column) + direction; i >= 0 && i < order.Count; i += direction)
            {
                ColumnInfo info = Table.Columns[order[i]];
                if (info.Kind == ColumnKind.Bit || info.Kind == ColumnKind.LongText || TableWriter.WhyReadOnly(info) != null) continue;
                BeginEdit(source, node, order[i], null);
                return;
            }
        }

        private int RecordRowOf(ColumnInfo column)
        {
            for (int i = 0; i < record.Rows.Count; i++)
                if (record.Rows[i].Tag == column) return i;
            return -1;
        }

        private static bool HasWindow(ColumnInfo column) => column.Kind == ColumnKind.Text || column.Kind == ColumnKind.LongText;

        private bool CanEdit(ColumnInfo column) => unlocked && !saving && TableWriter.WhyReadOnly(column) == null;

        /// <summary>Kilit açıkken hücreyi düzenler, kapalıyken değeri pencerede gösterir. Ağaç kolonunda dal açılır.</summary>
        private void OnCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            Node node = NodeAt(e.RowIndex);
            if (node == null || picking) return;

            bool onTree = e.ColumnIndex >= 0 && IsTreeColumn(e.ColumnIndex);
            if (unlocked && e.ColumnIndex >= 0)
            {
                if (!onTree || !IsOnExpander(node)) BeginEdit(grid, node, e.ColumnIndex, null);
            }
            else if (tree != null && (e.ColumnIndex < 0 || node.IsMore || (onTree && node.HasChildren))) Toggle(node);
            else if (e.ColumnIndex >= 0) ViewLater(node, e.ColumnIndex);
        }

        /// <summary>Pencere çift tıklama bitince açılır; yoksa grid fareyi basılı sanabilir.</summary>
        private void ViewLater(Node node, int column)
        {
            if (node == null || node.IsMore || column < 0 || picking || IsFile(Table.Columns[column])) return;
            BeginInvoke(new Action(() => OpenTextWindow(node, column)));
        }

        /// <summary>Metnin tamamını ayrı pencerede açar. Kilitliyken ya da kolon düzenlenemiyorsa yalnızca okunur.</summary>
        private async void OpenTextWindow(Node node, int column)
        {
            CloseEditor(true);
            ColumnInfo info = Table.Columns[column];
            bool edit = CanEdit(info);
            object original = IsEdited(node, column) ? node.Edit.Cells[column].Original : node.Values[column];

            // Gridde uzun metnin yalnızca başı var; tamamı o anda okunur. Düzenlenecekse kısa metin de tazelenir.
            if (!IsEdited(node, column) && (original is ClippedValue || (edit && info.Kind == ColumnKind.LongText)))
            {
                if (TableWriter.WhyReadOnly(Table) != null) { ShowMessage("The whole text cannot be read: this table has no usable key."); return; }
                try
                {
                    bool found = await Task.Run(() => TableWriter.TryReadValue(connectionFactory, Table, node.Values, column, out original));
                    if (IsDisposed || (edit && !CanEdit(info))) return;
                    if (!found) { ShowMessage("This row no longer exists. Reload the table."); return; }
                }
                catch (Exception ex)
                {
                    if (!IsDisposed) ShowMessage(ex.Message);
                    return;
                }
            }

            object value = IsEdited(node, column) ? node.Edit.Cells[column].Value : original;
            using (var form = new LongTextForm(Table.DisplayName + "." + info.Name, value == null ? null : value as string ?? ValueText.ToDisplay(value, info), info, !edit, options.TextScale))
                if (form.ShowDialog(FindForm()) == DialogResult.OK && !TableWriter.SameValue(form.Value, value))
                    SetValue(node, column, form.Value, original);
        }

        // ---------- Klavye ve menü ----------

        private bool HandleEditKey(DataGridView source, KeyEventArgs e)
        {
            Node node = CurrentNode;
            int column = CurrentColumn(source);
            if (node == null || column < 0) return false;

            if (e.KeyCode == Keys.F2 && e.Shift && HasWindow(Table.Columns[column]))
            {
                OpenTextWindow(node, column);
                return true;
            }
            if (e.KeyCode == Keys.F2)
            {
                if (unlocked) BeginEdit(source, node, column, null);
                else ShowMessage("This table is locked. Click the padlock to edit.");
                return true;
            }
            if (unlocked && e.Control && (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0))
            {
                SetNull(node, column);
                return true;
            }
            return false;
        }

        private void OnGridKeyPress(object sender, KeyPressEventArgs e)
        {
            var source = (DataGridView)sender;
            int column = CurrentColumn(source);
            if (!unlocked || char.IsControl(e.KeyChar) || column < 0) return;
            bool toggle = e.KeyChar == ' ' && Table.Columns[column].Kind == ColumnKind.Bit;
            BeginEdit(source, CurrentNode, column, toggle ? null : e.KeyChar.ToString());
            e.Handled = true;
        }

        private int CurrentColumn(DataGridView source)
        {
            if (source.CurrentCell == null) return -1;
            return source == grid ? source.CurrentCell.ColumnIndex : Table.Columns.IndexOf((ColumnInfo)source.CurrentRow.Tag);
        }

        private void SetNull(Node node, int column)
        {
            ColumnInfo info = Table.Columns[column];
            string reason = TableWriter.WhyReadOnly(info) ?? (info.IsNullable ? null : info.Name + " does not allow NULL.");
            if (reason != null) { ShowMessage(reason); return; }

            if (info.Kind != ColumnKind.LongText || IsEdited(node, column)) SetValue(node, column, null);
            else SetLongTextNull(node, column);
        }

        private async void SetLongTextNull(Node node, int column)
        {
            // Çakışma kontrolü tam değerle yapılır, gridde ise yalnızca başı olabilir.
            try
            {
                object original = null;
                bool found = await Task.Run(() => TableWriter.TryReadValue(connectionFactory, Table, node.Values, column, out original));
                if (IsDisposed || !unlocked || saving) return;
                if (found) SetValue(node, column, null, original);
                else ShowMessage("This row no longer exists. Reload the table.");
            }
            catch (Exception ex) { if (!IsDisposed) ShowMessage(ex.Message); }
        }

        private void AddEditItems(ContextMenuStrip menu, DataGridView source, Node node, int column)
        {
            ColumnInfo info = Table.Columns[column];
            bool editable = CanEdit(info);

            if (editable)
                menu.Items.Add(new ToolStripMenuItem("Edit", null, (s, e) => BeginEdit(source, node, column, null)) { ShortcutKeyDisplayString = "F2" });
            if (HasWindow(info))
                menu.Items.Add(new ToolStripMenuItem(editable ? "Edit in window…" : "View in window…", null, (s, e) => OpenTextWindow(node, column)) { ShortcutKeyDisplayString = "Shift+F2" });
            if (editable && info.IsNullable)
                menu.Items.Add(new ToolStripMenuItem("Set NULL", null, (s, e) => SetNull(node, column)) { ShortcutKeyDisplayString = "Ctrl+0" });
            if (IsEdited(node, column)) menu.Items.Add("Undo this change", null, (s, e) => UndoCell(node, column));
            if (node.Edit != null) menu.Items.Add("Undo all changes in this row", null, (s, e) => UndoRow(node));
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
        }

        // ---------- Kaydetme ----------

        private async void SaveEdits(bool review)
        {
            if (saving || !CommitEditor() || edits.Count == 0) return;

            if (review) { Review(null); return; }

            saving = true;
            ShowEditBar();
            try
            {
                List<RowEdit> batch = edits.ToList();
                SaveResult result = await Task.Run(() => TableWriter.Save(connectionFactory, Table, batch));
                if (IsDisposed) return;
                saving = false;
                if (result.Conflicts.Count > 0) Review(result.Conflicts);
                else ApplySaved(result);
            }
            catch (Exception ex)
            {
                if (!IsDisposed) ShowMessage("Nothing was saved: " + ex.Message);
            }
            finally
            {
                saving = false;
                if (!IsDisposed) ShowEditBar();
            }
        }

        private void Review(List<EditConflict> conflicts)
        {
            using (var form = new ReviewForm(connectionFactory, Table, edits, options, conflicts))
            {
                form.ShowDialog(FindForm());
                if (form.Result != null) ApplySaved(form.Result);
                else RefreshEdits();
                if (form.ConflictsResolved) Reload();   // ekrandaki eski değerler de tazelensin
            }
        }

        private void ApplySaved(SaveResult result)
        {
            var changed = new HashSet<string>(edits.SelectMany(e => e.Cells.Keys).Select(i => Table.Columns[i].Name));
            bool currentSaved = CurrentNode?.Edit != null;

            for (int i = 0; i < grid.Rows.Count; i++)
            {
                Node node = NodeAt(i);
                if (node.Edit == null || !result.Rows.TryGetValue(node.Edit, out object[] values)) continue;
                node.Values = values;
                grid.Rows[i].SetValues(values);
            }

            edits.Clear();
            RefreshEdits();

            // Satırın ağaçtaki ya da master altındaki yeri değiştiyse liste baştan kurulur; yoksa yerinde kalır.
            bool moved = (tree != null && tree.ChildColumns.Concat(tree.ParentColumns).Any(changed.Contains)) ||
                         (Driver != null && Driver.ForeignKey.ChildColumns.Any(changed.Contains));
            if (moved) Reload();
            else if (currentSaved)
                RowChanged?.Invoke(this, new RowChangedEventArgs { DifferentRow = true, ChangedColumns = changed });

            if (result.Notices.Count > 0) ShowMessage("Saved, but " + string.Join("; ", result.Notices.Distinct().Take(5)));
        }

        // ---------- Kurulum ve çizim ----------

        private void BuildEditing()
        {
            lockButton.Click += (s, e) => { grid.Focus(); ToggleLock(); };
            header.Controls.Add(lockButton);
            tips.SetToolTip(lockButton, LockedTip);

            editBar.Dock = DockStyle.Bottom;
            editBar.BackColor = EditedBack;
            editBar.Visible = false;
            editLabel.Dock = DockStyle.Fill;
            editLabel.TextAlign = ContentAlignment.MiddleLeft;
            editLabel.Padding = new Padding(Ui.Px(3), 0, 0, 0);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, Ui.Px(2), 0, 0) };
            foreach (Button button in new[] { saveButton, showSqlButton, discardButton })
            {
                button.AutoSize = true;
                button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                button.Margin = new Padding(0, 0, Ui.Px(4), 0);
                button.UseVisualStyleBackColor = true;
                buttons.Controls.Add(button);
            }
            editBar.Controls.Add(editLabel);
            editBar.Controls.Add(buttons);
            saveButton.Click += (s, e) => SaveEdits(options.ReviewBeforeSave);
            showSqlButton.Click += (s, e) => SaveEdits(true);
            discardButton.Click += (s, e) => DiscardEdits();
            options.Changed += OnOptionsChanged;

            editor.AutoSize = false;
            editor.BorderStyle = BorderStyle.FixedSingle;
            editor.Visible = false;
            editor.KeyDown += OnEditorKeyDown;
            editor.Leave += (s, e) => CloseEditor(true);
            body.Controls.Add(editor);
            body.Resize += (s, e) => FollowCell();

            foreach (DataGridView g in new DataGridView[] { grid, record })
            {
                DataGridView source = g;
                source.Scroll += (s, e) => { if (!placing) CloseEditor(true); };
                source.ColumnWidthChanged += (s, e) => { if (!placing) CloseEditor(true); };
                source.KeyPress += OnGridKeyPress;
                source.CurrentCellChanged += (s, e) => { if (unlocked) source.Invalidate(); };
                source.Paint += (s, e) => PaintCurrentCell(source, e.Graphics);
            }
            record.KeyDown += (s, e) => { if (HandleEditKey(record, e)) e.Handled = e.SuppressKeyPress = true; };
            record.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                if (unlocked) BeginEdit(record, CurrentNode, CurrentColumn(record), null);
                else ViewLater(CurrentNode, CurrentColumn(record));
            };
            ShowEditBar();
        }

        private void OnOptionsChanged(object sender, EventArgs e)
        {
            ShowEditBar();
            ApplyLook();
        }

        /// <summary>Satırın tamamı seçili göründüğü için, düzenlenecek hücre çerçeveyle belli edilir.</summary>
        private void PaintCurrentCell(DataGridView source, Graphics g)
        {
            if (!unlocked || source.CurrentCell == null || CurrentNode == null) return;
            Rectangle area = source.GetCellDisplayRectangle(source == grid ? source.CurrentCell.ColumnIndex : 1, source.CurrentCell.RowIndex, true);
            if (area.Width < 4 || area.Height < 4) return;
            using (var pen = new Pen(Ui.Accent))
                g.DrawRectangle(pen, area.Left, area.Top, area.Width - 2, area.Height - 2);
        }
    }
}

#nullable disable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    /// <summary>Uzun ya da çok satırlı metnin tamamını gösteren pencere; istenirse yalnızca okumak için açılır.</summary>
    internal sealed class LongTextForm : Form
    {
        // SSMS açık kaldıkça pencere bırakıldığı gibi açılır.
        private static Size lastSize;
        private static bool lastWrap = true;

        /// <summary>Yalnızca \n ile ayrılmış satırlar yapıştırılınca da satır satır görünür.</summary>
        private sealed class TextArea : CommandTextBox
        {
            protected override void WndProc(ref Message m)
            {
                const int Paste = 0x302;
                if (m.Msg == Paste && !ReadOnly)
                {
                    try
                    {
                        string text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                        if (text.Contains("\n")) { this.Paste(ToWindows(text)); return; }
                    }
                    catch (System.Runtime.InteropServices.ExternalException) { }    // pano meşgul: kutunun kendi yolu denensin
                }
                base.WndProc(ref m);
            }
        }

        private readonly TextArea box = new TextArea
        {
            Multiline = true, AcceptsReturn = true, AcceptsTab = true, Dock = DockStyle.Fill, MaxLength = 0, HideSelection = false
        };
        private readonly Label info = new Label { Dock = DockStyle.Top, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ColumnInfo column;
        private readonly object value;
        private readonly bool bareNewLines, mixedNewLines, readOnly;
        private readonly string initial;

        public LongTextForm(string title, string value, ColumnInfo column, bool readOnly, double textScale)
        {
            this.value = value;
            this.column = column;
            this.readOnly = readOnly;
            Text = title + (readOnly ? " (read-only)" : "");
            Font = new Font("Segoe UI", 9F);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            MinimumSize = new Size(Ui.Px(420), Ui.Px(240));
            Size = lastSize.IsEmpty ? new Size(Ui.Px(720), Ui.Px(480)) : lastSize;

            // Metin kutusu yalnızca \r\n'i satır sonu sayar; tek \n kullanan metin öyle de geri yazılır.
            bareNewLines = value != null && value.Contains("\n") && !value.Contains("\r");
            mixedNewLines = value != null && !bareNewLines && ToWindows(value) != value;
            box.Font = new Font(Font.FontFamily, (float)(Font.SizeInPoints * textScale * 1.2));     // okumak için gridden biraz iri
            box.ReadOnly = readOnly;
            box.BackColor = Color.White;
            SetWrap(lastWrap);
            box.Text = value == null ? "" : bareNewLines ? ToWindows(value) : value;
            initial = box.Text;
            info.Height = Ui.Px(26);
            info.Padding = new Padding(Ui.Px(4), 0, 0, 0);

            var wrap = new CheckBox { Text = "Word wrap", Checked = lastWrap, AutoSize = true, Dock = DockStyle.Left, Padding = new Padding(Ui.Px(8), 0, 0, 0) };
            Button cancel = Ui.DialogButton(readOnly ? "Close" : "Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, Padding = new Padding(Ui.Px(4)) };
            buttons.Controls.Add(cancel);
            if (!readOnly)
            {
                Button ok = Ui.DialogButton("OK");
                ok.Click += (s, e) => Accept();
                buttons.Controls.Add(ok);
            }
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(48) };
            bottom.Controls.Add(wrap);
            bottom.Controls.Add(buttons);
            Controls.Add(box);
            Controls.Add(info);
            Controls.Add(bottom);
            CancelButton = cancel;

            wrap.CheckedChanged += (s, e) => { SetWrap(lastWrap = wrap.Checked); box.Focus(); };
            box.TextChanged += (s, e) => ShowInfo();
            box.Command = keys =>
            {
                if (keys == (Keys.Control | Keys.A)) { box.SelectAll(); return true; }     // çok satırlı kutuda kendiliğinden çalışmaz
                if (keys != (Keys.Control | Keys.Enter) || readOnly) return false;
                Accept();
                return true;
            };
            Shown += (s, e) => { box.Focus(); box.Select(0, 0); };
            FormClosing += (s, e) =>
            {
                if (WindowState == FormWindowState.Normal) lastSize = Size;
                if (DialogResult != DialogResult.OK && box.Text != initial && MessageBox.Show(this, "Close without keeping the changes to this text?",
                        "Unsaved changes", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
                    e.Cancel = true;
            };
            ShowInfo();
        }

        public object Value { get; private set; }

        /// <summary>Kutudaki metin, veritabanındaki satır sonu biçimiyle. Karışık olan metne dokunulmaz.</summary>
        private string Current => mixedNewLines ? box.Text : bareNewLines ? ToWindows(box.Text).Replace("\r\n", "\n") : ToWindows(box.Text);

        private static string ToWindows(string text) => text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");

        private void SetWrap(bool on)
        {
            box.WordWrap = on;
            box.ScrollBars = on ? ScrollBars.Vertical : ScrollBars.Both;
        }

        private void ShowInfo()
        {
            string text = Current;
            bool tooLong = !readOnly && column.MaxLength > 0 && text.Length > column.MaxLength;
            int lines = text.Length == 0 ? 0 : text.Count(c => c == '\n') + 1;
            info.ForeColor = tooLong ? Ui.Error : Ui.Muted;
            info.Text = column.TypeDisplay + "   ·   " + text.Length.ToString("N0") +
                (column.MaxLength > 0 ? " of " + column.MaxLength.ToString("N0") : "") + (text.Length == 1 && column.MaxLength == 0 ? " character" : " characters") + "   ·   " +
                lines.ToString("N0") + (lines == 1 ? " line" : " lines") + (value == null && text.Length == 0 ? "   ·   NULL" : "");
        }

        private void Accept()
        {
            Value = value;
            if (box.Text != initial)
            {
                if (!ValueText.TryParse(Current, column, out object parsed, out string message))
                {
                    info.ForeColor = Ui.Error;
                    info.Text = message;
                    return;
                }
                Value = parsed;
            }
            DialogResult = DialogResult.OK;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) box.Font.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Kaydetmeden önce UPDATE'leri gösterir, kaydeder ve çakışmada ne yapılacağını sorar.</summary>
    internal sealed class ReviewForm : Form
    {
        private readonly Func<DbConnection> factory;
        private readonly TableInfo table;
        private readonly List<RowEdit> edits;
        private readonly TextBox script = new TextBox
        {
            Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill,
            BackColor = Color.White, MaxLength = 0
        };
        private readonly TextBox problem = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Top, Visible = false,
            BackColor = Color.FromArgb(255, 240, 238), ForeColor = Ui.Error, BorderStyle = BorderStyle.FixedSingle
        };
        private readonly Button save = new Button { Text = "Save", AutoSize = true };
        private readonly Button copy = new Button { Text = "Copy SQL", AutoSize = true };
        private readonly Button cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        private readonly Button keepMine = new Button { Text = "Keep my values", AutoSize = true, Visible = false };
        private readonly Button useTheirs = new Button { Text = "Use database values", AutoSize = true, Visible = false };
        private List<EditConflict> conflicts;
        private bool busy;

        public ReviewForm(Func<DbConnection> factory, TableInfo table, List<RowEdit> edits, DiagramOptions options, List<EditConflict> conflicts)
        {
            this.factory = factory;
            this.table = table;
            this.edits = edits;

            Text = "Save changes to " + table.DisplayName;
            Font = new Font("Segoe UI", 9F);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            Size = new Size(Ui.Px(760), Ui.Px(460));
            MinimumSize = new Size(Ui.Px(560), Ui.Px(300));
            script.Font = new Font("Consolas", 10F);
            problem.Height = Ui.Px(96);

            var skip = new CheckBox
            {
                Text = "Don't show this again, save directly", AutoSize = true, Checked = !options.ReviewBeforeSave,
                Dock = DockStyle.Left, Padding = new Padding(Ui.Px(8), 0, 0, 0)
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, Padding = new Padding(Ui.Px(4)) };
            buttons.Controls.AddRange(new Control[] { cancel, save, copy, useTheirs, keepMine });
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(40) };
            bottom.Controls.Add(skip);
            bottom.Controls.Add(buttons);

            Controls.Add(script);
            Controls.Add(problem);
            Controls.Add(bottom);
            AcceptButton = save;
            CancelButton = cancel;

            save.Click += (s, e) => Save();
            copy.Click += (s, e) =>
            {
                try { Clipboard.SetText(script.Text); }
                catch (System.Runtime.InteropServices.ExternalException) { ShowProblem("The clipboard is in use by another program."); }
            };
            keepMine.Click += (s, e) => Resolve(true);
            useTheirs.Click += (s, e) => Resolve(false);
            Shown += (s, e) => save.Focus();
            FormClosing += (s, e) => { if (busy) e.Cancel = true; };    // sonucu belli olmadan kapanmasın
            FormClosed += (s, e) =>
            {
                // Uyarıyı kapatmak ancak gerçekten kaydedilince geçerli olur; geri açmak her zaman.
                if (Result != null || !skip.Checked) options.ReviewBeforeSave = !skip.Checked;
            };

            ShowScript();
            if (conflicts != null) ShowConflicts(conflicts);
        }

        /// <summary>Kaydedildiyse sonucu, vazgeçildiyse null.</summary>
        public SaveResult Result { get; private set; }

        public bool ConflictsResolved { get; private set; }

        private void ShowScript() => script.Text = TableWriter.BuildScript(table, edits);

        private async void Save()
        {
            SetBusy(true);
            try
            {
                List<RowEdit> batch = edits.ToList();
                SaveResult result = await Task.Run(() => TableWriter.Save(factory, table, batch));
                SetBusy(false);
                if (result.Conflicts.Count > 0) { ShowConflicts(result.Conflicts); return; }
                Result = result;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                SetBusy(false);
                ShowProblem("Nothing was saved: " + ex.Message);
            }
        }

        private void SetBusy(bool value)
        {
            busy = value;
            UseWaitCursor = value;
            save.Enabled = cancel.Enabled = !value;
        }

        private void ShowProblem(string text)
        {
            problem.Text = text;
            problem.Visible = text != null;
        }

        private void ShowConflicts(List<EditConflict> found)
        {
            conflicts = found;
            ShowProblem("Nothing was saved. Someone else changed these rows after you loaded them:\r\n" + string.Join("\r\n", found.Select(Describe)));
            save.Visible = copy.Visible = false;
            useTheirs.Visible = true;
            keepMine.Visible = found.Any(c => !c.RowMissing);
        }

        private string Describe(EditConflict conflict)
        {
            string row = string.Join(", ", table.Columns.Select((c, i) => new { c, i }).Where(x => x.c.OrderOrdinal > 0)
                .Select(x => x.c.Name + " " + ValueText.ToDisplay(conflict.Edit.Row[x.i], x.c)));
            if (conflict.RowMissing) return "• " + row + ": the row was deleted, so your changes to it are dropped";

            ColumnInfo column = table.Columns[conflict.Column];
            CellEdit cell = conflict.Edit.Cells[conflict.Column];
            return "• " + row + ", " + column.Name + ": was " + Short(cell.Original, column) + ", now " + Short(conflict.Current, column) +
                ", yours " + Short(cell.Value, column);
        }

        private static string Short(object value, ColumnInfo column)
        {
            string text = ValueText.ToDisplay(value, column);
            return value == null ? text : "'" + (text.Length > 60 ? text.Substring(0, 60) + "…" : text) + "'";
        }

        private void Resolve(bool mine)
        {
            foreach (EditConflict conflict in conflicts)
            {
                if (conflict.RowMissing) conflict.Edit.Cells.Clear();
                else if (mine && !TableWriter.SameValue(conflict.Edit.Cells[conflict.Column].Value, conflict.Current))
                    conflict.Edit.Cells[conflict.Column].Original = conflict.Current;
                else conflict.Edit.Cells.Remove(conflict.Column);
            }
            edits.RemoveAll(e => e.Cells.Count == 0);
            ConflictsResolved = true;
            if (edits.Count == 0) { DialogResult = DialogResult.Cancel; return; }

            // Yeni hali bir kez daha gösterilir; kaydetmek yine kullanıcının işidir.
            ShowProblem(null);
            save.Visible = copy.Visible = true;
            useTheirs.Visible = keepMine.Visible = false;
            ShowScript();
            save.Focus();
        }
    }
}

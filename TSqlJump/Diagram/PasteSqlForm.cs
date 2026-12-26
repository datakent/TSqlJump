#nullable disable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TSqlJump.Diagram
{
    /// <summary>Yapıştırılan sorgudan hangi tabloların ve bağların geleceğini yazarken gösterir. Sorgu çalıştırılmaz.</summary>
    internal sealed class PasteSqlForm : Form
    {
        private readonly Func<QuerySource, TableName> resolve;
        private readonly TextBox sql = new TextBox
        {
            Multiline = true, AcceptsReturn = true, AcceptsTab = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Dock = DockStyle.Fill, MaxLength = 0
        };
        private readonly TextBox preview = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Bottom,
            BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, TabStop = false
        };
        private readonly Button ok = Ui.DialogButton("Add to diagram");
        private readonly Timer delay = new Timer { Interval = 250 };

        public PasteSqlForm(Func<QuerySource, TableName> resolve)
        {
            this.resolve = resolve;
            Text = "Paste SQL";
            Font = new Font("Segoe UI", 9F);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            Size = new Size(Ui.Px(720), Ui.Px(560));
            MinimumSize = new Size(Ui.Px(420), Ui.Px(360));
            sql.Font = new Font("Consolas", 10F);
            preview.Height = Ui.Px(130);

            var note = new Label
            {
                Text = "The query is only read, never run. Tables and their \"column = column\" links are added to the diagram.",
                Dock = DockStyle.Top, Height = Ui.Px(28), TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Muted, Padding = new Padding(Ui.Px(4), 0, 0, 0)
            };
            Button cancel = Ui.DialogButton("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(Ui.Px(6)) };
            buttons.Controls.AddRange(new Control[] { cancel, ok });

            Controls.Add(sql);
            Controls.Add(preview);
            Controls.Add(buttons);
            Controls.Add(note);
            CancelButton = cancel;

            sql.KeyDown += (s, e) =>
            {
                if (e.KeyData != (Keys.Control | Keys.A)) return;   // çok satırlı kutuda kendiliğinden çalışmaz
                sql.SelectAll();
                e.Handled = e.SuppressKeyPress = true;
            };
            sql.TextChanged += (s, e) => { delay.Stop(); delay.Start(); };
            delay.Tick += (s, e) => { delay.Stop(); ShowPreview(); };
            ok.Click += (s, e) => { delay.Stop(); ShowPreview(); if (ok.Enabled) DialogResult = DialogResult.OK; };

            string copied = ReadClipboard();
            if (copied.IndexOf("from", StringComparison.OrdinalIgnoreCase) >= 0 && SqlLinkReader.Read(copied).Sources.Any(s => resolve(s) != null))
                sql.Text = copied;
            ShowPreview();
            Shown += (s, e) => { sql.Focus(); sql.Select(0, 0); };
        }

        public SqlLinkReader Query { get; private set; }

        private static string ReadClipboard()
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
            catch (System.Runtime.InteropServices.ExternalException) { return ""; }
        }

        private void ShowPreview()
        {
            Query = SqlLinkReader.Read(sql.Text);
            List<string> tables = Query.Sources.Select(resolve).Where(n => n != null).Select(n => n.ToString()).Distinct().ToList();
            List<string> skipped = Query.Sources.Where(s => resolve(s) == null)
                .Select(s => s.Name.Length == 0 ? "subquery " + s.Alias : s.ToString()).Distinct().ToList();
            List<string> links = Query.Links.Select(l => l.ToString()).Distinct().ToList();

            var lines = new List<string>();
            if (tables.Count > 0) lines.Add("Tables:  " + string.Join(", ", tables));
            else lines.Add(sql.TextLength == 0 ? "Paste a query above." : "No table of this database was found in the query.");
            if (links.Count > 0) lines.Add("Links:");
            lines.AddRange(links.Select(l => "    " + l));
            if (skipped.Count > 0) lines.Add("Not on the diagram:  " + string.Join(", ", skipped));

            preview.Lines = lines.ToArray();
            ok.Enabled = tables.Count > 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { delay.Dispose(); sql.Font.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

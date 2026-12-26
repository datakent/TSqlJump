#nullable disable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

namespace TSqlJump.Diagram
{
    /// <summary>
    /// Tablo arama + diyagram. TSqlJump'a taşınacak tek kontrol budur;
    /// dışarıdan yalnızca yeni bağlantı üreten bir fonksiyon ister.
    /// </summary>
    public sealed class DiagramView : UserControl
    {
        private readonly TablePicker picker = new TablePicker { Dock = DockStyle.Fill };
        private readonly DiagramCanvas canvas = new DiagramCanvas { Dock = DockStyle.Fill };
        private readonly Label status = new Label();
        private readonly SplitContainer split = new SplitContainer();
        private readonly DiagramToolbar bar = new DiagramToolbar();
        private readonly HintBar hint = new HintBar { Dock = DockStyle.Bottom, Visible = false };   // üstte olsaydı tablolar tıklanacakken aşağı kayardı
        private readonly Timer changeTimer = new Timer { Interval = 800 };
        private readonly List<KeyValuePair<string, Action<TableName>>> tableCommands = new List<KeyValuePair<string, Action<TableName>>>();
        private string databaseName;
        private string fileName;        // null: henüz kaydedilmedi
        private string savedContent;
        private bool opening;

        private const string FileFilter = "Diagram (*.tsqldiagram)|*.tsqldiagram|All files (*.*)|*.*";

        public DiagramView()
        {
            Font = new Font("Segoe UI", 9F);
            Size = new Size(Ui.Px(1000), Ui.Px(600));

            split.Dock = DockStyle.Fill;
            split.FixedPanel = FixedPanel.Panel1;
            split.Size = Size;
            split.SplitterWidth = Ui.Px(5);
            split.SplitterDistance = Ui.Px(280);
            split.Panel1.Controls.Add(picker);
            split.Panel2.Controls.Add(canvas);
            split.Panel2.Controls.Add(hint);

            status.Dock = DockStyle.Bottom;
            status.Height = Ui.Px(24);
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.AutoEllipsis = true;

            bar.Tables.Click += (s, e) => ShowTableList(split.Panel1Collapsed);
            bar.Open.Click += async (s, e) => await OpenDiagramAsync();
            bar.Save.ButtonClick += (s, e) => SaveDiagram(false);
            bar.SaveAs.Click += (s, e) => SaveDiagram(true);
            bar.Pick.Click += (s, e) => { if (canvas.IsPicking) canvas.StopPicking(); else canvas.StartPicking(); };
            bar.NewRelation.Click += (s, e) => canvas.NewRelation();
            bar.PasteSql.Click += async (s, e) => await PasteSqlAsync();
            bar.Zebra.Click += (s, e) => Zebra = !Zebra;
            foreach (ToolStripItem item in bar.TextSize.DropDownItems) item.Click += (s, e) => TextScale = (double)((ToolStripItem)s).Tag;
            OptionsChanged += (s, e) => bar.ShowLook(Zebra, TextScale);
            bar.ShowLook(Zebra, TextScale);
            bar.Clear.Click += (s, e) => ClearDiagram();

            Controls.Add(split);
            Controls.Add(bar);
            Controls.Add(status);

            picker.GetState = canvas.GetState;
            picker.Chosen += async table => await canvas.AddTableAsync(table);
            canvas.TablesChanged += (s, e) => picker.RefreshStates();
            picker.MenuRequested += ShowTableMenu;
            canvas.TableMenuRequested += ShowTableMenu;
            canvas.Error += text => ShowStatus(text, true);
            canvas.PickingChanged += (s, e) =>
            {
                bar.Pick.Checked = canvas.IsPicking;
                if (canvas.IsPicking) hint.ShowHint(canvas.PickingHint + "        Esc: cancel");
                else hint.ShowResult(canvas.PickingResult, canvas.CanSwapResult);
                ShowStatus("", false);
            };
            hint.SwapClick += (s, e) => canvas.SwapResult();
            hint.CloseClick += (s, e) => { if (canvas.IsPicking) canvas.StopPicking(); else canvas.DismissResult(); };

            // Diyagramı değiştiren her işlemi ayrı ayrı izlemek yerine kayıtlı haliyle ara ara karşılaştırılır.
            changeTimer.Tick += (s, e) => { if (Visible && !opening && MouseButtons == MouseButtons.None) ShowFileName(); };
        }

        /// <param name="connectionFactory">
        /// Her çağrıda doğru veritabanına bakan YENİ (açık ya da kapalı) bir bağlantı döndürmeli; arka plan thread'inden çağrılır.
        /// </param>
        public async Task ConnectAsync(Func<DbConnection> connectionFactory)
        {
            ShowStatus("Reading tables…", false);
            var reader = new SchemaReader(connectionFactory);
            Tuple<List<TableSummary>, List<ForeignKeyInfo>, string> schema;
            picker.Busy = true;
            try { schema = await Task.Run(() => Tuple.Create(reader.ReadTables(), reader.ReadForeignKeys(), reader.ReadDatabaseName())); }
            finally { if (!IsDisposed) picker.Busy = false; }
            if (IsDisposed) return;

            databaseName = schema.Item3;
            bar.ShowDatabase(databaseName);
            canvas.Connect(connectionFactory, schema.Item2);
            SetFile(null);
            picker.SetTables(schema.Item1);
            picker.FocusSearch();
            ShowStatus(schema.Item1.Count + " tables, " + schema.Item2.Count + " foreign keys" +
                (tableCommands.Count == 0 ? "" : "        Right-click a table's title, or its row in the list, for more"), false);
        }

        /// <summary>Diyagrama yer açmak için soldaki tablo listesini gizler ya da geri getirir.</summary>
        public void ShowTableList(bool visible)
        {
            split.Panel1Collapsed = !visible;
            bar.Tables.Checked = visible;
            FocusDefault();
        }

        /// <summary>Tablo listesinde ilişkili tablolar üste alınsın mı? Saklamak, kontrolü barındıran uygulamanın işidir.</summary>
        public bool RelatedFirst { get => picker.RelatedFirst; set => picker.RelatedFirst = value; }

        public event EventHandler RelatedFirstChanged
        {
            add => picker.RelatedFirstChanged += value;
            remove => picker.RelatedFirstChanged -= value;
        }

        /// <summary>Kaydetmeden önce UPDATE'ler gösterilsin mi? Kullanıcı kayıt penceresinden değiştirir.</summary>
        public bool ReviewBeforeSave { get => canvas.Options.ReviewBeforeSave; set => canvas.Options.ReviewBeforeSave = value; }

        /// <summary>Gridlerde satırlar bir açık bir koyu görünsün mü?</summary>
        public bool Zebra { get => canvas.Options.Zebra; set => canvas.Options.Zebra = value; }

        /// <summary>Grid yazısının büyüklüğü; <see cref="DiagramOptions.TextScales"/> içinden.</summary>
        public double TextScale { get => canvas.Options.TextScale; set => canvas.Options.TextScale = value; }

        public event EventHandler OptionsChanged
        {
            add => canvas.Options.Changed += value;
            remove => canvas.Options.Changed -= value;
        }

        public void ClearDiagram()
        {
            if (!canvas.IsEmpty && !ConfirmClear()) return;
            canvas.Clear();
            SetFile(null);
            FocusDefault();     // odaktaki tablo gitti; kısayollar çalışmaya devam etsin
        }

        /// <summary>Kaybolacak her şeyi tek soruda söyler.</summary>
        private bool ConfirmClear()
        {
            List<string> changed = canvas.FinishEditing();
            string question = "Clear the diagram? " + (canvas.TableCount == 1 ? "Its table" : "Its " + canvas.TableCount + " tables") + " will be removed from the view, not from the database.";
            if (changed.Count > 0)
                question += "\r\n\r\nChanges not saved to the database will be lost in:\r\n" + string.Join("\r\n", changed);
            if (HasFileChanges)
                question += "\r\n\r\nThe latest changes to the diagram are not saved in " + Path.GetFileName(fileName) + ".";

            bool losing = changed.Count > 0 || HasFileChanges;
            return MessageBox.Show(this, question, "Clear diagram", MessageBoxButtons.YesNo,
                losing ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void FocusDefault()
        {
            if (split.Panel1Collapsed) canvas.Focus();
            else picker.FocusSearch();
        }

        /// <summary>Araç çubuğunun en sağındaki sürüm düğmesi; tıklanınca projenin sayfasını tarayıcıda açar.</summary>
        public void SetProductLink(string text, string toolTip, string url)
        {
            bar.Product.Text = text;
            bar.Product.ToolTipText = toolTip;
            bar.Product.Visible = true;
            bar.Product.Click += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException) { ShowStatus(ex.Message + "  " + url, true); }
            };
        }

        /// <summary>
        /// Tablo başlıklarının ve soldaki listenin sağ tık menüsüne, işi barındıran uygulamanın yaptığı bir komut ekler.
        /// </summary>
        public void AddTableCommand(string text, Action<TableName> run) =>
            tableCommands.Add(new KeyValuePair<string, Action<TableName>>(text, run));

        private void ShowTableMenu(TableName table, Control source, Point location)
        {
            if (tableCommands.Count == 0) return;

            var menu = new ContextMenuStrip();
            foreach (KeyValuePair<string, Action<TableName>> command in tableCommands)
                // Komut başka bir pencereye geçebilir ya da soru sorabilir; önce menü kapansın.
                menu.Items.Add(command.Key, null, (s, e) => BeginInvoke(new Action(() => command.Value(table))));
            TableContainer.ShowAndDispose(menu, source, location);
        }

        /// <summary>Diyagramın şu anki halini verilen dosyanın içeriği sayar; null: henüz dosyası yok.</summary>
        private void SetFile(string file)
        {
            fileName = file;
            savedContent = file == null ? null : canvas.Save().ToString();
            changeTimer.Enabled = file != null;
            ShowFileName();
        }

        private bool HasFileChanges => fileName != null && canvas.Save().ToString() != savedContent;

        private void ShowFileName() => bar.ShowFile(fileName, HasFileChanges);

        /// <summary>Kaydedilmemiş veri ya da kayıtlı diyagramda değişiklik varsa sorar. false: kullanıcı vazgeçti.</summary>
        public bool ConfirmLosingChanges()
        {
            if (!canvas.ConfirmLosingEdits()) return false;
            if (!HasFileChanges) return true;

            switch (MessageBox.Show(this, "Save the changes to " + Path.GetFileName(fileName) + "?", "Diagram",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question))
            {
                case DialogResult.Yes: return SaveDiagram(false);
                case DialogResult.No: return true;
                default: return false;
            }
        }

        private bool SaveDiagram(bool askName)
        {
            if (canvas.IsEmpty) { ShowStatus("The diagram is empty.", true); return false; }

            string target = fileName;
            if (askName || target == null)
            {
                using (var dialog = new SaveFileDialog { Filter = FileFilter, DefaultExt = "tsqldiagram", FileName = Path.GetFileName(fileName ?? "") })
                {
                    if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return false;
                    target = dialog.FileName;
                }
            }

            try
            {
                canvas.Save().Save(target);
                SetFile(target);
                ShowStatus("Saved: " + target, false);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                ShowStatus(ex.Message, true);
                return false;
            }
        }

        private async Task OpenDiagramAsync()
        {
            if (opening || !ConfirmLosingChanges()) return;

            using (var dialog = new OpenFileDialog { Filter = FileFilter })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;

                opening = true;
                try
                {
                    var skipped = await canvas.OpenAsync(XDocument.Load(dialog.FileName));
                    if (IsDisposed) return;
                    SetFile(dialog.FileName);
                    if (skipped.Count == 0) ShowStatus("Opened: " + fileName, false);
                    else ShowStatus("Opened, but not found in this database: " + string.Join(", ", skipped), true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException ||
                                           ex is FormatException || ex is InvalidOperationException || ex is DbException)
                {
                    if (!IsDisposed) ShowStatus(ex.Message, true);
                }
                finally { opening = false; }
            }
        }

        /// <summary>Sorguda yazan adın bu veritabanındaki tablosu. Şema yazılmadıysa dbo önceliklidir.</summary>
        private TableName Resolve(QuerySource source)
        {
            if (source.IsDerived || (source.Database != null && !string.Equals(source.Database, databaseName, StringComparison.OrdinalIgnoreCase))) return null;

            return picker.Tables.Select(t => t.Name)
                .Where(t => string.Equals(t.Name, source.Name, StringComparison.OrdinalIgnoreCase) &&
                    (source.Schema == null || string.Equals(t.Schema, source.Schema, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(t => t.Name == source.Name ? 0 : 1).ThenBy(t => t.Schema == "dbo" ? 0 : 1).FirstOrDefault();
        }

        private async Task PasteSqlAsync()
        {
            if (databaseName == null) return;
            canvas.StopPicking();

            using (var dialog = new PasteSqlForm(Resolve))
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;

                ShowStatus("Adding the tables of the query…", false);
                try
                {
                    string summary = await canvas.AddQueryAsync(dialog.Query, Resolve);
                    if (!IsDisposed) ShowStatus(summary ?? "", false);
                }
                catch (Exception ex) when (ex is DbException || ex is InvalidOperationException)
                {
                    if (!IsDisposed) ShowStatus(ex.Message, true);
                }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && canvas.IsPicking) { canvas.StopPicking(); return true; }
            if (keyData == (Keys.Control | Keys.S)) { SaveDiagram(false); return true; }
            if (keyData == (Keys.Control | Keys.O)) { _ = OpenDiagramAsync(); return true; }
            if (keyData == (Keys.Control | Keys.F)) { ShowTableList(true); return true; }
            if (keyData == (Keys.Control | Keys.T)) { ShowTableList(split.Panel1Collapsed); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) changeTimer.Dispose();
            base.Dispose(disposing);
        }

        private void ShowStatus(string text, bool error)
        {
            status.Text = " " + text;
            status.ForeColor = error ? Ui.Error : SystemColors.ControlText;
        }
    }
}

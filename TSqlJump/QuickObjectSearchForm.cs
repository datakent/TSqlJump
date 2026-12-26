using Microsoft.VisualStudio.PlatformUI;
using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TSqlJump
{
    public enum QuickObjectSearchAction
    {
        GoToObject,
        Locate,
        SelectTable
    }

    public sealed class QuickObjectSearchForm : Form
    {
        private readonly IDbConnection templateConnection;
        private readonly string database;

        private TextBox txtSearch;
        //private Label lblHint;
        private RadioButton chkAll;
        private RadioButton chkTB;
        private RadioButton chkSP;
        private RadioButton chkFN;
        private RadioButton chkVW;

        private ListView lstResults;
        private Button btnGoToObject;
        private Button btnLocate;
        private Button btnSelectTable;
        private Button btnCancel;

        private readonly Timer debounceTimer;
        private int searchGeneration;       


        private static readonly string[] AllTypes =
            { "U", "V", "P", "FN", "TF", "IF", "TR", "TA" };

        public SqlObjectReference SelectedReference { get; private set; }
        public string SelectedObjectType { get; private set; }
        public QuickObjectSearchAction SelectedAction { get; private set; }

        public QuickObjectSearchForm(IDbConnection connection, string DatabaseName)
        {
            templateConnection = connection;

            database = string.IsNullOrEmpty(DatabaseName)
                ? connection.Database
                : DatabaseName;

            debounceTimer = new Timer { Interval = 300 };
            debounceTimer.Tick += (s, e) => { debounceTimer.Stop(); PerformSearch(); };

            InitializeForm();
        }

        private void InitializeForm()
        {
            Text = "Quick Object Search - " + database;
            StartPosition = FormStartPosition.CenterScreen;
            Width = 720;
            Height = 560;
            MinimizeBox = false;
            MaximizeBox = false;
            MinimumSize = new Size(720, 400);
            KeyPreview = true;
            ShowIcon = false;

            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 60,
                Padding = new Padding(2),
                Font = new Font("Segoe UI", 13F)
            };

            txtSearch = new TextBox
            {
                Height = 38,
                Width = 300,
                Font = new Font("Segoe UI", 13F),
                Location = new Point(12, 12)
            };
            txtSearch.TextChanged += TxtSearch_TextChanged;
            txtSearch.KeyDown += TxtSearch_KeyDown;


            chkAll = new RadioButton
            {
                Text = "&All",
                Location = new Point(333, 13),
                Checked = true,
                Width = 61,
                Height = 34
            };
            chkTB = new RadioButton
            {
                Text = "&TB",
                Location = new Point(398, 13),
                Width = 61,
                Height = 34
            };
            chkSP = new RadioButton
            {
                Text = "&SP",
                Location = new Point(464, 13),
                Width = 61,
                Height = 34
            };
            chkFN = new RadioButton
            {
                Text = "&FN",
                Location = new Point(529, 13),
                Width = 61,
                Height = 34
            };
            chkVW = new RadioButton
            {
                Text = "&VW",
                Location = new Point(597, 13),
                Width = 70,
                Height = 34
            };
            chkAll.CheckedChanged += Filter_CheckedChanged;
            chkTB.CheckedChanged += Filter_CheckedChanged;
            chkSP.CheckedChanged += Filter_CheckedChanged;
            chkFN.CheckedChanged += Filter_CheckedChanged;
            chkVW.CheckedChanged += Filter_CheckedChanged;


            lstResults = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                Font = new Font("Segoe UI", 12F),
                OwnerDraw = true
            };
            

            lstResults.Columns.Add("Object Name", 440);
            lstResults.Columns.Add("Object Type", 190);
            lstResults.DoubleClick += (s, e) => TryAccept(QuickObjectSearchAction.GoToObject);
            lstResults.KeyDown += LstResults_KeyDown;

            lstResults.DrawColumnHeader += lstResults_DrawColumnHeader;
            lstResults.DrawItem += lstResults_DrawItem;
            lstResults.DrawSubItem += lstResults_DrawSubItem;

            var buttonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 60,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8),
                Font = new Font("Segoe UI", 13F)
            };

            btnGoToObject = new Button { Text = "Design / Modify (F8)", Width = 230, Height = 40, Top = 1 };
            btnGoToObject.Click += (s, e) => TryAccept(QuickObjectSearchAction.GoToObject);

            btnLocate = new Button { Text = "Locate in Object Explorer (F9)", Width = 320, Height = 40, Top = 1 };
            btnLocate.Click += (s, e) => TryAccept(QuickObjectSearchAction.Locate);

            btnCancel = new Button { Text = "Cancel", Width = 90, Height = 40, Top = 1 };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            btnSelectTable = new Button { Text = "S*F (F5)", Width = 100, Height = 40, Top = 1, Visible = false };
            btnSelectTable.Click += (s, e) => TrySelectTable();

            buttonPanel.Controls.Add(btnCancel);
            buttonPanel.Controls.Add(btnSelectTable);
            buttonPanel.Controls.Add(btnLocate);
            buttonPanel.Controls.Add(btnGoToObject);

            topPanel.Controls.Add(txtSearch);
            topPanel.Controls.Add(chkAll);
            topPanel.Controls.Add(chkTB);
            topPanel.Controls.Add(chkSP);
            topPanel.Controls.Add(chkFN);
            topPanel.Controls.Add(chkVW);
            //topPanel.Controls.Add(lblHint);


            Controls.Add(topPanel);
            Controls.Add(lstResults);
            Controls.Add(buttonPanel);

            lstResults.BringToFront();

            KeyDown += QuickObjectSearchForm_KeyDown;
            Shown += (s, e) => txtSearch.Focus();
        }


        

        // Sütun Başlıklarını Kalın Çizen Kısım
        private void lstResults_DrawColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            // Varsayılan arka planı çiz
            e.DrawBackground();

            // Kalın yazı tipi (Bold) oluşturuyoruz
            using (Font headerFont = new Font(e.Font, FontStyle.Bold))
            {
                // Metnin hizalamasını sütun ayarlarına göre belirle
                TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
                if (e.Header.TextAlign == HorizontalAlignment.Center) flags = TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter;
                if (e.Header.TextAlign == HorizontalAlignment.Right) flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Right;

                // Metni kalın olarak yazdır
                TextRenderer.DrawText(e.Graphics, e.Header.Text, headerFont, e.Bounds, Color.Black, flags);
            }
        }

        // Satır öğelerinin varsayılan şekilde çizilmesini sağlayan kısım
        private void lstResults_DrawItem(object sender, DrawListViewItemEventArgs e)
        {
            e.DrawDefault = true; // İçerik satırları normal standartta çizilsin
        }

        // Alt öğelerin varsayılan şekilde çizilmesini sağlayan kısım
        private void lstResults_DrawSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            e.DrawDefault = true; // Alt öğeler normal standartta çizilsin
        }



        private string[] GetSelectedTypeCodes()
        {
            if (chkTB.Checked) return new[] { "U" };
            if (chkSP.Checked) return new[] { "P" };
            if (chkFN.Checked) return new[] { "FN", "TF", "IF" };
            if (chkVW.Checked) return new[] { "V" };

            return AllTypes;   // "All" (triggers included)
        }

        private void Filter_CheckedChanged(object sender, EventArgs e)
        {
            // Switching radios fires the event twice: once for the one being
            // unchecked, once for the new one. Only react to the newly checked one.
            if (sender is RadioButton rb && !rb.Checked)
                return;

            txtSearch.Focus();
            debounceTimer.Stop();

            if (txtSearch.Text.Trim().Length == 0)
                ClearResults();
            else
                PerformSearch();      // no debounce, a click should refresh immediately
        }

        private void TxtSearch_TextChanged(object sender, EventArgs e)
        {
            debounceTimer.Stop();

            if (txtSearch.Text.Trim().Length == 0)
            {
                ClearResults();
                return;
            }

            debounceTimer.Start();
        }

        private void PerformSearch()
        {
            string term = txtSearch.Text.Trim();

            if (term.Length == 0)
            {
                ClearResults();
                return;
            }

            // Read the radios here on the UI thread, not inside Task.Run.
            string[] typeCodes = GetSelectedTypeCodes();

            int generation = ++searchGeneration;

            Task.Run(() => QueryObjects(templateConnection, database, term, typeCodes))
                .ContinueWith(t =>
                {
                    if (generation != searchGeneration)
                        return;

                    if (t.IsFaulted || IsDisposed)
                        return;

                    BeginInvoke(new Action(() => PopulateResults(t.Result)));
                });
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                HandleEscape();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.Modifiers == Keys.Control && e.KeyCode == Keys.Return)
            {
                TryAccept(QuickObjectSearchAction.GoToObject);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Return)
            {
                TryAccept(QuickObjectSearchAction.Locate);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }

            if (e.KeyCode == Keys.Down)
            {
                MoveSelection(1);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (e.KeyCode == Keys.Up)
            {
                MoveSelection(-1);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
        }

        private void MoveSelection(int direction)
        {
            if (lstResults.Items.Count == 0)
                return;

            int currentIndex = lstResults.SelectedIndices.Count > 0
                ? lstResults.SelectedIndices[0]
                : -1;

            int newIndex = currentIndex + direction;

            if (newIndex < 0)
                newIndex = 0;

            if (newIndex >= lstResults.Items.Count)
                newIndex = lstResults.Items.Count - 1;

            foreach (ListViewItem item in lstResults.SelectedItems)
                item.Selected = false;

            lstResults.Items[newIndex].Selected = true;
            lstResults.Items[newIndex].EnsureVisible();
        }

        private void QuickObjectSearchForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5)
            {
                TrySelectTable();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.F8)
            {
                TryAccept(QuickObjectSearchAction.GoToObject);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.F9)
            {
                TryAccept(QuickObjectSearchAction.Locate);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.F12)
            {
                DialogResult = DialogResult.Cancel; 
                Close();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        private void LstResults_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                HandleEscape();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        private void HandleEscape()
        {
            if (txtSearch.Text.Length > 0)
            {
                txtSearch.Clear();
                txtSearch.Focus();
                return;
            }

            DialogResult = DialogResult.Cancel;
            Close();
        }

        

        private void ClearResults()
        {
            searchGeneration++;          // discard any search still in flight
            lstResults.Items.Clear();
        }

        private void PopulateResults(List<QuickSearchResult> results)
        {
            lstResults.BeginUpdate();
            try
            {
                lstResults.Items.Clear();

                foreach (var r in results)
                {
                    var item = new ListViewItem($"{r.Schema}.{r.ObjectName}");
                    item.SubItems.Add(DisplayType(r.TypeCode));
                    item.Tag = r;
                    lstResults.Items.Add(item);
                }

                if (lstResults.Items.Count > 0)
                    lstResults.Items[0].Selected = true;
            }
            finally
            {
                lstResults.EndUpdate();
            }
        }

        /// <summary>
        /// Select Table is only valid for user tables (type "U").
        /// For any other object type the user gets a message instead.
        /// </summary>
        private void TrySelectTable()
        {
            if (lstResults.SelectedItems.Count == 0)
                return;

            if (!(lstResults.SelectedItems[0].Tag is QuickSearchResult match))
                return;

            if (match.TypeCode != "U")
            {
                MessageBox.Show(
                    this,
                    $"'{match.ObjectName}' is a {DisplayType(match.TypeCode)}, not a table.",
                    "Quick Object Search",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);

                return;
            }

            TryAccept(QuickObjectSearchAction.SelectTable);
        }

        private void TryAccept(QuickObjectSearchAction action)
        {
            if (lstResults.SelectedItems.Count == 0)
                return;

            if (!(lstResults.SelectedItems[0].Tag is QuickSearchResult match))
                return;

            string mappedType = MapObjectType(match.TypeCode);

            if (mappedType == null)
                return;

            SelectedReference = new SqlObjectReference
            {
                Database = database,
                Schema = match.Schema,
                ObjectName = match.ObjectName
            };

            SelectedObjectType = mappedType;
            SelectedAction = action;

            DialogResult = DialogResult.OK;
            Close();
        }

        private static List<QuickSearchResult> QueryObjects(
            IDbConnection template, string database, string term, string[] typeCodes)
        {
            var results = new List<QuickSearchResult>();

            if (!(template is ICloneable cloneable))
                return results;

            // Values come only from the constant tables above, never from user input.
            string typeList = "'" + string.Join("','", typeCodes ?? AllTypes) + "'";

            using (var connection = (IDbConnection)cloneable.Clone())
            {
                connection.Open();

                if (!string.IsNullOrEmpty(database))
                    connection.ChangeDatabase(database);

                using (IDbCommand cmd = connection.CreateCommand())
                {
                    cmd.CommandText = $@"
                        SELECT TOP (100) s.name, o.name, o.type
                        FROM sys.objects o
                        JOIN sys.schemas s ON s.schema_id = o.schema_id
                        WHERE o.type IN ({typeList})
                          AND o.name LIKE @pattern
                        ORDER BY o.name";

                    IDbDataParameter param = cmd.CreateParameter();
                    param.ParameterName = "@pattern";
                    param.Value = "%" + EscapeLike(term) + "%";
                    cmd.Parameters.Add(param);

                    using (IDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            results.Add(new QuickSearchResult
                            {
                                Schema = reader.GetString(0),
                                ObjectName = reader.GetString(1),
                                TypeCode = reader.GetString(2).Trim()
                            });
                        }
                    }
                }
            }

            return results;
        }

        private static string EscapeLike(string value)
        {
            return value.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
        }

        private static string MapObjectType(string typeCode)
        {
            switch (typeCode)
            {
                case "U": return "USER_TABLE";
                case "V": return "VIEW";
                case "P": return "SQL_STORED_PROCEDURE";
                case "FN": return "SQL_SCALAR_FUNCTION";
                case "TF": return "SQL_TABLE_VALUED_FUNCTION";
                case "IF": return "SQL_INLINE_TABLE_VALUED_FUNCTION";
                case "TR": return "SQL_TRIGGER";
                case "TA": return "CLR_TRIGGER";
                default: return null;
            }
        }

        private static string DisplayType(string typeCode)
        {
            switch (typeCode)
            {
                case "U": return "Table";
                case "V": return "View";
                case "P": return "Stored Procedure";
                case "FN":
                case "TF":
                case "IF": return "Function";
                case "TR":
                case "TA": return "Trigger";
                default: return typeCode;
            }
        }
    }

    internal sealed class QuickSearchResult
    {
        public string Schema { get; set; }
        public string ObjectName { get; set; }
        public string TypeCode { get; set; }
    }
}

using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TSqlJump.Diagram;

namespace TSqlJump
{
    /// <summary>
    /// Diyagramı sorgu sekmelerinin yanında bir belge sekmesi olarak gösterir.
    /// Her açılış yeni bir sekmedir; SSMS yeniden başladığında geri gelmez.
    /// </summary>
    [Guid("5f0a7c52-6a0e-4c0b-9d53-2b1c8a4e7d16")]
    public sealed class DataDiagramWindow : ToolWindowPane
    {
        private static readonly List<DataDiagramWindow> openWindows = new List<DataDiagramWindow>();

        private readonly DiagramView view = new DiagramView();
        private Func<DbConnection>? connectionFactory;
        private string database = "";
        private bool closeConfirmed;

        public DataDiagramWindow() : base(null)
        {
            Caption = "Data Diagram";
            // Yalnızca DLL değiştirilerek de güncellenebildiği için sürüm DLL'in kendisinden okunur.
            string version = FileVersionInfo.GetVersionInfo(typeof(DataDiagramWindow).Assembly.Location).FileVersion;
            view.SetProductLink("v" + version, "TSqlJump " + version + ": open the project page", "https://github.com/datakent/TSqlJump");
            view.AddTableCommand("Locate in Object Explorer", table => RunOnTable(table, SqlObjectNavigator.Locate));
            view.AddTableCommand("Design", table => RunOnTable(table, SqlObjectNavigator.Design));
            DiagramSettings.Attach(view, Path.Combine(CodeTemplatePaths.RootDirectory, "DataDiagram.xml"));
        }

        public override IWin32Window Window => view;

        /// <summary>Yeni bir diyagram sekmesi açar ve verilen bağlantının veritabanını yükler.</summary>
        internal static async System.Threading.Tasks.Task OpenAsync(
            AsyncPackage package,
            Func<DbConnection> connectionFactory,
            string database)
        {
            await package.JoinableTaskFactory.SwitchToMainThreadAsync();

            int id = 0;
            while (package.FindToolWindow(typeof(DataDiagramWindow), id, false) != null)
                id++;

            var window = package.FindToolWindow(typeof(DataDiagramWindow), id, true) as DataDiagramWindow;

            if (!(window?.Frame is IVsWindowFrame frame))
                throw new InvalidOperationException("The diagram window could not be created.");

            window.Caption = "Data Diagram - " + database;
            window.connectionFactory = connectionFactory;
            window.database = database;
            ErrorHandler.ThrowOnFailure(frame.Show());

            try
            {
                await window.view.ConnectAsync(connectionFactory);
            }
            catch
            {
                // Tabloları okunamayan boş bir sekme bırakma; hatayı çağıran gösterir.
                await package.JoinableTaskFactory.SwitchToMainThreadAsync();
                frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
                throw;
            }
        }

        /// <summary>Komutu, sorgu penceresinin değil diyagramın kendi bağlantısı ve veritabanıyla çalıştırır.</summary>
        private void RunOnTable(TableName table, Action<string, SqlObjectReference, IDbConnection> command)
        {
            if (connectionFactory == null)
                return;

            try
            {
                Cursor.Current = Cursors.WaitCursor;

                using (DbConnection connection = connectionFactory())
                {
                    var reference = new SqlObjectReference { Database = database, Schema = table.Schema, ObjectName = table.Name };
                    command("USER_TABLE", reference, connection);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "TSqlJump", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }
        }

        /// <summary>SSMS kapanırken kaydedilmemiş değişikliği olan sekmeleri sorar. false: kullanıcı vazgeçti.</summary>
        internal static bool ConfirmCloseAll()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            foreach (DataDiagramWindow window in openWindows.ToArray())
            {
                if (window.ConfirmClose())
                    continue;

                foreach (DataDiagramWindow other in openWindows)
                    other.closeConfirmed = false;

                return false;
            }

            return true;
        }

        private bool ConfirmClose()
        {
            if (!closeConfirmed)
                closeConfirmed = view.IsDisposed || view.ConfirmLosingChanges();

            return closeConfirmed;
        }

        public override void OnToolWindowCreated()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            base.OnToolWindowCreated();
            openWindows.Add(this);
            var frame = Frame as IVsWindowFrame;

            // SSMS, sekmenin içindeki kaydırma çubuklarını kendi çizdikleriyle değiştirir. Sonradan eklenen
            // gridlerde bu çubuk boyut değişene kadar güncellenmeyebiliyor; gridler Windows'un çubuğunu kullansın.
            frame?.SetProperty((int)__VSFPROPID5.VSFPROPID_NativeScrollbarThemeMode, (int)__VSNativeScrollbarThemeMode.NSTM_None);

            // Sekme kapanırken haber almanın yolu; UnknownWrapper olmadan SSMS nesneyi kabul etmiyor.
            frame?.SetProperty(
                (int)__VSFPROPID.VSFPROPID_ViewHelper,
                new UnknownWrapper(new CloseListener(this)));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                openWindows.Remove(this);

            base.Dispose(disposing);
        }

        #region Klavye

        // SSMS kısayolları (F5: Execute, Delete, Esc, Ctrl+C...) tuşu önce kendisi alır.
        // Diyagram içindeki düzenleme bozulmasın diye bu tuşlar doğrudan kontrole verilir.
        protected override bool PreProcessMessage(ref Message m)
        {
            if (base.PreProcessMessage(ref m))
                return true;

            if (m.Msg != WM_KEYDOWN || !BelongsToDiagram((Keys)(int)(long)m.WParam, Control.ModifierKeys))
                return false;

            var message = new NativeMessage { Window = m.HWnd, Id = (uint)m.Msg, WParam = m.WParam, LParam = m.LParam };
            TranslateMessage(ref message);
            DispatchMessage(ref message);
            return true;
        }

        private static bool BelongsToDiagram(Keys key, Keys modifiers)
        {
            if ((modifiers & Keys.Alt) != 0)
                return false;

            bool control = (modifiers & Keys.Control) != 0;

            switch (key)
            {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                case Keys.PageUp:
                case Keys.PageDown:
                case Keys.Insert:
                case Keys.Delete:
                case Keys.Back:
                case Keys.Space:
                case Keys.Enter:
                    return true;

                case Keys.Tab:
                case Keys.Escape:
                case Keys.F2:
                case Keys.F5:
                    return !control;

                case Keys.A:
                case Keys.C:
                case Keys.V:
                case Keys.X:
                case Keys.Z:
                case Keys.D0:
                case Keys.NumPad0:
                    return control;

                default:
                    return false;
            }
        }

        private const int WM_KEYDOWN = 0x0100;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMessage
        {
            public IntPtr Window;
            public uint Id;
            public IntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref NativeMessage message);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DispatchMessage(ref NativeMessage message);

        #endregion

        /// <summary>Sekme kapatılırken kaydedilmemiş değişiklikleri sorar, vazgeçilirse kapanmayı durdurur.</summary>
        [ComVisible(true)]
        public sealed class CloseListener : IVsWindowFrameNotify, IVsWindowFrameNotify2
        {
            private readonly DataDiagramWindow window;

            internal CloseListener(DataDiagramWindow window)
            {
                this.window = window;
            }

            public int OnClose(ref uint pgrfSaveOptions)
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                bool ask = pgrfSaveOptions != (uint)__FRAMECLOSE.FRAMECLOSE_NoSave;
                return !ask || window.ConfirmClose() ? VSConstants.S_OK : VSConstants.E_ABORT;
            }

            public int OnShow(int fShow) => VSConstants.S_OK;
            public int OnMove() => VSConstants.S_OK;
            public int OnSize() => VSConstants.S_OK;
            public int OnDockableChange(int fDockable) => VSConstants.S_OK;
        }
    }
}

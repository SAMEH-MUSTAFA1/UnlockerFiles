using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace WinFormsFileLockFinder
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            // ---- Helper mode: invoked from Windows Explorer context menu ----
            if (args != null && args.Length >= 2 &&
                args[0].StartsWith("/action:", StringComparison.OrdinalIgnoreCase))
            {
                string action = args[0].Substring("/action:".Length).ToLowerInvariant();
                string targetPath = args[1].Trim('"');
                RunHelperAction(action, targetPath);
                return;
            }

            // ---- Normal GUI mode ----
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
        }

        private static void RunHelperAction(string action, string path)
        {
            if (string.IsNullOrWhiteSpace(path) ||
                (!File.Exists(path) && !Directory.Exists(path)))
            {
                MessageBox.Show("Invalid path:\r\n" + path, "Unlocker Files",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                switch (action)
                {
                    case "info":      ShowLockInfoDialog(path); break;
                    case "copyexe":   CopyExecutablePath(path); break;
                    case "terminate": TerminateLockingProcesses(path); break;
                    default:
                        MessageBox.Show("Unknown action: " + action, "Unlocker Files",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        break;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error: " + ex.Message, "Unlocker Files",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void ShowLockInfoDialog(string path)
        {
            List<Process> processes = LockFinder.GetLockingProcesses(path);

            var sb = new StringBuilder();
            sb.AppendLine("Target:");
            sb.AppendLine(path);
            sb.AppendLine();
            sb.AppendLine(string.Format("Locking processes: {0}", processes.Count));
            sb.AppendLine(new string('-', 50));

            if (processes.Count == 0)
            {
                sb.AppendLine("None - Restart Manager reported no locks.");
            }
            else
            {
                foreach (Process p in processes)
                {
                    sb.AppendLine(string.Format("* {0} (PID {1})",
                        LockFinder.SafeGet(delegate { return p.ProcessName; }),
                        LockFinder.SafeGet(delegate { return p.Id.ToString(); })));
                    sb.AppendLine(string.Format("    Exe     : {0}", LockFinder.TryGetMainModulePath(p)));
                    sb.AppendLine(string.Format("    Started : {0}",
                        LockFinder.SafeGet(delegate { return p.StartTime.ToString(); })));
                    sb.AppendLine();
                }
            }

            MessageBox.Show(sb.ToString(), "Process Info",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static void CopyExecutablePath(string path)
        {
            List<Process> processes = LockFinder.GetLockingProcesses(path);
            var sb = new StringBuilder();

            if (processes.Count == 0)
            {
                sb.Append(path);
            }
            else
            {
                foreach (Process p in processes)
                {
                    string exe = LockFinder.TryGetMainModulePath(p);
                    if (!string.IsNullOrEmpty(exe) && exe != "N/A" &&
                        !exe.StartsWith("Access denied", StringComparison.OrdinalIgnoreCase))
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(exe);
                    }
                }
                if (sb.Length == 0) sb.Append(path);
            }

            try { Clipboard.SetText(sb.ToString()); }
            catch (Exception ex)
            {
                MessageBox.Show("Could not copy to clipboard: " + ex.Message,
                    "Unlocker Files", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void TerminateLockingProcesses(string path)
        {
            List<Process> processes = LockFinder.GetLockingProcesses(path);
            if (processes.Count == 0)
            {
                MessageBox.Show("No locking processes found for:\r\n" + path,
                    "Unlocker Files", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine("Terminate the following locking process(es)?");
            sb.AppendLine("Unsaved work in these apps may be lost.");
            sb.AppendLine();
            foreach (Process p in processes)
            {
                sb.AppendLine(string.Format("  * {0} (PID {1})",
                    LockFinder.SafeGet(delegate { return p.ProcessName; }),
                    LockFinder.SafeGet(delegate { return p.Id.ToString(); })));
            }

            if (MessageBox.Show(sb.ToString(), "Confirm Terminate",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            var failed = new StringBuilder();
            int killed = 0;

            foreach (Process p in processes)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                        killed++;
                    }
                }
                catch (Exception ex)
                {
                    failed.AppendLine(string.Format("  * PID {0}: {1}",
                        LockFinder.SafeGet(delegate { return p.Id.ToString(); }), ex.Message));
                }
            }

            if (failed.Length > 0)
                MessageBox.Show(string.Format("Terminated {0} process(es).\r\n\r\nFailed:\r\n{1}", killed, failed),
                    "Unlocker Files", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else
                MessageBox.Show(string.Format("Terminated {0} process(es).", killed),
                    "Unlocker Files", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    /// <summary>Shared Restart Manager logic used by GUI and helper mode.</summary>
    internal static class LockFinder
    {
        private const int RmRebootReasonNone = 0;
        private const int CchRmMaxAppName = 255;
        private const int CchRmMaxSvcName = 63;
        private const int ErrorMoreData = 234;

        [StructLayout(LayoutKind.Sequential)]
        private struct RM_UNIQUE_PROCESS
        {
            public int dwProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        private enum RM_APP_TYPE
        {
            RmUnknownApp = 0, RmMainWindow = 1, RmOtherWindow = 2,
            RmService = 3, RmExplorer = 4, RmConsole = 5, RmCritical = 1000
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxAppName + 1)]
            public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxSvcName + 1)]
            public string strServiceShortName;
            public RM_APP_TYPE ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint pSessionHandle);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(
            uint pSessionHandle, uint nFiles, string[] rgsFilenames,
            uint nApplications, [In] RM_UNIQUE_PROCESS[] rgApplications,
            uint nServices, string[] rgsServiceNames);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmGetList(
            uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
            [In, Out] RM_PROCESS_INFO[] rgAffectedApps, ref uint lpdwRebootReasons);

        public static List<Process> GetLockingProcesses(string path)
        {
            var results = new List<Process>();
            var seenPids = new HashSet<int>();

            string[] resources;
            try
            {
                resources = Directory.Exists(path)
                    ? Directory.GetFiles(path, "*", SearchOption.AllDirectories)
                    : new[] { path };
            }
            catch
            {
                resources = Directory.Exists(path)
                    ? Directory.GetFiles(path, "*", SearchOption.TopDirectoryOnly)
                    : new[] { path };
            }

            if (resources.Length == 0) return results;

            uint handle;
            string sessionKey = Guid.NewGuid().ToString();
            if (RmStartSession(out handle, 0, sessionKey) != 0) return results;

            try
            {
                const int batchSize = 256;
                for (int i = 0; i < resources.Length; i += batchSize)
                {
                    int count = Math.Min(batchSize, resources.Length - i);
                    var batch = new string[count];
                    Array.Copy(resources, i, batch, 0, count);

                    if (RmRegisterResources(handle, (uint)batch.Length, batch, 0, null, 0, null) != 0)
                        continue;

                    uint pnProcInfoNeeded = 0;
                    uint pnProcInfo = 0;
                    uint rebootReasons = RmRebootReasonNone;

                    int status = RmGetList(handle, out pnProcInfoNeeded, ref pnProcInfo, null, ref rebootReasons);
                    if (status == ErrorMoreData && pnProcInfoNeeded > 0)
                    {
                        var procInfo = new RM_PROCESS_INFO[pnProcInfoNeeded];
                        pnProcInfo = pnProcInfoNeeded;

                        status = RmGetList(handle, out pnProcInfoNeeded, ref pnProcInfo, procInfo, ref rebootReasons);
                        if (status == 0)
                        {
                            for (int j = 0; j < pnProcInfo; j++)
                            {
                                int pid = procInfo[j].Process.dwProcessId;
                                if (seenPids.Add(pid))
                                {
                                    try { results.Add(Process.GetProcessById(pid)); }
                                    catch (ArgumentException) { }
                                }
                            }
                        }
                    }
                }
            }
            finally { RmEndSession(handle); }

            return results;
        }

        public static string TryGetMainModulePath(Process process)
        {
            try { return process.MainModule != null ? process.MainModule.FileName : "N/A"; }
            catch { return "Access denied / 64-bit process"; }
        }

        public static string SafeGet(Func<string> getter)
        {
            try
            {
                string value = getter();
                return string.IsNullOrEmpty(value) ? "N/A" : value;
            }
            catch { return "Access denied / N/A"; }
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly TextBox _pathTextBox;
        private readonly Button _browseFileButton;
        private readonly Button _browseFolderButton;
        private readonly Button _scanButton;
        private readonly Button _terminateButton;
        private readonly Button _aboutButton;
        private readonly ListView _processListView;
        private readonly Label _statusLabel;
        private ToolStripStatusLabel _statusBarStatus;   // NEW

        private static Icon LoadIconFromBase64()
        {
            string b64 = @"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";
            byte[] bytes = Convert.FromBase64String(b64);

            using (var ms = new MemoryStream(bytes))
            {
                return new Icon(ms);
            }
        }
		

        public MainForm(string[] args)
        {
            Text = Application.ProductName + " - File & Folder Lock Finder";
            ClientSize = new Size(800, 520);
            MinimumSize = new Size(640, 420);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;

            // ---------- Root layout ----------
            var rootLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(10)
            };
            rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Row 0: Path box + File / Folder / Scan buttons
            var topRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 4,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 6)
            };
            topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _pathTextBox = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 6, 3) };

            _browseFileButton = new Button
            {
                Text = "Select File", AutoSize = true,
                Padding = new Padding(6, 2, 6, 2), Margin = new Padding(0, 2, 6, 2)
            };
            _browseFileButton.Click += BrowseFile_Click;

            _browseFolderButton = new Button
            {
                Text = "Select Folder", AutoSize = true,
                Padding = new Padding(6, 2, 6, 2), Margin = new Padding(0, 2, 6, 2)
            };
            _browseFolderButton.Click += BrowseFolder_Click;

            _scanButton = new Button
            {
                Text = "Scan Locks", AutoSize = true,
                Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 2, 0, 2)
            };
            _scanButton.Click += ScanButton_Click;

            topRow.Controls.Add(_pathTextBox, 0, 0);
            topRow.Controls.Add(_browseFileButton, 1, 0);
            topRow.Controls.Add(_browseFolderButton, 2, 0);
            topRow.Controls.Add(_scanButton, 3, 0);

            // Row 1: status label
            _statusLabel = new Label
            {
                Text = "Select a file or folder and click Scan Locks.",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6)
            };

            // Row 2: process list
            _processListView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
                Margin = new Padding(0, 0, 0, 8)
            };
            _processListView.Columns.Add("Process Name", 180);
            _processListView.Columns.Add("PID", 80);
            _processListView.Columns.Add("Executable Path", 480);
            _processListView.SelectedIndexChanged += ProcessListView_SelectedIndexChanged;

            _processListView.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right) return;
                ListViewItem clicked = _processListView.GetItemAt(e.X, e.Y);
                if (clicked != null) clicked.Selected = true;
                else _processListView.SelectedItems.Clear();
            };

            // Row 3: bottom action bar (Terminate + About)
            var bottomRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = new Padding(0)
            };

            _terminateButton = new Button
            {
                Text = "Terminate Selected Process",
                AutoSize = true,
                Padding = new Padding(10, 4, 10, 4),
                Enabled = false,
                Margin = new Padding(0)
            };
            _terminateButton.Click += TerminateButton_Click;

            _aboutButton = new Button
            {
                Text = "About",
                AutoSize = true,
                Padding = new Padding(10, 4, 10, 4),
                Margin = new Padding(0, 0, 8, 0)
            };
            _aboutButton.Click += delegate { ShowAboutDialog(); };

            bottomRow.Controls.Add(_terminateButton);  // rightmost in RightToLeft flow
            bottomRow.Controls.Add(_aboutButton);      // left of Terminate

            rootLayout.Controls.Add(topRow, 0, 0);
            rootLayout.Controls.Add(_statusLabel, 0, 1);
            rootLayout.Controls.Add(_processListView, 0, 2);
            rootLayout.Controls.Add(bottomRow, 0, 3);
			this.Icon = LoadIconFromBase64();
            // ---------- MenuStrip (Help → About) ----------
            var menuStrip = BuildMenuStrip();

            // ---------- StatusStrip (app info) ----------
            var statusStrip = BuildStatusStrip();

            // ---------- Attach everything to the form ----------
            MainMenuStrip = menuStrip;
            Controls.Add(rootLayout);   // Fill
            Controls.Add(statusStrip);  // Bottom
            Controls.Add(menuStrip);    // Top

            // ---------- In-app context menus ----------
            BuildPathContextMenu();
            BuildListContextMenu();

            // ---------- Pre-fill path from command-line arg (if any) ----------
            if (args != null && args.Length > 0)
            {
                string first = args[0].Trim('"');
                if (File.Exists(first) || Directory.Exists(first))
                {
                    _pathTextBox.Text = first;
                    SetStatus("Path pre-filled from command line. Click Scan Locks.");
                }
            }
        }

        // ------------------------------------------------------------------
        // MenuStrip + StatusStrip builders (NEW)
        // ------------------------------------------------------------------

        private MenuStrip BuildMenuStrip()
        {
            var menuStrip = new MenuStrip();

            var fileMenu = new ToolStripMenuItem("&File");
            var exitItem = new ToolStripMenuItem("E&xit", null, delegate { Close(); });
            fileMenu.DropDownItems.Add(exitItem);

            var helpMenu = new ToolStripMenuItem("&Help");
            var aboutItem = new ToolStripMenuItem("&About " + Application.ProductName + "...", null,
                delegate { ShowAboutDialog(); });
            helpMenu.DropDownItems.Add(aboutItem);

            menuStrip.Items.Add(fileMenu);
            menuStrip.Items.Add(helpMenu);
            return menuStrip;
        }

        private StatusStrip BuildStatusStrip()
        {
            var statusStrip = new StatusStrip();

            var appInfo = new ToolStripStatusLabel
            {
                Text = string.Format("{0}  v{1}  |  {2}",
                    Application.ProductName,
                    Application.ProductVersion,
                    Application.CompanyName),
                IsLink = true,
                ToolTipText = "Click to open About dialog"
            };
            appInfo.Click += delegate { ShowAboutDialog(); };

            var spring = new ToolStripStatusLabel { Spring = true };

            _statusBarStatus = new ToolStripStatusLabel { Text = "Ready" };

            statusStrip.Items.Add(appInfo);
            statusStrip.Items.Add(spring);
            statusStrip.Items.Add(_statusBarStatus);
            return statusStrip;
        }

        // ------------------------------------------------------------------
        // About dialog (NEW)
        // ------------------------------------------------------------------

        private void ShowAboutDialog()
        {
            string description = GetAssemblyDescription();
            string copyright = GetAssemblyCopyright();

            var sb = new StringBuilder();
            sb.AppendLine(Application.ProductName);
            sb.AppendLine("Version " + Application.ProductVersion);
            sb.AppendLine();
            if (!string.IsNullOrEmpty(description))
            {
                sb.AppendLine(description);
                sb.AppendLine();
            }
            sb.AppendLine("Company    : " + Application.CompanyName);
            if (!string.IsNullOrEmpty(copyright))
                sb.AppendLine("Copyright  : " + copyright);
            sb.AppendLine();
            sb.AppendLine("Features:");
            sb.AppendLine("  \u2022 Detect file & folder locks via Windows Restart Manager");
            sb.AppendLine("  \u2022 Show locking processes and their executable paths");
            sb.AppendLine("  \u2022 Terminate locking processes safely with confirmation");
            sb.AppendLine("  \u2022 Integrates with Windows Explorer context menu");
            sb.AppendLine("  \u2022 Context menus on path box and process list");
            sb.AppendLine();
            sb.AppendLine("Tip: Run as Administrator for full visibility into elevated processes.");

            MessageBox.Show(this, sb.ToString(),
                "About " + Application.ProductName,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static string GetAssemblyDescription()
        {
            try
            {
                var attr = Attribute.GetCustomAttribute(
                    Assembly.GetExecutingAssembly(),
                    typeof(AssemblyDescriptionAttribute)) as AssemblyDescriptionAttribute;
                return attr != null ? attr.Description : string.Empty;
            }
            catch { return string.Empty; }
        }

        private static string GetAssemblyCopyright()
        {
            try
            {
                var attr = Attribute.GetCustomAttribute(
                    Assembly.GetExecutingAssembly(),
                    typeof(AssemblyCopyrightAttribute)) as AssemblyCopyrightAttribute;
                return attr != null ? attr.Copyright : string.Empty;
            }
            catch { return string.Empty; }
        }

        // ------------------------------------------------------------------
        // Status helper — keeps _statusLabel and status strip in sync
        // ------------------------------------------------------------------

        private void SetStatus(string message)
        {
            if (_statusLabel != null) _statusLabel.Text = message;
            if (_statusBarStatus != null) _statusBarStatus.Text = message;
        }

        // ------------------------------------------------------------------
        // In-app context menus
        // ------------------------------------------------------------------

        private void BuildPathContextMenu()
        {
            var menu = new ContextMenuStrip();

            var cut = new ToolStripMenuItem("Cut", null, delegate { _pathTextBox.Cut(); });
            var copy = new ToolStripMenuItem("Copy", null, delegate { _pathTextBox.Copy(); });
            var paste = new ToolStripMenuItem("Paste", null, delegate { _pathTextBox.Paste(); });
            var copyPath = new ToolStripMenuItem("Copy Path", null, delegate
            {
                if (!string.IsNullOrEmpty(_pathTextBox.Text))
                {
                    try { Clipboard.SetText(_pathTextBox.Text); } catch { }
                }
            });
            var showInfo = new ToolStripMenuItem("Show Locking Apps Info...", null,
                delegate { ShowLockingAppsInfo(); });

            menu.Items.Add(cut);
            menu.Items.Add(copy);
            menu.Items.Add(paste);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(copyPath);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(showInfo);

            menu.Opening += delegate
            {
                bool hasText = !string.IsNullOrEmpty(_pathTextBox.Text);
                cut.Enabled = _pathTextBox.SelectionLength > 0;
                copy.Enabled = _pathTextBox.SelectionLength > 0;
                paste.Enabled = Clipboard.ContainsText();
                copyPath.Enabled = hasText;
                showInfo.Enabled = hasText;
            };

            _pathTextBox.ContextMenuStrip = menu;
        }

        private void BuildListContextMenu()
        {
            var menu = new ContextMenuStrip();

            var infoItem = new ToolStripMenuItem("Show Process Info...", null,
                delegate { ShowSelectedProcessInfo(); });
            var copyExeItem = new ToolStripMenuItem("Copy Executable Path", null,
                delegate { CopySelectedExecutablePath(); });
            var termItem = new ToolStripMenuItem("Terminate Process", null,
                delegate { TerminateButton_Click(null, EventArgs.Empty); });

            menu.Items.Add(infoItem);
            menu.Items.Add(copyExeItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(termItem);

            menu.Opening += delegate
            {
                bool has = _processListView.SelectedItems.Count > 0;
                infoItem.Enabled = has;
                copyExeItem.Enabled = has;
                termItem.Enabled = has;
            };

            _processListView.ContextMenuStrip = menu;
        }

        private void ShowSelectedProcessInfo()
        {
            if (_processListView.SelectedItems.Count == 0) return;
            var process = _processListView.SelectedItems[0].Tag as Process;
            if (process == null) return;
            ShowProcessInfo(process);
        }

        private void CopySelectedExecutablePath()
        {
            if (_processListView.SelectedItems.Count == 0) return;
            ListViewItem item = _processListView.SelectedItems[0];
            if (item.SubItems.Count < 3) return;

            string exePath = item.SubItems[2].Text;
            if (string.IsNullOrEmpty(exePath) || exePath == "N/A" ||
                exePath.StartsWith("Access denied", StringComparison.OrdinalIgnoreCase))
                return;

            try { Clipboard.SetText(exePath); } catch { }
        }

        private void ShowLockingAppsInfo()
        {
            string targetPath = _pathTextBox.Text.Trim().Trim('"');

            if (string.IsNullOrWhiteSpace(targetPath) ||
                (!File.Exists(targetPath) && !Directory.Exists(targetPath)))
            {
                MessageBox.Show(this, "Enter a valid existing file or folder path first.",
                    "Lock Info", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Cursor prevCursor = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                List<Process> processes = LockFinder.GetLockingProcesses(targetPath);

                var sb = new StringBuilder();
                sb.AppendLine("Target:");
                sb.AppendLine(targetPath);
                sb.AppendLine();
                sb.AppendLine(string.Format("Locking processes: {0}", processes.Count));
                sb.AppendLine(new string('-', 40));

                if (processes.Count == 0)
                {
                    sb.AppendLine("None - Restart Manager reported no locks.");
                }
                else
                {
                    foreach (Process p in processes)
                    {
                        sb.AppendLine(string.Format("* {0} (PID {1})",
                            LockFinder.SafeGet(delegate { return p.ProcessName; }),
                            LockFinder.SafeGet(delegate { return p.Id.ToString(); })));
                        sb.AppendLine(string.Format("    Exe: {0}", LockFinder.TryGetMainModulePath(p)));
                    }
                }

                MessageBox.Show(this, sb.ToString(),
                    "Lock Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    string.Format("Could not collect lock info: {0}", ex.Message),
                    "Lock Info Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { Cursor = prevCursor; }
        }

        private void ShowProcessInfo(Process process)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Process Information");
            sb.AppendLine(new string('-', 40));
            sb.AppendLine(string.Format("Name            : {0}", LockFinder.SafeGet(delegate { return process.ProcessName; })));
            sb.AppendLine(string.Format("PID             : {0}", LockFinder.SafeGet(delegate { return process.Id.ToString(); })));
            sb.AppendLine(string.Format("Executable Path : {0}", LockFinder.TryGetMainModulePath(process)));
            sb.AppendLine(string.Format("Started         : {0}", LockFinder.SafeGet(delegate { return process.StartTime.ToString(); })));
            sb.AppendLine(string.Format("CPU Time        : {0}", LockFinder.SafeGet(delegate { return process.TotalProcessorTime.ToString(); })));
            sb.AppendLine(string.Format("Working Set     : {0:N0} KB",
                LockFinder.SafeGet(delegate { return (process.WorkingSet64 / 1024).ToString(); })));
            sb.AppendLine(string.Format("Main Window     : {0}", LockFinder.SafeGet(delegate { return process.MainWindowTitle; })));
            sb.AppendLine(string.Format("Responding      : {0}", LockFinder.SafeGet(delegate { return process.Responding.ToString(); })));
            sb.AppendLine(string.Format("Session         : {0}", LockFinder.SafeGet(delegate { return process.SessionId.ToString(); })));

            MessageBox.Show(this, sb.ToString(),
                "Process Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ------------------------------------------------------------------
        // Original event handlers (now using SetStatus for dual display)
        // ------------------------------------------------------------------

        private void ProcessListView_SelectedIndexChanged(object sender, EventArgs e)
        {
            _terminateButton.Enabled = _processListView.SelectedItems.Count > 0;
        }

        private void BrowseFile_Click(object sender, EventArgs e)
        {
            using (var dialog = new OpenFileDialog())
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    _pathTextBox.Text = dialog.FileName;
            }
        }

        private void BrowseFolder_Click(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog())
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    _pathTextBox.Text = dialog.SelectedPath;
            }
        }

        private void ScanButton_Click(object sender, EventArgs e)
        {
            string targetPath = _pathTextBox.Text.Trim().Trim('"');
            _processListView.Items.Clear();
            _terminateButton.Enabled = false;

            if (string.IsNullOrWhiteSpace(targetPath) ||
                (!File.Exists(targetPath) && !Directory.Exists(targetPath)))
            {
                SetStatus("Enter a valid existing file or folder path.");
                return;
            }

            Cursor = Cursors.WaitCursor;
            _scanButton.Enabled = false;
            SetStatus("Scanning...");

            try
            {
                List<Process> processes = LockFinder.GetLockingProcesses(targetPath);

                foreach (Process p in processes)
                {
                    string exePath = LockFinder.TryGetMainModulePath(p);
                    var item = new ListViewItem(p.ProcessName) { Tag = p };
                    item.SubItems.Add(p.Id.ToString());
                    item.SubItems.Add(exePath);
                    _processListView.Items.Add(item);
                }

                SetStatus(processes.Count == 0
                    ? "No locking processes found via Restart Manager."
                    : string.Format("Found {0} locking process(es).", processes.Count));
            }
            catch (Exception ex)
            {
                SetStatus(string.Format("Scan error: {0}", ex.Message));
            }
            finally
            {
                _scanButton.Enabled = true;
                Cursor = Cursors.Default;
            }
        }

        private void TerminateButton_Click(object sender, EventArgs e)
        {
            if (_processListView.SelectedItems.Count == 0) return;

            ListViewItem selectedItem = _processListView.SelectedItems[0];
            var process = selectedItem.Tag as Process;
            if (process == null) return;

            if (MessageBox.Show(this,
                    string.Format("Terminate '{0}' (PID {1})? Unsaved work in that app may be lost.",
                        process.ProcessName, process.Id),
                    "Confirm Terminate", MessageBoxButtons.YesNo, MessageBoxIcon.Warning)
                != DialogResult.Yes) return;

            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit(3000);
                }
                _processListView.Items.Remove(selectedItem);
                SetStatus(string.Format("Terminated {0} (PID {1}).", process.ProcessName, process.Id));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    string.Format("Could not terminate process: {0}", ex.Message),
                    "Terminate Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualStudio.Shell;

namespace AIAssistant.CodeAtlas
{
    /// <summary>
    /// Main dockable UI panel for Code Atlas (100% Local Call Graph Explorer).
    /// Migrates CodeAtlasVSIX's MainUI + AnalysisWindow + SearchWindow + SymbolWindow + SchemeWindow
    /// into a unified, dark-themed WinForms panel matching AIAssistant's aesthetic, with zero network code.
    /// </summary>
    public sealed class CodeAtlasPanel : UserControl
    {
        // Dark theme colors consistent with WarningTodoPanel / ManualEditorPanel
        private static readonly Color CLR_BG = Color.FromArgb(24, 25, 31);
        private static readonly Color CLR_SURFACE = Color.FromArgb(32, 34, 42);
        private static readonly Color CLR_INPUT = Color.FromArgb(42, 44, 54);
        private static readonly Color CLR_BORDER = Color.FromArgb(58, 62, 76);
        private static readonly Color CLR_TEXT = Color.FromArgb(224, 228, 236);
        private static readonly Color CLR_DIM = Color.FromArgb(148, 154, 170);
        private static readonly Color CLR_ACCENT = Color.FromArgb(14, 99, 156);
        private static readonly Color CLR_ACCENT_GREEN = Color.FromArgb(46, 128, 76);
        private static readonly Color CLR_ACCENT_PURPLE = Color.FromArgb(92, 68, 146);
        private static readonly Color CLR_DANGER = Color.FromArgb(156, 52, 52);

        private readonly CodeAtlasScene _scene;
        private readonly CodeAtlasVsBridge _vsBridge;
        private readonly CodeAtlasCanvas _canvas;

        private SplitContainer _splitMain;
        private TabControl _tabs;
        private Label _lblStatus;
        private TextBox _txtQuickSearch;
        private ComboBox _cmbLayout;
        private ComboBox _cmbSync;
        private ComboBox _cmbHighlight;
        private ComboBox _cmbMaxNodes;
        private CheckBox _chkAutoFocus;
        private CheckBox _chkHud;

        // Index tab controls
        private TextBox _txtRootDir;
        private TextBox _txtExtensions;
        private TextBox _txtIgnoreDirs;
        private CheckBox _chkAutoReindex;
        private Label _lblIndexStats;
        private Button _btnAnalyzeSolution;
        private Button _btnCancelIndex;

        // Search tab controls
        private TextBox _txtSearchName;
        private ComboBox _cmbSearchKind;
        private TextBox _txtSearchFile;
        private TextBox _txtSearchLine;
        private ListView _lvSearchResults;

        // Symbol tab controls
        private Label _lblSymHeader;
        private TextBox _txtSymDetails;
        private TextBox _txtSymComment;
        private ListBox _lbIgnored;

        // Bookmarks (Schemes) tab controls
        private TextBox _txtSchemeName;
        private ListBox _lvSchemes;

        // Cursor sync timer (low overhead, only syncs when SyncMode != Off)
        private readonly System.Windows.Forms.Timer _cursorSyncTimer;
        private string _lastSyncedFile = "";
        private int _lastSyncedLine = -1;
        private CancellationTokenSource _indexCts;
        private bool _isIndexing;
        private bool _autoLoadedForRoot;
        private bool _splitInitialized;

        public CodeAtlasScene Scene { get { return _scene; } }

        public CodeAtlasPanel()
        {
            _scene = new CodeAtlasScene();
            _vsBridge = new CodeAtlasVsBridge();
            _canvas = new CodeAtlasCanvas(_scene) { Dock = DockStyle.Fill };

            InitializeUI();
            WireEvents();

            _cursorSyncTimer = new System.Windows.Forms.Timer { Interval = 650 };
            _cursorSyncTimer.Tick += CursorSyncTimer_Tick;
            _cursorSyncTimer.Start();

            // Hook VS DocumentSaved safely on UI thread once handle is ready
            HandleCreated += (s, e) =>
            {
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    _vsBridge.HookDocumentSaved(OnVsFileSaved);
                    TryInitializeDefaultSolutionRoot();
                });
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _cursorSyncTimer.Stop();
                _cursorSyncTimer.Dispose();
                if (_indexCts != null) _indexCts.Dispose();
                _vsBridge.Dispose();
                _canvas.Dispose();
            }
            base.Dispose(disposing);
        }

        public void SaveWorkspaceOnClose()
        {
            try
            {
                string root = _scene.Index.RootDirectory;
                if (string.IsNullOrEmpty(root)) return;
                string wsPath = _scene.CurrentWorkspacePath ?? _scene.GetDefaultWorkspacePath(root);
                if (!string.IsNullOrEmpty(wsPath) && _scene.GetNodes().Count > 0)
                {
                    _scene.SaveWorkspace(wsPath);
                }
            }
            catch
            {
            }
        }

        // ═══════════════════════════════════════════════════════════════════
        // UI Construction
        // ═══════════════════════════════════════════════════════════════════

        private void InitializeUI()
        {
            BackColor = CLR_BG;
            ForeColor = CLR_TEXT;
            Font = new Font("Segoe UI", 8.8f);

            // ─── Top Toolbar Row 1 (Primary Actions) ──────────────────────
            var bar1 = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 34,
                BackColor = CLR_SURFACE,
                Padding = new Padding(4, 3, 4, 3),
                WrapContents = false
            };

            _btnAnalyzeSolution = MakeButton("🔍 Analyze", CLR_ACCENT, "Index current VS solution locally (no Doxygen, no network)");
            _btnAnalyzeSolution.Click += (s, e) => StartAnalyzeSolution();

            var btnShowCursor = MakeButton("📍 Cursor", CLR_ACCENT_GREEN, "Show symbol under VS editor cursor (Alt+F / Ctrl+Alt+G)");
            btnShowCursor.Click += (s, e) => ShowActiveEditorCursor();

            var btnCallers = MakeButton("⬅ Callers", CLR_INPUT, "Find callers / usages (Alt+C)");
            btnCallers.Click += (s, e) => _scene.ExpandCallers();

            var btnCallees = MakeButton("➡ Callees", CLR_INPUT, "Find callees / used variables (Alt+V)");
            btnCallees.Click += (s, e) => _scene.ExpandCallees();

            var btnBases = MakeButton("🧬 Bases", CLR_INPUT, "Find base & derived classes/interfaces (Alt+B)");
            btnBases.Click += (s, e) => _scene.ExpandHierarchy();

            var btnOverrides = MakeButton("⚡ Override", CLR_INPUT, "Find virtual/interface overrides (Alt+O)");
            btnOverrides.Click += (s, e) => _scene.ExpandOverrides();

            var btnMembers = MakeButton("📦 Members", CLR_INPUT, "Incrementally reveal members (Alt+M)");
            btnMembers.Click += (s, e) => _scene.ExpandMembers();

            var btnRefs = MakeButton("🔎 Refs", CLR_INPUT, "Find local solution-wide references or convert CodePos (Alt+U)");
            btnRefs.Click += (s, e) => _scene.ExpandReferencesOrConvert();

            var btnProjects = MakeButton("🗂 Projects", CLR_INPUT, "Show project dependency graph");
            btnProjects.Click += (s, e) => _scene.ShowAllProjects();

            var btnBack = MakeButton("◀", CLR_INPUT, "Previous selection (Ctrl+Alt+J)");
            btnBack.Click += (s, e) => NavigateHistoryResult(_scene.HistoryBack());

            var btnFwd = MakeButton("▶", CLR_INPUT, "Next selection (Ctrl+Alt+L)");
            btnFwd.Click += (s, e) => NavigateHistoryResult(_scene.HistoryForward());

            var btnFit = MakeButton("🎯 Fit", CLR_INPUT, "Fit entire graph to view");
            btnFit.Click += (s, e) => _canvas.FitToView();

            var btnRelayout = MakeButton("🔄 Layout", CLR_INPUT, "Recompute layout");
            btnRelayout.Click += (s, e) => { _scene.Relayout(null); _canvas.StartAnimation(); };

            var btnClear = MakeButton("🧹 Clear", CLR_DANGER, "Clear canvas nodes (keeps index)");
            btnClear.Click += (s, e) => _scene.ClearGraph();

            bar1.Controls.AddRange(new Control[]
            {
                _btnAnalyzeSolution, btnShowCursor,
                btnCallers, btnCallees, btnBases, btnOverrides, btnMembers, btnRefs, btnProjects,
                btnBack, btnFwd, btnFit, btnRelayout, btnClear
            });

            // ─── Top Toolbar Row 2 (Modes, Workspace I/O, Quick Search) ───
            var bar2 = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 32,
                BackColor = Color.FromArgb(28, 30, 38),
                Padding = new Padding(4, 3, 4, 2),
                WrapContents = false
            };

            _cmbLayout = MakeCombo(new[] { "Layout: Layered", "Layout: Force", "Layout: Manual" }, 118);
            _cmbLayout.SelectedIndex = 0;
            _cmbLayout.SelectedIndexChanged += (s, e) =>
            {
                _scene.LayoutMode = (AtlasLayoutMode)_cmbLayout.SelectedIndex;
                _scene.Relayout(null);
                _canvas.StartAnimation();
            };

            _cmbSync = MakeCombo(new[] { "Sync: Off", "Sync: Cursor", "Sync: Cursor+Calls" }, 126);
            _cmbSync.SelectedIndex = 0;
            _cmbSync.SelectedIndexChanged += (s, e) => _scene.SyncMode = (AtlasSyncMode)_cmbSync.SelectedIndex;

            _cmbHighlight = MakeCombo(new[] { "Show: All", "Show: Latest 3", "Show: Latest 6", "Show: Latest 9", "Show: Bookmark" }, 114);
            _cmbHighlight.SelectedIndex = 0;
            _cmbHighlight.SelectedIndexChanged += (s, e) =>
            {
                _scene.HighlightMode = (AtlasHighlightMode)_cmbHighlight.SelectedIndex;
                _canvas.Invalidate();
            };

            _cmbMaxNodes = MakeCombo(new[] { "Max: 30", "Max: 50", "Max: 100", "Max: 200", "Max: Unlimited" }, 98);
            _cmbMaxNodes.SelectedIndex = 2;
            _cmbMaxNodes.SelectedIndexChanged += (s, e) =>
            {
                int[] vals = { 30, 50, 100, 200, 0 };
                _scene.MaxVisibleNodes = vals[Math.Max(0, _cmbMaxNodes.SelectedIndex)];
            };

            _chkAutoFocus = new CheckBox { Text = "AutoFocus", Checked = true, AutoSize = true, ForeColor = CLR_TEXT, Margin = new Padding(6, 5, 4, 0) };
            _chkAutoFocus.CheckedChanged += (s, e) => _scene.AutoFocus = _chkAutoFocus.Checked;

            _chkHud = new CheckBox { Text = "HUD", Checked = true, AutoSize = true, ForeColor = CLR_TEXT, Margin = new Padding(4, 5, 6, 0) };
            _chkHud.CheckedChanged += (s, e) => { _canvas.ShowHudOverlays = _chkHud.Checked; _canvas.Invalidate(); };

            var btnSaveWs = MakeButton("💾 Save", CLR_INPUT, "Save local workspace JSON");
            btnSaveWs.Click += (s, e) => SaveWorkspaceDialog();

            var btnLoadWs = MakeButton("📂 Load", CLR_INPUT, "Load local workspace JSON");
            btnLoadWs.Click += (s, e) => LoadWorkspaceDialog();

            var btnPng = MakeButton("📷 PNG", CLR_INPUT, "Export high-DPI PNG screenshot locally");
            btnPng.Click += (s, e) => ExportPngDialog();

            var btnToggleSide = MakeButton("◧ Panel", CLR_INPUT, "Toggle right inspector panel");
            btnToggleSide.Click += (s, e) => _splitMain.Panel2Collapsed = !_splitMain.Panel2Collapsed;

            _txtQuickSearch = new TextBox
            {
                Width = 148,
                BackColor = CLR_INPUT,
                ForeColor = CLR_TEXT,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(6, 3, 2, 0)
            };
            _txtQuickSearch.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    var hit = _scene.CycleInGraphSearch(_txtQuickSearch.Text);
                    if (hit != null)
                        _canvas.FocusNode(hit);
                    else
                        SetStatus("No node on canvas matching '" + _txtQuickSearch.Text + "'.");
                }
            };

            var lblFind = new Label { Text = "In-Graph:", AutoSize = true, ForeColor = CLR_DIM, Margin = new Padding(6, 6, 0, 0) };

            bar2.Controls.AddRange(new Control[]
            {
                _cmbLayout, _cmbSync, _cmbHighlight, _cmbMaxNodes,
                _chkAutoFocus, _chkHud,
                btnSaveWs, btnLoadWs, btnPng, btnToggleSide,
                lblFind, _txtQuickSearch
            });

            // ─── Bottom Status Bar ────────────────────────────────────────
            _lblStatus = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 22,
                BackColor = CLR_SURFACE,
                ForeColor = CLR_DIM,
                Font = new Font("Segoe UI", 8.0f),
                Padding = new Padding(8, 3, 8, 2),
                Text = "Ready (100% Local Mode). Click 'Analyze' to index solution."
            };

            // ─── Main SplitContainer (Canvas + 4-Tab Side Inspector) ──────
            _splitMain = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterWidth = 4,
                BackColor = CLR_BORDER,
                Panel1MinSize = 240,
                Panel2MinSize = 240
            };

            _splitMain.Panel1.BackColor = CLR_BG;
            _splitMain.Panel1.Controls.Add(_canvas);

            _tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 8.5f)
            };
            _tabs.TabPages.Add(BuildIndexTab());
            _tabs.TabPages.Add(BuildSearchTab());
            _tabs.TabPages.Add(BuildSymbolTab());
            _tabs.TabPages.Add(BuildBookmarksTab());

            _splitMain.Panel2.BackColor = CLR_BG;
            _splitMain.Panel2.Controls.Add(_tabs);

            _splitMain.Resize += (s, e) =>
            {
                if (!_splitInitialized && _splitMain.Width > 520)
                {
                    _splitMain.SplitterDistance = Math.Max(300, (int)(_splitMain.Width * 0.72));
                    _splitInitialized = true;
                }
            };

            // Add controls in proper Dock z-order
            Controls.Add(_splitMain);
            Controls.Add(bar2);
            Controls.Add(bar1);
            Controls.Add(_lblStatus);
        }

        private TabPage BuildIndexTab()
        {
            var page = new TabPage("Index") { BackColor = CLR_BG, ForeColor = CLR_TEXT, Padding = new Padding(8) };
            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                AutoScroll = true,
                BackColor = CLR_BG
            };

            panel.Controls.Add(MakeSectionLabel("Local Codebase Root Directory"));
            var dirRow = new Panel { Height = 26, Dock = DockStyle.Top };
            _txtRootDir = new TextBox { Dock = DockStyle.Fill, BackColor = CLR_INPUT, ForeColor = CLR_TEXT, BorderStyle = BorderStyle.FixedSingle };
            var btnBrowse = MakeButton("...", CLR_INPUT, "Browse local folder");
            btnBrowse.Dock = DockStyle.Right;
            btnBrowse.Width = 34;
            btnBrowse.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog { Description = "Select local solution or source folder" })
                {
                    if (Directory.Exists(_txtRootDir.Text)) dlg.SelectedPath = _txtRootDir.Text;
                    if (dlg.ShowDialog() == DialogResult.OK) _txtRootDir.Text = dlg.SelectedPath;
                }
            };
            dirRow.Controls.Add(_txtRootDir);
            dirRow.Controls.Add(btnBrowse);
            panel.Controls.Add(dirRow);

            panel.Controls.Add(MakeSectionLabel("File Extensions (comma-separated)"));
            _txtExtensions = new TextBox
            {
                Dock = DockStyle.Top,
                BackColor = CLR_INPUT,
                ForeColor = CLR_TEXT,
                BorderStyle = BorderStyle.FixedSingle,
                Text = string.Join(", ", CodeAtlasIndex.DefaultExtensions)
            };
            panel.Controls.Add(_txtExtensions);

            panel.Controls.Add(MakeSectionLabel("Ignored Folders (comma-separated)"));
            _txtIgnoreDirs = new TextBox
            {
                Dock = DockStyle.Top,
                BackColor = CLR_INPUT,
                ForeColor = CLR_TEXT,
                BorderStyle = BorderStyle.FixedSingle,
                Text = string.Join(", ", CodeAtlasIndex.DefaultIgnoredDirectories)
            };
            panel.Controls.Add(_txtIgnoreDirs);

            _chkAutoReindex = new CheckBox
            {
                Text = "Auto re-index file on VS Save (incremental)",
                Checked = true,
                AutoSize = true,
                ForeColor = CLR_TEXT,
                Margin = new Padding(0, 8, 0, 6)
            };
            panel.Controls.Add(_chkAutoReindex);

            var actionFlow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 64, WrapContents = true };
            var btnFull = MakeButton("🔍 Analyze Solution / Folder", CLR_ACCENT, "Index all matching files locally");
            btnFull.Click += (s, e) => StartAnalyzeSolution();
            var btnOpenFiles = MakeButton("📄 Analyze Open Files", CLR_ACCENT_PURPLE, "Index only currently open VS documents");
            btnOpenFiles.Click += (s, e) => StartAnalyzeOpenFiles();
            _btnCancelIndex = MakeButton("⏹ Cancel", CLR_DANGER, "Cancel running index");
            _btnCancelIndex.Enabled = false;
            _btnCancelIndex.Click += (s, e) => { if (_indexCts != null) _indexCts.Cancel(); };
            var btnLoadCache = MakeButton("⚡ Load Cache", CLR_INPUT, "Load saved local .codeatlas/index.json");
            btnLoadCache.Click += (s, e) => LoadLocalCacheForCurrentRoot();

            actionFlow.Controls.AddRange(new Control[] { btnFull, btnOpenFiles, _btnCancelIndex, btnLoadCache });
            panel.Controls.Add(actionFlow);

            _lblIndexStats = new Label
            {
                AutoSize = false,
                Height = 90,
                Dock = DockStyle.Top,
                ForeColor = CLR_DIM,
                BackColor = CLR_SURFACE,
                Padding = new Padding(6),
                Text = "Not indexed yet.\nAll analysis runs 100% locally in-process (zero network, no doxygen.exe)."
            };
            panel.Controls.Add(_lblIndexStats);

            var lblKeys = new Label
            {
                AutoSize = false,
                Height = 148,
                Dock = DockStyle.Top,
                ForeColor = CLR_DIM,
                Font = new Font("Consolas", 7.8f),
                Padding = new Padding(4, 8, 4, 4),
                Text = "Shortcuts (Canvas Focus):\n"
                     + " Alt+F/G : Show Cursor    Alt+H : Show Def\n"
                     + " Alt+C/V : Callers/Callee Alt+B : Bases/Derived\n"
                     + " Alt+O   : Overrides      Alt+M : Members\n"
                     + " Alt+U   : Local Refs     Alt+S : Similar\n"
                     + " Alt+IJKL: Navigate       Ctrl+Alt+IK: CallOrder\n"
                     + " Alt+Q   : Anchor         Alt+W/E: Custom Edge\n"
                     + " Alt+D/N : DelNear/Ignore Alt+1..5: Bookmarks"
            };
            panel.Controls.Add(lblKeys);

            page.Controls.Add(panel);
            return page;
        }

        private TabPage BuildSearchTab()
        {
            var page = new TabPage("Search") { BackColor = CLR_BG, ForeColor = CLR_TEXT, Padding = new Padding(6) };

            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 114, ColumnCount = 2, BackColor = CLR_BG };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            top.Controls.Add(new Label { Text = "Name:", ForeColor = CLR_DIM, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 0);
            _txtSearchName = new TextBox { Dock = DockStyle.Fill, BackColor = CLR_INPUT, ForeColor = CLR_TEXT, BorderStyle = BorderStyle.FixedSingle };
            top.Controls.Add(_txtSearchName, 1, 0);

            top.Controls.Add(new Label { Text = "Kind:", ForeColor = CLR_DIM, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 1);
            _cmbSearchKind = MakeCombo(new[] { "All", "Function", "Class", "Struct", "Interface", "Enum", "Variable", "Typedef", "File", "Project" }, 140);
            _cmbSearchKind.Dock = DockStyle.Fill;
            _cmbSearchKind.SelectedIndex = 0;
            top.Controls.Add(_cmbSearchKind, 1, 1);

            top.Controls.Add(new Label { Text = "File:", ForeColor = CLR_DIM, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 2);
            _txtSearchFile = new TextBox { Dock = DockStyle.Fill, BackColor = CLR_INPUT, ForeColor = CLR_TEXT, BorderStyle = BorderStyle.FixedSingle };
            top.Controls.Add(_txtSearchFile, 1, 2);

            top.Controls.Add(new Label { Text = "Line:", ForeColor = CLR_DIM, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 3);
            var lineRow = new Panel { Dock = DockStyle.Fill };
            _txtSearchLine = new TextBox { Width = 68, BackColor = CLR_INPUT, ForeColor = CLR_TEXT, BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Left };
            var btnDoSearch = MakeButton("🔍 Search", CLR_ACCENT, "Search indexed symbols");
            btnDoSearch.Dock = DockStyle.Right;
            btnDoSearch.Click += (s, e) => ExecuteSymbolSearch();
            lineRow.Controls.Add(_txtSearchLine);
            lineRow.Controls.Add(btnDoSearch);
            top.Controls.Add(lineRow, 1, 3);

            _txtSearchName.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ExecuteSymbolSearch(); } };
            _txtSearchFile.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ExecuteSymbolSearch(); } };
            _txtSearchLine.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ExecuteSymbolSearch(); } };

            _lvSearchResults = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = false,
                BackColor = CLR_SURFACE,
                ForeColor = CLR_TEXT,
                BorderStyle = BorderStyle.FixedSingle
            };
            _lvSearchResults.Columns.Add("Symbol", 140);
            _lvSearchResults.Columns.Add("Kind", 68);
            _lvSearchResults.Columns.Add("File", 100);
            _lvSearchResults.DoubleClick += (s, e) => AddSelectedSearchSymbol(expandCalls: false);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 32, BackColor = CLR_BG };
            var btnAdd = MakeButton("+ Add to Graph", CLR_ACCENT_GREEN, "Add selected symbol to graph");
            btnAdd.Click += (s, e) => AddSelectedSearchSymbol(expandCalls: false);
            var btnAddCalls = MakeButton("+ Add & Calls", CLR_ACCENT, "Add symbol and immediately expand callers & callees");
            btnAddCalls.Click += (s, e) => AddSelectedSearchSymbol(expandCalls: true);
            bottom.Controls.Add(btnAdd);
            bottom.Controls.Add(btnAddCalls);

            page.Controls.Add(_lvSearchResults);
            page.Controls.Add(bottom);
            page.Controls.Add(top);
            return page;
        }

        private TabPage BuildSymbolTab()
        {
            var page = new TabPage("Symbol") { BackColor = CLR_BG, ForeColor = CLR_TEXT, Padding = new Padding(8) };

            var top = new Panel { Dock = DockStyle.Top, Height = 236, BackColor = CLR_BG };
            _lblSymHeader = new Label
            {
                Dock = DockStyle.Top,
                Height = 24,
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 9.5f),
                Text = "No symbol or edge selected"
            };

            _txtSymDetails = new TextBox
            {
                Dock = DockStyle.Top,
                Height = 82,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = CLR_SURFACE,
                ForeColor = CLR_DIM,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 8.2f)
            };

            var lblNote = MakeSectionLabel("Comment / Note (displayed in green on graph)");
            lblNote.Dock = DockStyle.Top;

            _txtSymComment = new TextBox
            {
                Dock = DockStyle.Top,
                Height = 56,
                Multiline = true,
                BackColor = CLR_INPUT,
                ForeColor = Color.FromArgb(140, 224, 152),
                BorderStyle = BorderStyle.FixedSingle
            };

            var btnRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(0, 4, 0, 0) };
            var btnSaveComment = MakeButton("💾 Update Note", CLR_ACCENT_GREEN, "Save note for selected node/edge");
            btnSaveComment.Click += (s, e) => SaveSelectedComment();
            var btnCopyMd = MakeButton("📋 Copy Summary", CLR_INPUT, "Copy local Markdown graph summary to clipboard");
            btnCopyMd.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(_scene.BuildMarkdownSummary());
                    SetStatus("Copied local Markdown graph summary to clipboard.");
                }
                catch { }
            };
            btnRow.Controls.Add(btnSaveComment);
            btnRow.Controls.Add(btnCopyMd);

            top.Controls.Add(btnRow);
            top.Controls.Add(_txtSymComment);
            top.Controls.Add(lblNote);
            top.Controls.Add(_txtSymDetails);
            top.Controls.Add(_lblSymHeader);

            var lblIgn = MakeSectionLabel("Ignored / Stop List (Alt+N to ignore)");
            lblIgn.Dock = DockStyle.Top;

            _lbIgnored = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = CLR_SURFACE,
                ForeColor = CLR_TEXT,
                BorderStyle = BorderStyle.FixedSingle
            };

            var ignBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 32 };
            var btnUnignore = MakeButton("Restore Selected", CLR_INPUT, "Remove selected symbol from ignore list");
            btnUnignore.Click += (s, e) =>
            {
                if (_lbIgnored.SelectedItem is string id)
                    _scene.RemoveIgnoredSymbol(id);
            };
            var btnClearIgn = MakeButton("Clear Ignore List", CLR_DANGER, "Clear all ignored symbols");
            btnClearIgn.Click += (s, e) => _scene.ClearIgnoredSymbols();
            ignBtns.Controls.Add(btnUnignore);
            ignBtns.Controls.Add(btnClearIgn);

            page.Controls.Add(_lbIgnored);
            page.Controls.Add(ignBtns);
            page.Controls.Add(lblIgn);
            page.Controls.Add(top);
            return page;
        }

        private TabPage BuildBookmarksTab()
        {
            var page = new TabPage("Bookmarks") { BackColor = CLR_BG, ForeColor = CLR_TEXT, Padding = new Padding(8) };

            var top = new Panel { Dock = DockStyle.Top, Height = 64 };
            var lbl = MakeSectionLabel("Bookmark / Scheme Name (Alt+1..5 show, Ctrl+1..5 toggle edges)");
            lbl.Dock = DockStyle.Top;

            var row = new Panel { Dock = DockStyle.Top, Height = 28 };
            _txtSchemeName = new TextBox { Dock = DockStyle.Fill, BackColor = CLR_INPUT, ForeColor = CLR_TEXT, BorderStyle = BorderStyle.FixedSingle };
            var btnSaveScheme = MakeButton("⭐ Save / Replace", CLR_ACCENT, "Save current graph nodes & edges as a named bookmark");
            btnSaveScheme.Dock = DockStyle.Right;
            btnSaveScheme.Click += (s, e) =>
            {
                string name = _txtSchemeName.Text.Trim();
                if (string.IsNullOrEmpty(name))
                    name = "Scheme " + (_scene.GetAllSchemes().Count + 1);
                _scene.SaveOrReplaceScheme(name);
                _txtSchemeName.Text = name;
            };
            row.Controls.Add(_txtSchemeName);
            row.Controls.Add(btnSaveScheme);

            top.Controls.Add(row);
            top.Controls.Add(lbl);

            _lvSchemes = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = CLR_SURFACE,
                ForeColor = CLR_TEXT,
                BorderStyle = BorderStyle.FixedSingle
            };
            _lvSchemes.DoubleClick += (s, e) => ShowSelectedSchemeFromList();

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34 };
            var btnShow = MakeButton("👁 Show Bookmark", CLR_ACCENT_GREEN, "Restore & highlight saved bookmark subgraph");
            btnShow.Click += (s, e) => ShowSelectedSchemeFromList();
            var btnDel = MakeButton("🗑 Delete", CLR_DANGER, "Delete selected bookmark");
            btnDel.Click += (s, e) =>
            {
                string name = GetSelectedSchemeName();
                if (!string.IsNullOrEmpty(name)) _scene.DeleteScheme(name);
            };
            bottom.Controls.Add(btnShow);
            bottom.Controls.Add(btnDel);

            page.Controls.Add(_lvSchemes);
            page.Controls.Add(bottom);
            page.Controls.Add(top);
            return page;
        }

        // ═══════════════════════════════════════════════════════════════════
        // Event Wiring & Context Menu
        // ═══════════════════════════════════════════════════════════════════

        private void WireEvents()
        {
            _scene.SceneChanged += () =>
            {
                if (IsDisposed) return;
                if (InvokeRequired) { try { BeginInvoke((Action)RefreshInspectorPanels); } catch { } }
                else RefreshInspectorPanels();
            };

            _scene.StatusMessage += msg => SetStatus(msg);

            _canvas.NodeDoubleClicked += node => NavigateToNodeInVs(node);
            _canvas.EdgeDoubleClicked += edge => NavigateToEdgeInVs(edge);
            _canvas.RecentFileClicked += filePath =>
            {
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    _vsBridge.NavigateToFile(filePath);
                });
            };
            _canvas.ContextMenuRequested += OnCanvasContextMenu;
        }

        private void OnCanvasContextMenu(Point pt, AtlasGraphNode node, AtlasGraphEdge edge)
        {
            var menu = new ContextMenuStrip { BackColor = CLR_SURFACE, ForeColor = CLR_TEXT };

            if (node != null)
            {
                menu.Items.Add("📂 Go to Source", null, (s, e) => NavigateToNodeInVs(node));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("⬅ Find Callers / Usages (Alt+C)", null, (s, e) => _scene.ExpandCallers());
                menu.Items.Add("➡ Find Callees / Usages (Alt+V)", null, (s, e) => _scene.ExpandCallees());
                menu.Items.Add("🧬 Find Bases / Derived (Alt+B)", null, (s, e) => _scene.ExpandHierarchy());
                menu.Items.Add("⚡ Find Overrides (Alt+O)", null, (s, e) => _scene.ExpandOverrides());
                menu.Items.Add("📦 Find Members (Alt+M)", null, (s, e) => _scene.ExpandMembers());
                menu.Items.Add(node.Symbol.Kind == AtlasSymbolKind.CodePosition
                    ? "🔄 Convert Position to Symbol (Alt+U)"
                    : "🔎 Find Local References (Alt+U)",
                    null, (s, e) => _scene.ExpandReferencesOrConvert());
                menu.Items.Add("👯 Show Similar Symbols (Alt+S)", null, (s, e) => _scene.ExpandSimilar());
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(node.IsAnchored ? "📌 Unanchor Node (Alt+Q)" : "📌 Anchor Node (Alt+Q)", null, (s, e) => _scene.ToggleAnchorSelected());
                menu.Items.Add("🔗 Mark as Custom Edge Source (Alt+W)", null, (s, e) => _scene.MarkCustomEdgeSource());
                if (!string.IsNullOrEmpty(_scene.MarkedCustomEdgeSourceId) && _scene.MarkedCustomEdgeSourceId != node.SymbolId)
                    menu.Items.Add("➡ Connect Custom Edge Here (Alt+E)", null, (s, e) => _scene.ConnectCustomEdgeToSelected());
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("🧹 Delete Nearby (Alt+D)", null, (s, e) => _scene.DeleteNearby());
                menu.Items.Add("🚫 Delete & Ignore (Alt+N)", null, (s, e) => _scene.DeleteAndIgnoreSelected());
                menu.Items.Add("🗑 Delete Selected (Del)", null, (s, e) => _scene.DeleteSelected());
            }
            else if (edge != null)
            {
                menu.Items.Add("📂 Go to Call Site", null, (s, e) => NavigateToEdgeInVs(edge));
                menu.Items.Add("🗑 Delete Edge (Del)", null, (s, e) => _scene.DeleteSelected());
            }
            else
            {
                menu.Items.Add("📍 Show Editor Cursor Symbol (Alt+F)", null, (s, e) => ShowActiveEditorCursor());
                menu.Items.Add("🗂 Show Project Dependencies", null, (s, e) => _scene.ShowAllProjects());
                menu.Items.Add("🎯 Fit Graph to View", null, (s, e) => _canvas.FitToView());
                menu.Items.Add("🔄 Recompute Layout", null, (s, e) => { _scene.Relayout(null); _canvas.StartAnimation(); });
                menu.Items.Add("📋 Copy Markdown Summary", null, (s, e) =>
                {
                    try { Clipboard.SetText(_scene.BuildMarkdownSummary()); SetStatus("Copied Markdown summary."); } catch { }
                });
            }

            menu.Show(_canvas, pt);
        }

        // ═══════════════════════════════════════════════════════════════════
        // Keyboard Shortcuts (Full CodeAtlas Shortcut Set)
        // ═══════════════════════════════════════════════════════════════════

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Don't hijack typing inside TextBoxes or ComboBoxes
            if (ActiveControl is TextBox)
            {
                if (keyData == Keys.Escape)
                {
                    _canvas.Focus();
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }

            // Ctrl+F -> Quick search
            if (keyData == (Keys.Control | Keys.F))
            {
                _txtQuickSearch.Focus();
                _txtQuickSearch.SelectAll();
                return true;
            }

            // Delete selected
            if (keyData == Keys.Delete || keyData == (Keys.Alt | Keys.Delete))
            {
                _scene.DeleteSelected();
                return true;
            }

            // Arrow keys & Alt+I/K/J/L directional navigation
            if (keyData == Keys.Up || keyData == (Keys.Alt | Keys.I))
            {
                NavigateHistoryResult(_scene.NavigateNeighbor(AtlasDirection.Up));
                return true;
            }
            if (keyData == Keys.Down || keyData == (Keys.Alt | Keys.K))
            {
                NavigateHistoryResult(_scene.NavigateNeighbor(AtlasDirection.Down));
                return true;
            }
            if (keyData == Keys.Left || keyData == (Keys.Alt | Keys.J))
            {
                NavigateHistoryResult(_scene.NavigateNeighbor(AtlasDirection.Left));
                return true;
            }
            if (keyData == Keys.Right || keyData == (Keys.Alt | Keys.L))
            {
                NavigateHistoryResult(_scene.NavigateNeighbor(AtlasDirection.Right));
                return true;
            }

            // Ctrl+Alt+I/K -> Call Order Up/Down
            if (keyData == (Keys.Control | Keys.Alt | Keys.I))
            {
                var ed = _scene.NavigateCallOrder(-1);
                if (ed != null) NavigateToEdgeInVs(ed);
                return true;
            }
            if (keyData == (Keys.Control | Keys.Alt | Keys.K))
            {
                var ed = _scene.NavigateCallOrder(+1);
                if (ed != null) NavigateToEdgeInVs(ed);
                return true;
            }

            // Ctrl+Alt+J/L -> Selection History Back/Forward
            if (keyData == (Keys.Control | Keys.Alt | Keys.J))
            {
                NavigateHistoryResult(_scene.HistoryBack());
                return true;
            }
            if (keyData == (Keys.Control | Keys.Alt | Keys.L))
            {
                NavigateHistoryResult(_scene.HistoryForward());
                return true;
            }

            // Core Alt+<Key> CodeAtlas shortcuts
            if ((keyData & Keys.Alt) == Keys.Alt && (keyData & Keys.Control) == 0)
            {
                Keys k = keyData & Keys.KeyCode;
                switch (k)
                {
                    case Keys.F:
                    case Keys.G: ShowActiveEditorCursor(); return true;
                    case Keys.H: ShowDefinitionFromEditor(); return true;
                    case Keys.C: _scene.ExpandCallers(); return true;
                    case Keys.V: _scene.ExpandCallees(); return true;
                    case Keys.B: _scene.ExpandHierarchy(); return true;
                    case Keys.O: _scene.ExpandOverrides(); return true;
                    case Keys.M: _scene.ExpandMembers(); return true;
                    case Keys.U: _scene.ExpandReferencesOrConvert(); return true;
                    case Keys.S: _scene.ExpandSimilar(); return true;
                    case Keys.Q: _scene.ToggleAnchorSelected(); return true;
                    case Keys.W: _scene.MarkCustomEdgeSource(); return true;
                    case Keys.E: _scene.ConnectCustomEdgeToSelected(); return true;
                    case Keys.D: _scene.DeleteNearby(); return true;
                    case Keys.N: _scene.DeleteAndIgnoreSelected(); return true;
                    case Keys.D1: _scene.ShowSchemeBySlot(1); return true;
                    case Keys.D2: _scene.ShowSchemeBySlot(2); return true;
                    case Keys.D3: _scene.ShowSchemeBySlot(3); return true;
                    case Keys.D4: _scene.ShowSchemeBySlot(4); return true;
                    case Keys.D5: _scene.ShowSchemeBySlot(5); return true;
                }
            }

            // Ctrl+1..5 -> Toggle selected edges into/out of Bookmark Scheme
            if ((keyData & Keys.Control) == Keys.Control && (keyData & Keys.Alt) == 0)
            {
                Keys k = keyData & Keys.KeyCode;
                if (k >= Keys.D1 && k <= Keys.D5)
                {
                    _scene.ToggleSelectedEdgesInScheme((int)(k - Keys.D1) + 1);
                    return true;
                }
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ═══════════════════════════════════════════════════════════════════
        // Indexing & Editor Sync Workflows
        // ═══════════════════════════════════════════════════════════════════

        private void TryInitializeDefaultSolutionRoot()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string solDir = _vsBridge.GetSolutionDirectory();
            if (!string.IsNullOrEmpty(solDir) && string.IsNullOrEmpty(_txtRootDir.Text))
            {
                _txtRootDir.Text = solDir;
                if (!_autoLoadedForRoot)
                {
                    _autoLoadedForRoot = true;
                    LoadLocalCacheForCurrentRoot();
                }
            }
        }

        private void LoadLocalCacheForCurrentRoot()
        {
            string root = _txtRootDir.Text.Trim();
            if (string.IsNullOrEmpty(root)) return;

            string cachePath = _scene.GetDefaultCachePath(root);
            if (_scene.Index.LoadCache(cachePath))
            {
                UpdateIndexStatsLabel();
                SetStatus("Loaded local index cache (" + _scene.Index.Stats.FileCount + " files).");

                string wsPath = _scene.GetDefaultWorkspacePath(root);
                if (File.Exists(wsPath))
                {
                    _scene.LoadWorkspace(wsPath);
                    _canvas.FitToView();
                }
            }
        }

        public void StartAnalyzeSolution()
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                string root = _txtRootDir.Text.Trim();
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                {
                    root = _vsBridge.GetSolutionDirectory();
                    if (!string.IsNullOrEmpty(root)) _txtRootDir.Text = root;
                }
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                {
                    SetStatus("Please open a VS solution or choose a local folder in the Index tab.");
                    return;
                }
                await RunIndexingAsync(root, explicitFiles: null);
            });
        }

        private void StartAnalyzeOpenFiles()
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var openFiles = _vsBridge.GetOpenDocumentPaths();
                if (openFiles.Count == 0)
                {
                    SetStatus("No open documents found in Visual Studio.");
                    return;
                }
                string root = _vsBridge.GetSolutionDirectory() ?? Path.GetDirectoryName(openFiles[0]);
                _txtRootDir.Text = root;
                await RunIndexingAsync(root, explicitFiles: openFiles);
            });
        }

        private async Task RunIndexingAsync(string rootDir, List<string> explicitFiles)
        {
            if (_isIndexing) return;
            _isIndexing = true;
            _btnAnalyzeSolution.Enabled = false;
            _btnCancelIndex.Enabled = true;

            _indexCts = new CancellationTokenSource();
            var ct = _indexCts.Token;

            var exts = ParseCsvList(_txtExtensions.Text, CodeAtlasIndex.DefaultExtensions);
            var ignores = ParseCsvList(_txtIgnoreDirs.Text, CodeAtlasIndex.DefaultIgnoredDirectories);
            _scene.CustomExtensions = exts;
            _scene.IgnoredDirectories = ignores;

            SetStatus("Indexing locally: " + rootDir + " ...");

            try
            {
                var stats = await Task.Run(() =>
                {
                    var s = _scene.Index.BuildFromDirectory(
                        rootDir,
                        exts,
                        ignores,
                        explicitFiles,
                        msg => SetStatus(msg),
                        ct);

                    // Persist local cache under <root>/.codeatlas/index.json
                    string cachePath = _scene.GetDefaultCachePath(rootDir);
                    try { _scene.Index.SaveCache(cachePath); } catch { }
                    return s;
                }, ct);

                UpdateIndexStatsLabel();
                SetStatus(string.Format(
                    "Indexed {0} files, {1} types, {2} functions, {3} relations in {4} ms (100% local).",
                    stats.FileCount, stats.TypeCount, stats.FunctionCount, stats.RelationCount, stats.ElapsedMs));
            }
            catch (OperationCanceledException)
            {
                SetStatus("Indexing cancelled.");
            }
            catch (Exception ex)
            {
                SetStatus("Indexing error: " + ex.Message);
            }
            finally
            {
                _isIndexing = false;
                _btnAnalyzeSolution.Enabled = true;
                _btnCancelIndex.Enabled = false;
            }
        }

        private void OnVsFileSaved(string filePath)
        {
            if (!_chkAutoReindex.Checked || _isIndexing || _scene.Index.IsEmpty)
                return;

            string ext = Path.GetExtension(filePath ?? "");
            if (string.IsNullOrEmpty(ext)) return;
            bool tracked = _scene.CustomExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
            if (!tracked) return;

            Task.Run(() =>
            {
                var stats = _scene.Index.ReindexSingleFile(filePath);
                SetStatus("Re-indexed " + Path.GetFileName(filePath) + " (" + stats.ElapsedMs + " ms).");
                try { BeginInvoke((Action)UpdateIndexStatsLabel); } catch { }
            });
        }

        /// <summary>
        /// Public entry point invoked by toolbar button, Alt+F, and Editor Context Menu ("Show in Code Atlas").
        /// </summary>
        public void ShowActiveEditorCursor(bool autoExpandCalls = false)
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                var ctx = _vsBridge.GetActiveCursorContext();
                if (ctx == null || string.IsNullOrEmpty(ctx.FilePath))
                {
                    SetStatus("No active document cursor in Visual Studio.");
                    return;
                }

                _scene.RecordFileVisit(ctx.FilePath);

                // If index is empty, quickly index the current solution or active file on the fly!
                if (_scene.Index.IsEmpty)
                {
                    string solDir = _vsBridge.GetSolutionDirectory();
                    if (!string.IsNullOrEmpty(solDir) && Directory.Exists(solDir))
                    {
                        _txtRootDir.Text = solDir;
                        await RunIndexingAsync(solDir, null);
                    }
                    else
                    {
                        await RunIndexingAsync(Path.GetDirectoryName(ctx.FilePath), new List<string> { ctx.FilePath });
                    }
                }

                AtlasGraphNode addedNode;
                if (ctx.IsWholeLineSelected)
                {
                    addedNode = _scene.AddCodePosition(ctx.FilePath, ctx.Line, ctx.Column, ctx.LineText, select: true);
                }
                else
                {
                    var sym = _scene.Index.FindSymbolAtCursor(ctx.FilePath, ctx.Line, ctx.WordUnderCursor);
                    if (sym != null)
                    {
                        addedNode = _scene.AddSymbol(sym, select: true, runLayout: true);
                    }
                    else
                    {
                        addedNode = _scene.AddCodePosition(ctx.FilePath, ctx.Line, ctx.Column, ctx.LineText, select: true);
                    }
                }

                if (addedNode != null)
                {
                    if (autoExpandCalls)
                    {
                        _scene.ExpandCallers(new[] { addedNode.SymbolId });
                        _scene.ExpandCallees(new[] { addedNode.SymbolId });
                    }
                    _canvas.FocusNode(addedNode);
                }
            });
        }

        private void ShowDefinitionFromEditor()
        {
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var srcCtx = _vsBridge.GetActiveCursorContext();
                if (srcCtx == null) return;

                var srcSym = _scene.Index.FindSymbolAtCursor(srcCtx.FilePath, srcCtx.Line, srcCtx.WordUnderCursor);
                var srcNode = srcSym != null
                    ? _scene.AddSymbol(srcSym, select: false, runLayout: false)
                    : _scene.AddCodePosition(srcCtx.FilePath, srcCtx.Line, srcCtx.Column, srcCtx.LineText, select: false);

                var dstCtx = _vsBridge.GotoDefinitionAndGetContext();
                if (dstCtx == null) return;

                var dstSym = _scene.Index.FindSymbolAtCursor(dstCtx.FilePath, dstCtx.Line, dstCtx.WordUnderCursor);
                var dstNode = dstSym != null
                    ? _scene.AddSymbol(dstSym, select: true, runLayout: false)
                    : _scene.AddCodePosition(dstCtx.FilePath, dstCtx.Line, dstCtx.Column, dstCtx.LineText, select: true);

                if (srcNode != null && dstNode != null && srcNode.SymbolId != dstNode.SymbolId)
                {
                    _scene.CreateCustomEdge(srcNode.SymbolId, dstNode.SymbolId);
                }
                else if (dstNode != null)
                {
                    _scene.Relayout(dstNode.SymbolId);
                }
            });
        }

        private void CursorSyncTimer_Tick(object sender, EventArgs e)
        {
            if (_isIndexing || !Visible) return;

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var ctx = _vsBridge.GetActiveCursorContext();
                if (ctx == null || string.IsNullOrEmpty(ctx.FilePath)) return;

                // Always track file dwell time for Recent Files HUD
                _scene.RecordFileVisit(ctx.FilePath);

                if (_scene.SyncMode == AtlasSyncMode.Off || _scene.Index.IsEmpty)
                    return;

                if (string.Equals(ctx.FilePath, _lastSyncedFile, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(ctx.Line - _lastSyncedLine) <= 1)
                {
                    return;
                }

                _lastSyncedFile = ctx.FilePath;
                _lastSyncedLine = ctx.Line;

                var sym = _scene.Index.FindSymbolAtCursor(ctx.FilePath, ctx.Line, ctx.WordUnderCursor);
                if (sym != null)
                {
                    var node = _scene.AddSymbol(sym, select: true, runLayout: true);
                    if (node != null && _scene.SyncMode == AtlasSyncMode.SyncCursorWithCalls)
                    {
                        _scene.ExpandCallers(new[] { node.SymbolId });
                        _scene.ExpandCallees(new[] { node.SymbolId });
                    }
                }
            });
        }

        // ═══════════════════════════════════════════════════════════════════
        // Navigation & Inspector Panel Updates
        // ═══════════════════════════════════════════════════════════════════

        private void NavigateHistoryResult(object item)
        {
            if (item is AtlasGraphNode node)
            {
                _canvas.FocusNode(node);
                NavigateToNodeInVs(node);
            }
            else if (item is AtlasGraphEdge edge)
            {
                NavigateToEdgeInVs(edge);
            }
        }

        private void NavigateToNodeInVs(AtlasGraphNode node)
        {
            if (node == null || node.Symbol == null) return;
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                _vsBridge.NavigateToSymbol(node.Symbol);
            });
        }

        private void NavigateToEdgeInVs(AtlasGraphEdge edge)
        {
            if (edge == null) return;
            var src = _scene.GetNode(edge.SourceId);
            var dst = _scene.GetNode(edge.TargetId);
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                _vsBridge.NavigateToEdge(edge, src, dst);
            });
        }

        private void ExecuteSymbolSearch()
        {
            var q = new AtlasSearchQuery
            {
                NameFilter = _txtSearchName.Text,
                FileFilter = _txtSearchFile.Text,
                MaxResults = 300
            };

            if (_cmbSearchKind.SelectedIndex > 0)
            {
                AtlasSymbolKind parsedKind;
                if (Enum.TryParse(_cmbSearchKind.SelectedItem.ToString(), out parsedKind))
                    q.KindFilter = parsedKind;
            }

            int lineVal;
            if (int.TryParse(_txtSearchLine.Text.Trim(), out lineVal) && lineVal > 0)
                q.LineFilter = lineVal;

            var hits = _scene.Index.Search(q);
            _lvSearchResults.BeginUpdate();
            _lvSearchResults.Items.Clear();
            foreach (var sym in hits)
            {
                var lvi = new ListViewItem(sym.DisplayName) { Tag = sym };
                lvi.SubItems.Add(sym.Kind.ToString());
                lvi.SubItems.Add(Path.GetFileName(sym.FilePath ?? "") + (sym.StartLine > 0 ? ":" + sym.StartLine : ""));
                _lvSearchResults.Items.Add(lvi);
            }
            _lvSearchResults.EndUpdate();
            SetStatus("Search found " + hits.Count + " symbol(s).");
        }

        private void AddSelectedSearchSymbol(bool expandCalls)
        {
            if (_lvSearchResults.SelectedItems.Count == 0) return;
            var sym = _lvSearchResults.SelectedItems[0].Tag as AtlasSymbol;
            if (sym == null) return;

            var node = _scene.AddSymbol(sym, select: true, runLayout: true);
            if (node != null)
            {
                if (expandCalls)
                {
                    _scene.ExpandCallers(new[] { node.SymbolId });
                    _scene.ExpandCallees(new[] { node.SymbolId });
                }
                _canvas.FocusNode(node);
            }
        }

        private void RefreshInspectorPanels()
        {
            // 1. Update Symbol tab
            var selNode = _scene.GetPrimarySelectedNode();
            var selEdge = selNode == null ? _scene.GetPrimarySelectedEdge() : null;

            if (selNode != null)
            {
                var s = selNode.Symbol;
                _lblSymHeader.Text = s.DisplayName + " [" + s.Kind + "]";
                _txtSymDetails.Text =
                    "Full Name : " + s.UniqueName + Environment.NewLine +
                    "File      : " + (s.FilePath ?? "-") + ":" + s.StartLine + "-" + s.EndLine + Environment.NewLine +
                    "Lines     : " + s.LineCount + "  |  Callers: " + selNode.TotalCallerCount + "  |  Callees: " + selNode.TotalCalleeCount + Environment.NewLine +
                    "Signature : " + (string.IsNullOrEmpty(s.Signature) ? "-" : s.Signature);
                if (!_txtSymComment.Focused)
                    _txtSymComment.Text = selNode.Comment ?? "";
            }
            else if (selEdge != null)
            {
                var src = _scene.GetNode(selEdge.SourceId);
                var dst = _scene.GetNode(selEdge.TargetId);
                _lblSymHeader.Text = "Edge [" + selEdge.Kind + "]";
                _txtSymDetails.Text =
                    "From      : " + (src != null ? src.Symbol.DisplayName : selEdge.SourceId) + Environment.NewLine +
                    "To        : " + (dst != null ? dst.Symbol.DisplayName : selEdge.TargetId) + Environment.NewLine +
                    "CallOrder : " + (selEdge.CallOrder > 0 ? "#" + selEdge.CallOrder : "-") +
                    "  |  CallSite Line: " + (selEdge.CallSiteLine > 0 ? selEdge.CallSiteLine.ToString() : "-");
                if (!_txtSymComment.Focused)
                    _txtSymComment.Text = selEdge.Comment ?? "";
            }
            else
            {
                _lblSymHeader.Text = "No symbol or edge selected";
                _txtSymDetails.Text = "Nodes on canvas: " + _scene.GetNodes().Count + Environment.NewLine +
                                      "Edges on canvas: " + _scene.GetEdges().Count;
                if (!_txtSymComment.Focused)
                    _txtSymComment.Text = "";
            }

            // 2. Ignored list
            _lbIgnored.BeginUpdate();
            _lbIgnored.Items.Clear();
            foreach (var id in _scene.GetIgnoredSymbolIds()) _lbIgnored.Items.Add(id);
            _lbIgnored.EndUpdate();

            // 3. Bookmarks list
            _lvSchemes.BeginUpdate();
            _lvSchemes.Items.Clear();
            var schemes = _scene.GetAllSchemes();
            for (int i = 0; i < schemes.Count; i++)
            {
                var sc = schemes[i];
                _lvSchemes.Items.Add(string.Format("[{0}] {1} ({2}N / {3}E)", i + 1, sc.Name,
                    sc.NodeIds != null ? sc.NodeIds.Count : 0,
                    sc.EdgeKeys != null ? sc.EdgeKeys.Count : 0));
            }
            _lvSchemes.EndUpdate();
        }

        private void SaveSelectedComment()
        {
            var selNode = _scene.GetPrimarySelectedNode();
            if (selNode != null)
            {
                _scene.SetNodeComment(selNode.SymbolId, _txtSymComment.Text);
                SetStatus("Updated note on " + selNode.Symbol.DisplayName);
                return;
            }
            var selEdge = _scene.GetPrimarySelectedEdge();
            if (selEdge != null)
            {
                _scene.SetEdgeComment(selEdge.Key, _txtSymComment.Text);
                SetStatus("Updated note on edge.");
            }
        }

        private string GetSelectedSchemeName()
        {
            int idx = _lvSchemes.SelectedIndex;
            var schemes = _scene.GetAllSchemes();
            if (idx >= 0 && idx < schemes.Count) return schemes[idx].Name;
            return null;
        }

        private void ShowSelectedSchemeFromList()
        {
            string name = GetSelectedSchemeName();
            if (!string.IsNullOrEmpty(name))
            {
                _scene.ShowScheme(name);
                _canvas.FitToView();
            }
        }

        private void UpdateIndexStatsLabel()
        {
            var s = _scene.Index.Stats;
            _lblIndexStats.Text =
                "Indexed At : " + (s.IndexedAtLocal == DateTime.MinValue ? "-" : s.IndexedAtLocal.ToString("HH:mm:ss")) + "\n" +
                "Projects   : " + s.ProjectCount + "   Files: " + s.FileCount + "\n" +
                "Types      : " + s.TypeCount + "   Functions: " + s.FunctionCount + "\n" +
                "Variables  : " + s.VariableCount + "   Relations: " + s.RelationCount + "\n" +
                "Duration   : " + s.ElapsedMs + " ms (100% Local)";
        }

        // ─── Local File Dialogs (Workspace Save/Load & PNG Export) ────────

        private void SaveWorkspaceDialog()
        {
            using (var dlg = new SaveFileDialog
            {
                Title = "Save Code Atlas Local Workspace",
                Filter = "Code Atlas Workspace (*.json)|*.json",
                FileName = "workspace.json"
            })
            {
                string defaultPath = _scene.CurrentWorkspacePath ?? _scene.GetDefaultWorkspacePath(_txtRootDir.Text.Trim());
                if (!string.IsNullOrEmpty(defaultPath))
                {
                    string dir = Path.GetDirectoryName(defaultPath);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
                }
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    _scene.SaveWorkspace(dlg.FileName);
                }
            }
        }

        private void LoadWorkspaceDialog()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "Load Code Atlas Local Workspace",
                Filter = "Code Atlas Workspace (*.json)|*.json"
            })
            {
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    if (_scene.LoadWorkspace(dlg.FileName))
                        _canvas.FitToView();
                }
            }
        }

        private void ExportPngDialog()
        {
            using (var dlg = new SaveFileDialog
            {
                Title = "Export Code Atlas Graph as PNG",
                Filter = "PNG Image (*.png)|*.png",
                FileName = "code_atlas_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png"
            })
            {
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    _canvas.ExportToPng(dlg.FileName, scale: 2.0f);
                    SetStatus("Exported PNG: " + dlg.FileName);
                }
            }
        }

        // ─── Small UI Helpers ─────────────────────────────────────────────

        private void SetStatus(string text)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)(() => SetStatus(text))); } catch { }
                return;
            }
            _lblStatus.Text = string.Format("{0}   [Nodes: {1}, Edges: {2}]",
                text, _scene.GetNodes().Count, _scene.GetEdges().Count);
        }

        private static Button MakeButton(string text, Color bg, string tooltip)
        {
            var btn = new Button
            {
                Text = text,
                AutoSize = true,
                Height = 26,
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Margin = new Padding(2, 1, 2, 1),
                Padding = new Padding(4, 0, 4, 0),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(72, 76, 92);
            btn.FlatAppearance.BorderSize = 1;
            if (!string.IsNullOrEmpty(tooltip))
            {
                var tt = new ToolTip();
                tt.SetToolTip(btn, tooltip);
            }
            return btn;
        }

        private static ComboBox MakeCombo(string[] items, int width)
        {
            var cb = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = width,
                BackColor = CLR_INPUT,
                ForeColor = CLR_TEXT,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(2, 2, 2, 1)
            };
            cb.Items.AddRange(items);
            return cb;
        }

        private static Label MakeSectionLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = CLR_DIM,
                Font = new Font("Segoe UI Semibold", 8.2f),
                Margin = new Padding(0, 8, 0, 2)
            };
        }

        private static List<string> ParseCsvList(string csv, string[] defaults)
        {
            if (string.IsNullOrWhiteSpace(csv)) return new List<string>(defaults);
            var list = csv.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return list.Count > 0 ? list : new List<string>(defaults);
        }
    }
}

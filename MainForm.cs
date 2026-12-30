using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace FgoTwChaldeaExporter
{
    internal class GuiSettings
    {
        public int ServerIndex { get; set; }
        public int CaptureModeIndex { get; set; }
        public int ModeIndex { get; set; }
        public string OutputDir { get; set; }
        public string CustomLdPlayerDir { get; set; }
        public string CustomReqableExe { get; set; }
        public int InstanceIndex { get; set; }
        public int TimeoutSeconds { get; set; }
        public bool AutoEnterGame { get; set; }
        public bool NoRelaunch { get; set; }

        public GuiSettings()
        {
            CaptureModeIndex = 0;
            AutoEnterGame = true;
            TimeoutSeconds = 300;
        }
    }

    internal class MainForm : Form
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

        [DllImport("shell32.dll")]
        private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr[] apidl, uint dwFlags);

        [DllImport("shell32.dll")]
        private static extern void ILFree(IntPtr pidl);

        private readonly string _exeDir;
        private readonly string _defaultOutputDir;
        private readonly string _settingsPath;
        private readonly ExporterEngine _engine;

        private ToolTip _toolTip;
        private Label _lblReqNote;
        private LinkLabel _lnkLdStatus;
        private LinkLabel _lnkReqStatus;
        private ComboBox _cboServer;
        private ComboBox _cboCaptureMode;
        private ComboBox _cboMode;
        private ComboBox _cboLdVersion;
        private readonly System.Collections.Generic.List<string> _ldVersionPaths = new System.Collections.Generic.List<string>();
        private bool _suppressEvents = false;
        private TextBox _txtOutputDir;
        private Button _btnBrowse;
        private Button _btnResetDir;
        private Button _btnOpenDir;
        private NumericUpDown _numIndex;
        private NumericUpDown _numTimeout;
        private CheckBox _chkAutoEnter;
        private CheckBox _chkNoRelaunch;

        private Button _btnStart;
        private Button _btnCancel;
        private Button _btnSanitizeFile;
        private Button _btnPathSettings;
        private Button _btnRestore;
        private Button _btnCopyLog;
        private Button _btnExportLog;

        private string _customLdPlayerDir = null;
        private string _customReqableExe = null;

        private Label _lblStage;
        private Label _lblPercent;
        private ProgressBar _progressBar;
        private Panel _pnlPrompt;
        private Label _lblPrompt;
        private RichTextBox _rtbLog;

        private volatile bool _isRunning = false;
        private volatile bool _closeAfterStop = false;
        private Thread _workerThread = null;
        private readonly ManualResetEvent _workerDoneEvent = new ManualResetEvent(true);

        public MainForm()
        {
            _exeDir = AppDomain.CurrentDomain.BaseDirectory;
            _defaultOutputDir = Path.Combine(_exeDir, "exports");
            _settingsPath = Path.Combine(_exeDir, "gui_settings.json");
            _engine = new ExporterEngine(_exeDir);
            _engine.OnLog = HandleEngineLog;
            _engine.OnStage = HandleEngineStage;

            InitializeUi();
            LoadGuiSettings();
            PopulateLdPlayerVersionsDropdown();
            RefreshRestoreButtonBadge();
            RefreshEnvironmentStatus(true);
            UpdateIdlePromptForSelectedMode();
            AppendLogUi(LogLevel.Info, "工具已就緒 (" + Program.AppVersion + ")。目前匯出資料夾: " + GetEffectiveOutputDir());
            this.Shown += OnFormShown;
        }

        private void OnFormShown(object sender, EventArgs e)
        {
            if (!_isRunning && _engine.HasPendingRestoreState())
            {
                DialogResult ans = MessageBox.Show(
                    this,
                    "偵測到上次執行異常中斷所留下的 restore_state.json（可能殘留模擬器代理、adb reverse 或系統設定）。\n\n是否要立即自動還原模擬器與代理設定？",
                    "偵測到未還原設定",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (ans == DialogResult.Yes)
                {
                    OnRestoreClick(this, EventArgs.Empty);
                }
            }
        }

        private void InitializeUi()
        {
            this.Text = "FGOChaldeaSync " + Program.AppVersion + " — FGO → Chaldea 資料自動匯出工具";
            this.StartPosition = FormStartPosition.CenterScreen;
            this.ClientSize = new Size(870, 840);
            this.MinimumSize = new Size(790, 720);
            this.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Regular);
            this.BackColor = Color.FromArgb(246, 248, 250);
            this.FormClosing += OnFormClosing;
            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null) this.Icon = appIcon;
            }
            catch { }

            _toolTip = new ToolTip();
            _toolTip.AutoPopDelay = 8000;
            _toolTip.InitialDelay = 300;

            int pad = 14;
            int contentW = this.ClientSize.Width - pad * 2;
            int labelW = 114;
            int fieldX = 130;

            // 0. Prerequisite & Live Environment Detection Bar
            FlowLayoutPanel pnlEnv = new FlowLayoutPanel();
            pnlEnv.Location = new Point(pad, 10);
            pnlEnv.Size = new Size(contentW, 38);
            pnlEnv.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pnlEnv.BackColor = Color.White;
            pnlEnv.BorderStyle = BorderStyle.FixedSingle;
            pnlEnv.FlowDirection = FlowDirection.LeftToRight;
            pnlEnv.WrapContents = false;
            pnlEnv.Padding = new Padding(8, 7, 8, 4);
            this.Controls.Add(pnlEnv);

            _lblReqNote = new Label();
            _lblReqNote.Text = "環境需求（僅支援雷電模擬器；內建代理免裝 Reqable）：";
            _lblReqNote.AutoSize = true;
            _lblReqNote.Margin = new Padding(0, 1, 14, 0);
            _lblReqNote.Font = new Font("Microsoft JhengHei UI", 9f, FontStyle.Bold);
            _lblReqNote.ForeColor = Color.FromArgb(55, 65, 81);
            pnlEnv.Controls.Add(_lblReqNote);

            _lnkLdStatus = new LinkLabel();
            _lnkLdStatus.AutoSize = true;
            _lnkLdStatus.Margin = new Padding(0, 1, 18, 0);
            _lnkLdStatus.Font = new Font("Microsoft JhengHei UI", 9f, FontStyle.Bold);
            _lnkLdStatus.LinkBehavior = LinkBehavior.HoverUnderline;
            _lnkLdStatus.Text = "雷電模擬器：偵測中...";
            _lnkLdStatus.LinkClicked += delegate { OnEnvironmentItemClick(true); };
            pnlEnv.Controls.Add(_lnkLdStatus);

            _lnkReqStatus = new LinkLabel();
            _lnkReqStatus.AutoSize = true;
            _lnkReqStatus.Margin = new Padding(0, 1, 0, 0);
            _lnkReqStatus.Font = new Font("Microsoft JhengHei UI", 9f, FontStyle.Bold);
            _lnkReqStatus.LinkBehavior = LinkBehavior.HoverUnderline;
            _lnkReqStatus.Text = "抓包引擎：內建輕量代理";
            _lnkReqStatus.LinkClicked += delegate { OnEnvironmentItemClick(false); };
            pnlEnv.Controls.Add(_lnkReqStatus);

            // 1. Settings GroupBox
            GroupBox grpSettings = new GroupBox();
            grpSettings.Text = "匯出設定";
            grpSettings.Location = new Point(pad, pnlEnv.Bottom + 8);
            grpSettings.Size = new Size(contentW, 272);
            grpSettings.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            grpSettings.BackColor = Color.White;
            this.Controls.Add(grpSettings);

            // Row 1: Server dropdown
            Label lblServer = new Label();
            lblServer.Text = "遊戲伺服器：";
            lblServer.Location = new Point(14, 28);
            lblServer.Size = new Size(labelW, 24);
            lblServer.TextAlign = ContentAlignment.MiddleLeft;
            grpSettings.Controls.Add(lblServer);

            _cboServer = new ComboBox();
            _cboServer.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboServer.Location = new Point(fieldX, 26);
            _cboServer.Size = new Size(contentW - fieldX - 16, 26);
            _cboServer.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _cboServer.Items.Add("繁中服 (TW) — Google Play / 官網 MyCard APK 自動偵測");
            _cboServer.Items.Add("簡中服 (CN) — com.bilibili.fatego");
            _cboServer.Items.Add("日服 (JP) — com.aniplex.fategrandorder");
            _cboServer.Items.Add("美服 (NA) — com.aniplex.fategrandorder.en");
            _cboServer.Items.Add("韓服 (KR) — com.netmarble.fgok");
            _cboServer.SelectedIndex = 0;
            _cboServer.SelectedIndexChanged += delegate { if (!_suppressEvents) SaveGuiSettings(); };
            grpSettings.Controls.Add(_cboServer);

            // Row 2: Capture engine mode dropdown
            Label lblCaptureMode = new Label();
            lblCaptureMode.Text = "抓包引擎：";
            lblCaptureMode.Location = new Point(14, 63);
            lblCaptureMode.Size = new Size(labelW, 24);
            lblCaptureMode.TextAlign = ContentAlignment.MiddleLeft;
            grpSettings.Controls.Add(lblCaptureMode);

            _cboCaptureMode = new ComboBox();
            _cboCaptureMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboCaptureMode.Location = new Point(fieldX, 61);
            _cboCaptureMode.Size = new Size(contentW - fieldX - 16, 26);
            _cboCaptureMode.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _cboCaptureMode.Items.Add("內建輕量代理（推薦）— 免裝 Reqable、走 adb reverse 免防火牆、私鑰純記憶體");
            _cboCaptureMode.Items.Add("Reqable 備援模式 — 透過本機 Reqable 抓包（需另安裝 Reqable）");
            _cboCaptureMode.SelectedIndex = 0;
            _cboCaptureMode.SelectedIndexChanged += OnCaptureModeSelectedIndexChanged;
            grpSettings.Controls.Add(_cboCaptureMode);

            // Row 3: Export mode dropdown
            Label lblMode = new Label();
            lblMode.Text = "匯出模式：";
            lblMode.Location = new Point(14, 98);
            lblMode.Size = new Size(labelW, 24);
            lblMode.TextAlign = ContentAlignment.MiddleLeft;
            grpSettings.Controls.Add(lblMode);

            _cboMode = new ComboBox();
            _cboMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboMode.Location = new Point(fieldX, 96);
            _cboMode.Size = new Size(contentW - fieldX - 16, 26);
            _cboMode.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _cboMode.Items.Add("去敏模式（推薦）— 剔除帳號識別／憑證資訊，僅輸出乾淨 JSON");
            _cboMode.Items.Add("完整模式（含帳號憑證，切勿外傳）— 輸出原始抓包 (.txt) 與解碼 JSON (.json)");
            _cboMode.SelectedIndex = 0;
            _cboMode.SelectedIndexChanged += OnModeSelectedIndexChanged;
            grpSettings.Controls.Add(_cboMode);

            // Row 4: LDPlayer version dropdown (auto-detect + selectable switch)
            Label lblLdVer = new Label();
            lblLdVer.Text = "雷電版本：";
            lblLdVer.Location = new Point(14, 133);
            lblLdVer.Size = new Size(labelW, 24);
            lblLdVer.TextAlign = ContentAlignment.MiddleLeft;
            grpSettings.Controls.Add(lblLdVer);

            _cboLdVersion = new ComboBox();
            _cboLdVersion.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboLdVersion.Location = new Point(fieldX, 131);
            _cboLdVersion.Size = new Size(contentW - fieldX - 16, 26);
            _cboLdVersion.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _cboLdVersion.SelectedIndexChanged += OnLdVersionSelectedIndexChanged;
            grpSettings.Controls.Add(_cboLdVersion);

            // Row 5: Export folder
            Label lblDir = new Label();
            lblDir.Text = "匯出資料夾：";
            lblDir.Location = new Point(14, 168);
            lblDir.Size = new Size(labelW, 24);
            lblDir.TextAlign = ContentAlignment.MiddleLeft;
            grpSettings.Controls.Add(lblDir);

            int btnW1 = 80;
            int btnW2 = 64;
            int btnW3 = 108;
            int dirRightBtnsW = btnW1 + btnW2 + btnW3 + 12;

            _txtOutputDir = new TextBox();
            _txtOutputDir.Location = new Point(fieldX, 166);
            _txtOutputDir.Size = new Size(contentW - fieldX - 16 - dirRightBtnsW - 8, 25);
            _txtOutputDir.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _txtOutputDir.Text = _defaultOutputDir;
            _txtOutputDir.Leave += delegate { SaveGuiSettings(); };
            grpSettings.Controls.Add(_txtOutputDir);

            _btnBrowse = new Button();
            _btnBrowse.Text = "瀏覽...";
            _btnBrowse.Location = new Point(contentW - 16 - dirRightBtnsW, 164);
            _btnBrowse.Size = new Size(btnW1, 28);
            _btnBrowse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnBrowse.Click += OnBrowseOutputDir;
            grpSettings.Controls.Add(_btnBrowse);

            _btnResetDir = new Button();
            _btnResetDir.Text = "預設";
            _btnResetDir.Location = new Point(_btnBrowse.Right + 6, 164);
            _btnResetDir.Size = new Size(btnW2, 28);
            _btnResetDir.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnResetDir.Click += OnResetOutputDir;
            grpSettings.Controls.Add(_btnResetDir);

            _btnOpenDir = new Button();
            _btnOpenDir.Text = "開啟資料夾";
            _btnOpenDir.Location = new Point(_btnResetDir.Right + 6, 164);
            _btnOpenDir.Size = new Size(btnW3, 28);
            _btnOpenDir.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnOpenDir.Click += OnOpenOutputDir;
            grpSettings.Controls.Add(_btnOpenDir);

            // Row 6: Instance index, Timeout, NoRelaunch (high-DPI friendly widths)
            Label lblIndex = new Label();
            lblIndex.Text = "多開模擬器編號：";
            lblIndex.Location = new Point(14, 204);
            lblIndex.AutoSize = true;
            grpSettings.Controls.Add(lblIndex);

            _numIndex = new NumericUpDown();
            _numIndex.Location = new Point(146, 201);
            _numIndex.Size = new Size(58, 25);
            _numIndex.Minimum = 0;
            _numIndex.Maximum = 20;
            _numIndex.Value = 0;
            _numIndex.ValueChanged += delegate { if (!_suppressEvents) SaveGuiSettings(); };
            grpSettings.Controls.Add(_numIndex);

            string idxTip = "對應雷電多開器的模擬器編號（0 為預設第 1 個模擬器；若無多開維持 0 即可）。";
            _toolTip.SetToolTip(lblIndex, idxTip);
            _toolTip.SetToolTip(_numIndex, idxTip);

            Label lblTimeout = new Label();
            lblTimeout.Text = "等待登入逾時(秒)：";
            lblTimeout.Location = new Point(_numIndex.Right + 22, 204);
            lblTimeout.AutoSize = true;
            grpSettings.Controls.Add(lblTimeout);

            _numTimeout = new NumericUpDown();
            _numTimeout.Location = new Point(372, 201);
            _numTimeout.Size = new Size(72, 25);
            _numTimeout.Minimum = 60;
            _numTimeout.Maximum = 900;
            _numTimeout.Increment = 30;
            _numTimeout.Value = 300;
            _numTimeout.ValueChanged += delegate { if (!_suppressEvents) SaveGuiSettings(); };
            grpSettings.Controls.Add(_numTimeout);

            _chkNoRelaunch = new CheckBox();
            _chkNoRelaunch.Text = "還原設定後不重啟模擬器";
            _chkNoRelaunch.Location = new Point(_numTimeout.Right + 24, 202);
            _chkNoRelaunch.AutoSize = true;
            _chkNoRelaunch.Checked = false;
            _chkNoRelaunch.CheckedChanged += delegate { if (!_suppressEvents) SaveGuiSettings(); };
            grpSettings.Controls.Add(_chkNoRelaunch);

            // Row 7: Auto-enter game checkbox
            _chkAutoEnter = new CheckBox();
            _chkAutoEnter.Text = "全自動模式：開啟遊戲後自動偵測畫面點擊進入（支援片頭與標題畫面；遇登入視窗自動暫停）";
            _chkAutoEnter.Location = new Point(14, 236);
            _chkAutoEnter.Size = new Size(contentW - 28, 24);
            _chkAutoEnter.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _chkAutoEnter.Checked = true;
            _chkAutoEnter.CheckedChanged += delegate { if (!_suppressEvents) SaveGuiSettings(); };
            grpSettings.Controls.Add(_chkAutoEnter);
            _toolTip.SetToolTip(_chkAutoEnter, "勾選後程式會透過畫面分析自動點擊安全區域進入遊戲（避開載入畫面與底部按鈕），無須手動操作；取消勾選則改為手動點擊進入。");

            // 2. Action Buttons Row (high-DPI friendly widths)
            int btnRowY = grpSettings.Bottom + 12;

            _btnStart = new Button();
            _btnStart.Text = "開始匯出";
            _btnStart.Location = new Point(pad, btnRowY);
            _btnStart.Size = new Size(138, 38);
            _btnStart.Font = new Font("Microsoft JhengHei UI", 10.5f, FontStyle.Bold);
            _btnStart.BackColor = Color.FromArgb(25, 118, 210);
            _btnStart.ForeColor = Color.White;
            _btnStart.FlatStyle = FlatStyle.Flat;
            _btnStart.FlatAppearance.BorderSize = 0;
            _btnStart.Cursor = Cursors.Hand;
            _btnStart.Click += OnStartClick;
            this.Controls.Add(_btnStart);

            _btnCancel = new Button();
            _btnCancel.Text = "停止並還原";
            _btnCancel.Location = new Point(_btnStart.Right + 10, btnRowY);
            _btnCancel.Size = new Size(118, 38);
            _btnCancel.Enabled = false;
            _btnCancel.BackColor = Color.FromArgb(229, 57, 53);
            _btnCancel.ForeColor = Color.White;
            _btnCancel.FlatStyle = FlatStyle.Flat;
            _btnCancel.FlatAppearance.BorderSize = 0;
            _btnCancel.Cursor = Cursors.Hand;
            _btnCancel.Click += OnCancelClick;
            this.Controls.Add(_btnCancel);

            _btnSanitizeFile = new Button();
            _btnSanitizeFile.Text = "離線去敏既有檔案...";
            _btnSanitizeFile.Location = new Point(_btnCancel.Right + 14, btnRowY + 3);
            _btnSanitizeFile.Size = new Size(162, 32);
            _btnSanitizeFile.Click += OnSanitizeExistingFileClick;
            this.Controls.Add(_btnSanitizeFile);

            _btnPathSettings = new Button();
            _btnPathSettings.Text = "程式路徑設定...";
            _btnPathSettings.Location = new Point(_btnSanitizeFile.Right + 8, btnRowY + 3);
            _btnPathSettings.Size = new Size(136, 32);
            _btnPathSettings.Click += OnPathSettingsClick;
            this.Controls.Add(_btnPathSettings);

            _btnRestore = new Button();
            _btnRestore.Text = "手動還原設定";
            _btnRestore.Location = new Point(this.ClientSize.Width - pad - 134, btnRowY + 3);
            _btnRestore.Size = new Size(134, 32);
            _btnRestore.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnRestore.Click += OnRestoreClick;
            this.Controls.Add(_btnRestore);

            // 3. Progress & Manual-Step Prompt GroupBox
            GroupBox grpProgress = new GroupBox();
            grpProgress.Text = "目前執行進度與操作提示";
            grpProgress.Location = new Point(pad, btnRowY + 48);
            grpProgress.Size = new Size(contentW, 138);
            grpProgress.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            grpProgress.BackColor = Color.White;
            this.Controls.Add(grpProgress);

            _lblStage = new Label();
            _lblStage.Text = "待命";
            _lblStage.Font = new Font("Microsoft JhengHei UI", 10f, FontStyle.Bold);
            _lblStage.ForeColor = Color.FromArgb(33, 37, 41);
            _lblStage.Location = new Point(14, 24);
            _lblStage.Size = new Size(contentW - 86, 22);
            _lblStage.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            grpProgress.Controls.Add(_lblStage);

            _lblPercent = new Label();
            _lblPercent.Text = "0%";
            _lblPercent.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold);
            _lblPercent.ForeColor = Color.FromArgb(25, 118, 210);
            _lblPercent.TextAlign = ContentAlignment.MiddleRight;
            _lblPercent.Location = new Point(contentW - 68, 24);
            _lblPercent.Size = new Size(52, 22);
            _lblPercent.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            grpProgress.Controls.Add(_lblPercent);

            _progressBar = new ProgressBar();
            _progressBar.Location = new Point(14, 50);
            _progressBar.Size = new Size(contentW - 28, 16);
            _progressBar.Minimum = 0;
            _progressBar.Maximum = 100;
            _progressBar.Value = 0;
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            grpProgress.Controls.Add(_progressBar);

            _pnlPrompt = new Panel();
            _pnlPrompt.Location = new Point(14, 74);
            _pnlPrompt.Size = new Size(contentW - 28, 52);
            _pnlPrompt.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _pnlPrompt.BorderStyle = BorderStyle.FixedSingle;
            grpProgress.Controls.Add(_pnlPrompt);

            _lblPrompt = new Label();
            _lblPrompt.Dock = DockStyle.Fill;
            _lblPrompt.Padding = new Padding(10, 6, 10, 6);
            _lblPrompt.TextAlign = ContentAlignment.MiddleLeft;
            _lblPrompt.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Regular);
            _pnlPrompt.Controls.Add(_lblPrompt);

            ApplyPromptStyle(
                "※ 目前使用「內建輕量代理」（僅需雷電模擬器 9 / 14，免裝 Reqable、免防火牆）。選好伺服器與資料夾後按「開始匯出」即可全自動執行。",
                PromptLevel.Info);

            // 4. Detailed Log GroupBox + Sanitized Diagnostic Log Buttons
            int footerH = 30;
            GroupBox grpLog = new GroupBox();
            grpLog.Text = "詳細執行紀錄（自動保留最近 5 份於 logs/）";
            grpLog.Location = new Point(pad, grpProgress.Bottom + 10);
            grpLog.Size = new Size(contentW, this.ClientSize.Height - grpProgress.Bottom - footerH - 18);
            grpLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            grpLog.BackColor = Color.White;
            this.Controls.Add(grpLog);

            _btnExportLog = new Button();
            _btnExportLog.Text = "匯出排錯檔...";
            _btnExportLog.Font = new Font("Microsoft JhengHei UI", 8.5f, FontStyle.Regular);
            _btnExportLog.Size = new Size(106, 24);
            _btnExportLog.Location = new Point(grpLog.ClientSize.Width - 116, 16);
            _btnExportLog.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnExportLog.Click += OnExportDiagnosticLogClick;
            grpLog.Controls.Add(_btnExportLog);

            _btnCopyLog = new Button();
            _btnCopyLog.Text = "複製去敏紀錄";
            _btnCopyLog.Font = new Font("Microsoft JhengHei UI", 8.5f, FontStyle.Regular);
            _btnCopyLog.Size = new Size(106, 24);
            _btnCopyLog.Location = new Point(_btnExportLog.Left - 112, 16);
            _btnCopyLog.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnCopyLog.Click += OnCopyDiagnosticLogClick;
            grpLog.Controls.Add(_btnCopyLog);

            _rtbLog = new RichTextBox();
            _rtbLog.ReadOnly = true;
            _rtbLog.BorderStyle = BorderStyle.None;
            _rtbLog.BackColor = Color.FromArgb(24, 26, 31);
            _rtbLog.ForeColor = Color.FromArgb(224, 228, 234);
            _rtbLog.Font = new Font("Consolas", 9.5f, FontStyle.Regular);
            _rtbLog.Location = new Point(10, 44);
            _rtbLog.Size = new Size(grpLog.ClientSize.Width - 20, grpLog.ClientSize.Height - 54);
            _rtbLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _rtbLog.WordWrap = true;
            grpLog.Controls.Add(_rtbLog);

            // 5. Footer Bar (Version, Author, GitHub Latest Release Link)
            FlowLayoutPanel pnlFooter = new FlowLayoutPanel();
            pnlFooter.Location = new Point(pad, this.ClientSize.Height - footerH - 4);
            pnlFooter.Size = new Size(contentW, footerH);
            pnlFooter.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            pnlFooter.BackColor = Color.Transparent;
            pnlFooter.FlowDirection = FlowDirection.LeftToRight;
            pnlFooter.WrapContents = false;
            pnlFooter.Padding = new Padding(0, 5, 0, 0);
            this.Controls.Add(pnlFooter);

            Label lblAbout = new Label();
            lblAbout.Text = string.Format("版本：{0}  ｜  作者：{1}  ｜  官方最新版：", Program.AppVersion, Program.AuthorName);
            lblAbout.AutoSize = true;
            lblAbout.Margin = new Padding(0, 0, 0, 0);
            lblAbout.Font = new Font("Microsoft JhengHei UI", 9f, FontStyle.Regular);
            lblAbout.ForeColor = Color.FromArgb(90, 98, 110);
            pnlFooter.Controls.Add(lblAbout);

            LinkLabel lnkGitHub = new LinkLabel();
            lnkGitHub.Text = Program.GitHubReleasesUrl;
            lnkGitHub.AutoSize = true;
            lnkGitHub.Margin = new Padding(0, 0, 0, 0);
            lnkGitHub.Font = new Font("Microsoft JhengHei UI", 9f, FontStyle.Regular);
            lnkGitHub.LinkColor = Color.FromArgb(25, 118, 210);
            lnkGitHub.ActiveLinkColor = Color.FromArgb(13, 71, 161);
            lnkGitHub.LinkClicked += delegate
            {
                OpenUrlInBrowser(Program.GitHubReleasesUrl);
            };
            pnlFooter.Controls.Add(lnkGitHub);
        }

        private void OnCaptureModeSelectedIndexChanged(object sender, EventArgs e)
        {
            if (_suppressEvents) return;
            SaveGuiSettings();
            RefreshEnvironmentStatus(false);
            if (!_isRunning)
            {
                UpdateIdlePromptForSelectedMode();
            }
        }

        private void OnLdVersionSelectedIndexChanged(object sender, EventArgs e)
        {
            if (_suppressEvents) return;
            int idx = _cboLdVersion.SelectedIndex;
            if (idx <= 0 || idx >= _ldVersionPaths.Count)
            {
                _customLdPlayerDir = null;
            }
            else
            {
                _customLdPlayerDir = _ldVersionPaths[idx];
            }
            SaveGuiSettings();
            RefreshEnvironmentStatus(false);
        }

        private void PopulateLdPlayerVersionsDropdown()
        {
            _suppressEvents = true;
            try
            {
                _cboLdVersion.Items.Clear();
                _ldVersionPaths.Clear();

                _cboLdVersion.Items.Add("自動偵測（優先使用目前執行中的模擬器）");
                _ldVersionPaths.Add(null);

                System.Collections.Generic.List<string> allDirs = ExporterEngine.FindAllLdPlayerDirs();
                if (!string.IsNullOrEmpty(_customLdPlayerDir) && Directory.Exists(_customLdPlayerDir))
                {
                    bool exists = false;
                    for (int i = 0; i < allDirs.Count; i++)
                    {
                        if (allDirs[i].Equals(_customLdPlayerDir, StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (!exists) allDirs.Add(_customLdPlayerDir);
                }

                int selectIdx = 0;
                for (int i = 0; i < allDirs.Count; i++)
                {
                    string dir = allDirs[i];
                    string folderName = Path.GetFileName(dir.TrimEnd('\\', '/'));
                    _cboLdVersion.Items.Add(folderName + " — " + dir);
                    _ldVersionPaths.Add(dir);
                    if (!string.IsNullOrEmpty(_customLdPlayerDir) &&
                        dir.Equals(_customLdPlayerDir, StringComparison.OrdinalIgnoreCase))
                    {
                        selectIdx = i + 1;
                    }
                }
                _cboLdVersion.SelectedIndex = selectIdx;
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        private void OnCopyDiagnosticLogClick(object sender, EventArgs e)
        {
            try
            {
                string sanitized = ExporterEngine.SanitizeDiagnosticText(_rtbLog.Text);
                if (string.IsNullOrEmpty(sanitized.Trim()))
                {
                    MessageBox.Show(this, "目前尚無執行紀錄可複製。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Clipboard.SetText(sanitized);
                MessageBox.Show(this, "已複製去敏後的排錯紀錄至剪貼簿（已自動遮罩本機使用者路徑，且不含任何帳號憑證）。", "複製成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "複製失敗: " + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnExportDiagnosticLogClick(object sender, EventArgs e)
        {
            string sanitized = ExporterEngine.SanitizeDiagnosticText(_rtbLog.Text);
            if (string.IsNullOrEmpty(sanitized.Trim()))
            {
                MessageBox.Show(this, "目前尚無執行紀錄可匯出。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "匯出去敏排錯紀錄";
                sfd.Filter = "排錯紀錄檔 (*.log;*.txt)|*.log;*.txt|所有檔案 (*.*)|*.*";
                sfd.FileName = "FGOChaldeaSync_diag_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log";
                if (sfd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(sfd.FileName))
                {
                    try
                    {
                        File.WriteAllText(sfd.FileName, sanitized, new UTF8Encoding(false));
                        MessageBox.Show(this, "已匯出去敏排錯紀錄（已遮罩本機使用者路徑，不含帳號憑證）：\n" + sfd.FileName, "匯出完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, "匯出失敗: " + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private void OnModeSelectedIndexChanged(object sender, EventArgs e)
        {
            if (_suppressEvents) return;
            SaveGuiSettings();
            if (!_isRunning)
            {
                UpdateIdlePromptForSelectedMode();
            }
        }

        private void UpdateIdlePromptForSelectedMode()
        {
            bool useBuiltIn = (_cboCaptureMode.SelectedIndex == 0);
            if (_cboMode.SelectedIndex != 0)
            {
                ApplyPromptStyle(
                    "⚠ 安全警告：完整模式會包含 userId / usk / authKey / secretKey 等帳號驗證資訊，匯出檔案切勿任意外傳給第三方，否則造成損失後果自負！",
                    PromptLevel.Warning);
            }
            else if (useBuiltIn)
            {
                ApplyPromptStyle(
                    "※ 目前使用「內建輕量代理」（僅需雷電模擬器 9 / 14，免裝 Reqable、免防火牆）。選好伺服器與資料夾後按「開始匯出」即可全自動執行。",
                    PromptLevel.Info);
            }
            else
            {
                ApplyPromptStyle(
                    "※ 目前使用「Reqable 備援模式」（需安裝雷電模擬器 + Reqable）。請確認 Reqable 處於關閉狀態後按「開始匯出」。",
                    PromptLevel.Info);
            }
        }

        private void OnBrowseOutputDir(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "請選擇 Chaldea 匯出檔案的儲存資料夾";
                dlg.ShowNewFolderButton = true;
                string cur = _txtOutputDir.Text.Trim();
                if (!string.IsNullOrEmpty(cur) && Directory.Exists(cur))
                {
                    dlg.SelectedPath = cur;
                }
                else
                {
                    dlg.SelectedPath = _exeDir;
                }

                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                {
                    _txtOutputDir.Text = NormalizePath(dlg.SelectedPath);
                    SaveGuiSettings();
                    AppendLogUi(LogLevel.Info, "已更改匯出資料夾: " + GetEffectiveOutputDir());
                }
            }
        }

        private void OnResetOutputDir(object sender, EventArgs e)
        {
            _txtOutputDir.Text = _defaultOutputDir;
            SaveGuiSettings();
            AppendLogUi(LogLevel.Info, "已重設為預設匯出資料夾: " + _defaultOutputDir);
        }

        private void OnOpenOutputDir(object sender, EventArgs e)
        {
            string dir = GetEffectiveOutputDir();
            try
            {
                Directory.CreateDirectory(dir);
                OpenInExplorer(null, dir);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "無法開啟資料夾: " + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnStartClick(object sender, EventArgs e)
        {
            if (_isRunning) return;

            string outputDir = GetEffectiveOutputDir();
            try
            {
                Directory.CreateDirectory(outputDir);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "無法建立匯出資料夾：\n" + outputDir + "\n\n" + ex.Message, "資料夾錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _txtOutputDir.Text = outputDir;

            bool useBuiltIn = (_cboCaptureMode.SelectedIndex == 0);

            // Verify LDPlayer (and Reqable only when Reqable legacy mode is selected)
            string detectedLd = ExporterEngine.FindLdPlayerDir(_customLdPlayerDir);
            if (string.IsNullOrEmpty(detectedLd))
            {
                detectedLd = ShowMissingProgramDialog(true);
                PopulateLdPlayerVersionsDropdown();
                RefreshEnvironmentStatus(false);
                if (string.IsNullOrEmpty(detectedLd))
                {
                    return;
                }
            }

            string detectedReqable = null;
            if (!useBuiltIn)
            {
                detectedReqable = ExporterEngine.FindReqableExe(_customReqableExe);
                if (string.IsNullOrEmpty(detectedReqable))
                {
                    detectedReqable = ShowMissingProgramDialog(false);
                    RefreshEnvironmentStatus(false);
                    if (string.IsNullOrEmpty(detectedReqable))
                    {
                        return;
                    }
                }
            }

            RefreshEnvironmentStatus(false);
            SaveGuiSettings();

            bool isFullMode = (_cboMode.SelectedIndex != 0);
            if (isFullMode)
            {
                DialogResult warnAns = MessageBox.Show(
                    this,
                    "【安全警告：完整模式】\n\n" +
                    "完整模式匯出的原始抓包 (.txt) 與解碼 JSON (.json) 包含帳號登入驗證資訊（如 userId、usk、authKey、secretKey 等）。\n\n" +
                    "切勿將匯出檔案任意外傳給第三方或上傳至公開平台！\n" +
                    "若因外傳造成帳號遭盜用或任何損失，後果自負。\n\n" +
                    "（若僅需匯入 Chaldea，建議改選「去敏模式」。）\n\n" +
                    "確定要以「完整模式」繼續匯出嗎？",
                    "完整模式安全警告",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (warnAns != DialogResult.Yes)
                {
                    return;
                }
            }

            ExporterOptions opts = new ExporterOptions();
            opts.Server = (FgoServer)Math.Max(0, _cboServer.SelectedIndex);
            opts.CaptureMode = useBuiltIn ? CaptureEngineMode.BuiltInProxy : CaptureEngineMode.ReqableLegacy;
            opts.LdPlayerDir = detectedLd;
            opts.ReqableExe = detectedReqable;
            opts.Sanitize = (_cboMode.SelectedIndex == 0);
            opts.OutputDir = outputDir;
            opts.InstanceIndex = (int)_numIndex.Value;
            opts.TimeoutSeconds = (int)_numTimeout.Value;
            opts.AutoEnterGame = _chkAutoEnter.Checked;
            opts.NoRelaunch = _chkNoRelaunch.Checked;

            _rtbLog.Clear();
            SetRunningState(true);
            _workerDoneEvent.Reset();

            _workerThread = new Thread(delegate()
            {
                ExportResult res = null;
                try
                {
                    res = _engine.RunExportFlow(opts);
                }
                finally
                {
                    _isRunning = false;
                    _workerDoneEvent.Set();
                }

                BeginInvokeSafe(delegate()
                {
                    FinishWorkerOnUi(delegate()
                    {
                        if (res != null && res.Success)
                        {
                            string mainFile = opts.Sanitize ? res.JsonLatestFile : res.RawLatestFile;
                            string securityNotice = opts.Sanitize
                                ? "【安全提醒】雖然已剔除帳號驗證資訊，仍請妥善保管匯出檔案、切勿任意外傳給第三方；如因外傳造成任何資料外洩或損失，後果自負！"
                                : "【嚴正警告】完整模式檔案包含帳號登入驗證資訊（authKey / usk / userId 等），切勿任意外傳給第三方；如因外傳造成帳號遺失或任何損失，後果自負！";
                            DialogResult openAsk = MessageBox.Show(
                                this,
                                string.Format(
                                    "匯出完成且所有模擬器／代理設定已自動還原！\n\n" +
                                    "從者／禮裝：{0} 筆\n道具種類：{1} 種\n圖鑑紀錄：{2} 筆\n指令紋章：{3} 筆\n關卡進度：{4} 筆\n" +
                                    "{5}\n主要匯出檔案：\n{6}\n\n{7}\n\n要立即開啟匯出資料夾嗎？",
                                    res.ServantCount,
                                    res.ItemCount,
                                    res.CollectionCount,
                                    res.CommandCodeCount,
                                    res.QuestCount,
                                    opts.Sanitize ? ("已剔除敏感欄位：" + res.RemovedSensitiveCount + " 處（未寫出原始抓包檔）\n") : "",
                                    mainFile,
                                    securityNotice),
                                "匯出完成",
                                MessageBoxButtons.YesNo,
                                opts.Sanitize ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                            if (openAsk == DialogResult.Yes)
                            {
                                OpenInExplorer(mainFile, outputDir);
                            }
                        }
                    });
                });
            });
            _workerThread.IsBackground = false;
            _workerThread.Start();
        }

        private void OnCancelClick(object sender, EventArgs e)
        {
            if (!_isRunning) return;
            _btnCancel.Enabled = false;
            _btnCancel.Text = "正在還原...";
            ApplyPromptStyle("正在中斷流程並自動還原模擬器、憑證與代理設定，請稍候...", PromptLevel.Warning);
            _engine.RequestCancel();
        }

        private void OnSanitizeExistingFileClick(object sender, EventArgs e)
        {
            if (_isRunning) return;

            string outputDir = GetEffectiveOutputDir();
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "選擇要離線去敏的 FGO topLogin 檔案";
                dlg.Filter = "FGO topLogin 檔案 (*.json;*.txt)|*.json;*.txt|所有檔案 (*.*)|*.*";
                if (Directory.Exists(outputDir))
                {
                    dlg.InitialDirectory = outputDir;
                }

                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                string inputPath = dlg.FileName;
                _rtbLog.Clear();
                SetRunningState(true);
                _workerDoneEvent.Reset();

                _workerThread = new Thread(delegate()
                {
                    ExportResult res = null;
                    try
                    {
                        res = _engine.RunSanitizeExistingFile(inputPath, outputDir);
                    }
                    finally
                    {
                        _isRunning = false;
                        _workerDoneEvent.Set();
                    }

                    BeginInvokeSafe(delegate()
                    {
                        FinishWorkerOnUi(delegate()
                        {
                            if (res != null && res.Success)
                            {
                                DialogResult openAsk = MessageBox.Show(
                                    this,
                                    string.Format(
                                        "離線去敏完成！\n\n已剔除敏感欄位：{0} 處\n從者／禮裝：{1} 筆｜道具：{2} 種\n\n輸出檔案：\n{3}\n\n" +
                                        "【安全提醒】請妥善保管匯出檔案、切勿任意外傳給第三方；如因外傳造成任何資料外洩或損失，後果自負！\n\n要立即開啟所在資料夾嗎？",
                                        res.RemovedSensitiveCount,
                                        res.ServantCount,
                                        res.ItemCount,
                                        res.JsonLatestFile),
                                    "去敏完成",
                                    MessageBoxButtons.YesNo,
                                    MessageBoxIcon.Information);
                                if (openAsk == DialogResult.Yes)
                                {
                                    OpenInExplorer(res.JsonLatestFile, outputDir);
                                }
                            }
                        });
                    });
                });
                _workerThread.IsBackground = false;
                _workerThread.Start();
            }
        }

        private void OnPathSettingsClick(object sender, EventArgs e)
        {
            if (_isRunning) return;

            using (Form dlg = new Form())
            {
                dlg.Text = "程式路徑設定（雷電模擬器 / Reqable）";
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ClientSize = new Size(640, 232);
                dlg.Font = this.Font;

                string autoLd = ExporterEngine.FindLdPlayerDir(_customLdPlayerDir) ?? "";
                string autoReq = ExporterEngine.FindReqableExe(_customReqableExe) ?? "";

                Label lbl1 = new Label();
                lbl1.Text = "雷電模擬器資料夾（含 ldconsole.exe）：";
                lbl1.Location = new Point(16, 14);
                lbl1.AutoSize = true;
                dlg.Controls.Add(lbl1);

                LinkLabel lnkLdDl = new LinkLabel();
                lnkLdDl.Text = "官網下載 (" + Program.LdPlayerDownloadUrl + ")";
                lnkLdDl.Location = new Point(350, 14);
                lnkLdDl.AutoSize = true;
                lnkLdDl.LinkClicked += delegate { OpenUrlInBrowser(Program.LdPlayerDownloadUrl); };
                dlg.Controls.Add(lnkLdDl);

                TextBox txtLd = new TextBox();
                txtLd.Location = new Point(16, 40);
                txtLd.Size = new Size(515, 25);
                txtLd.Text = string.IsNullOrEmpty(_customLdPlayerDir) ? autoLd : _customLdPlayerDir;
                dlg.Controls.Add(txtLd);

                Button btnLd = new Button();
                btnLd.Text = "瀏覽...";
                btnLd.Location = new Point(540, 38);
                btnLd.Size = new Size(84, 28);
                btnLd.Click += delegate
                {
                    using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                    {
                        fbd.Description = "選擇雷電模擬器資料夾（內含 ldconsole.exe）";
                        if (Directory.Exists(txtLd.Text)) fbd.SelectedPath = txtLd.Text;
                        if (fbd.ShowDialog(dlg) == DialogResult.OK) txtLd.Text = NormalizePath(fbd.SelectedPath);
                    }
                };
                dlg.Controls.Add(btnLd);

                Label lbl2 = new Label();
                lbl2.Text = "Reqable 執行檔 (Reqable.exe)：";
                lbl2.Location = new Point(16, 82);
                lbl2.AutoSize = true;
                dlg.Controls.Add(lbl2);

                LinkLabel lnkReqDl = new LinkLabel();
                lnkReqDl.Text = "官網下載 (" + Program.ReqableDownloadUrl + ")";
                lnkReqDl.Location = new Point(350, 82);
                lnkReqDl.AutoSize = true;
                lnkReqDl.LinkClicked += delegate { OpenUrlInBrowser(Program.ReqableDownloadUrl); };
                dlg.Controls.Add(lnkReqDl);

                TextBox txtReq = new TextBox();
                txtReq.Location = new Point(16, 108);
                txtReq.Size = new Size(515, 25);
                txtReq.Text = string.IsNullOrEmpty(_customReqableExe) ? autoReq : _customReqableExe;
                dlg.Controls.Add(txtReq);

                Button btnReq = new Button();
                btnReq.Text = "瀏覽...";
                btnReq.Location = new Point(540, 106);
                btnReq.Size = new Size(84, 28);
                btnReq.Click += delegate
                {
                    using (OpenFileDialog ofd = new OpenFileDialog())
                    {
                        ofd.Title = "選擇 Reqable.exe";
                        ofd.Filter = "Reqable.exe|Reqable.exe|執行檔 (*.exe)|*.exe";
                        if (File.Exists(txtReq.Text)) ofd.InitialDirectory = Path.GetDirectoryName(txtReq.Text);
                        if (ofd.ShowDialog(dlg) == DialogResult.OK) txtReq.Text = NormalizePath(ofd.FileName);
                    }
                };
                dlg.Controls.Add(btnReq);

                Label lblHint = new Label();
                lblHint.Text = "※ 預設內建代理僅需雷電模擬器 (LDPlayer 9 / 14)；Reqable 僅在切換「Reqable 備援模式」時才需要。留空將自動偵測。";
                lblHint.Location = new Point(16, 146);
                lblHint.AutoSize = true;
                lblHint.ForeColor = Color.FromArgb(90, 98, 110);
                dlg.Controls.Add(lblHint);

                Button btnAuto = new Button();
                btnAuto.Text = "恢復自動偵測";
                btnAuto.Location = new Point(16, 182);
                btnAuto.Size = new Size(120, 32);
                btnAuto.Click += delegate
                {
                    txtLd.Text = ExporterEngine.FindLdPlayerDir(null) ?? "";
                    txtReq.Text = ExporterEngine.FindReqableExe(null) ?? "";
                };
                dlg.Controls.Add(btnAuto);

                Button btnOk = new Button();
                btnOk.Text = "儲存";
                btnOk.Location = new Point(444, 182);
                btnOk.Size = new Size(86, 32);
                btnOk.DialogResult = DialogResult.OK;
                dlg.Controls.Add(btnOk);

                Button btnCancel = new Button();
                btnCancel.Text = "取消";
                btnCancel.Location = new Point(538, 182);
                btnCancel.Size = new Size(86, 32);
                btnCancel.DialogResult = DialogResult.Cancel;
                dlg.Controls.Add(btnCancel);

                dlg.AcceptButton = btnOk;
                dlg.CancelButton = btnCancel;

                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _customLdPlayerDir = string.IsNullOrEmpty(txtLd.Text.Trim()) ? null : NormalizePath(txtLd.Text.Trim());
                    _customReqableExe = string.IsNullOrEmpty(txtReq.Text.Trim()) ? null : NormalizePath(txtReq.Text.Trim());
                    SaveGuiSettings();
                    PopulateLdPlayerVersionsDropdown();
                    RefreshEnvironmentStatus(false);
                    AppendLogUi(LogLevel.Info, "已更新程式路徑設定：LDPlayer=" + (_customLdPlayerDir ?? "(自動)") + "｜Reqable=" + (_customReqableExe ?? "(自動)"));
                }
            }
        }

        private void OnEnvironmentItemClick(bool isLdPlayer)
        {
            if (_isRunning) return;
            if (!isLdPlayer && _cboCaptureMode.SelectedIndex == 0)
            {
                OnPathSettingsClick(this, EventArgs.Empty);
                return;
            }
            string found = isLdPlayer
                ? ExporterEngine.FindLdPlayerDir(_customLdPlayerDir)
                : ExporterEngine.FindReqableExe(_customReqableExe);

            if (string.IsNullOrEmpty(found))
            {
                ShowMissingProgramDialog(isLdPlayer);
                PopulateLdPlayerVersionsDropdown();
                RefreshEnvironmentStatus(false);
            }
            else
            {
                OnPathSettingsClick(this, EventArgs.Empty);
            }
        }

        private void RefreshEnvironmentStatus(bool logIfMissing)
        {
            bool useBuiltIn = (_cboCaptureMode.SelectedIndex == 0);
            string ld = ExporterEngine.FindLdPlayerDir(_customLdPlayerDir);

            _lblReqNote.Text = useBuiltIn
                ? "環境需求（僅支援雷電模擬器；免裝 Reqable）："
                : "環境需求（Reqable 備援模式：雷電模擬器 + Reqable）：";

            if (!string.IsNullOrEmpty(ld))
            {
                string ldFolder = Path.GetFileName(ld.TrimEnd('\\', '/'));
                _lnkLdStatus.Text = "雷電模擬器：✔ " + ldFolder;
                _lnkLdStatus.LinkColor = Color.FromArgb(19, 115, 51);
                _toolTip.SetToolTip(_lnkLdStatus, "目前使用路徑：" + ld + "（點擊可變更）");
            }
            else
            {
                _lnkLdStatus.Text = "雷電模擬器：✘ 未偵測（點此下載／指定）";
                _lnkLdStatus.LinkColor = Color.FromArgb(197, 34, 31);
                _toolTip.SetToolTip(_lnkLdStatus, "未偵測到雷電模擬器，點擊前往官網下載或手動指定安裝路徑");
                if (logIfMissing)
                {
                    AppendLogUi(LogLevel.Warn, "未偵測到雷電模擬器 (LDPlayer)，請先安裝 (" + Program.LdPlayerDownloadUrl + ") 或透過「程式路徑設定...」指定位置。");
                }
            }

            if (useBuiltIn)
            {
                _lnkReqStatus.Text = "抓包引擎：✔ 內建輕量代理";
                _lnkReqStatus.LinkColor = Color.FromArgb(19, 115, 51);
                _toolTip.SetToolTip(_lnkReqStatus, "使用內建輕量抓包代理（免安裝 Reqable、透過 adb reverse 連線不觸發防火牆）");
            }
            else
            {
                string req = ExporterEngine.FindReqableExe(_customReqableExe);
                if (!string.IsNullOrEmpty(req))
                {
                    _lnkReqStatus.Text = "Reqable：✔ 已偵測";
                    _lnkReqStatus.LinkColor = Color.FromArgb(19, 115, 51);
                    _toolTip.SetToolTip(_lnkReqStatus, "已偵測路徑：" + req + "（點擊可變更）");
                }
                else
                {
                    _lnkReqStatus.Text = "Reqable：✘ 未偵測（點此下載／指定）";
                    _lnkReqStatus.LinkColor = Color.FromArgb(197, 34, 31);
                    _toolTip.SetToolTip(_lnkReqStatus, "未偵測到 Reqable，點擊前往官網下載或手動指定 Reqable.exe 路徑");
                    if (logIfMissing)
                    {
                        AppendLogUi(LogLevel.Warn, "未偵測到 Reqable，請先安裝 (" + Program.ReqableDownloadUrl + ") 或切換回「內建輕量代理」。");
                    }
                }
            }
        }

        private string ShowMissingProgramDialog(bool isLdPlayer)
        {
            string progName = isLdPlayer ? "雷電模擬器 (LDPlayer)" : "Reqable";
            string downloadUrl = isLdPlayer ? Program.LdPlayerDownloadUrl : Program.ReqableDownloadUrl;
            string selectedPath = null;

            using (Form dlg = new Form())
            {
                dlg.Text = "未偵測到 " + progName;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ClientSize = new Size(520, 200);
                dlg.Font = this.Font;

                Label lblMsg = new Label();
                lblMsg.Text = isLdPlayer
                    ? "電腦上未自動偵測到 雷電模擬器 (LDPlayer)！\n本工具需要安裝雷電模擬器 (LDPlayer 9 / 14) 才能進行抓包匯出（預設內建代理免安裝 Reqable）。\n\n若尚未安裝，請前往官網下載安裝；若已安裝於自訂位置，請手動選擇路徑："
                    : "電腦上未自動偵測到 Reqable！\n目前選擇的「Reqable 備援模式」需要安裝 Reqable（若不想安裝，可改用預設的「內建輕量代理」）。\n\n若尚未安裝，請前往官網下載安裝；若已安裝於自訂位置，請手動選擇路徑：";
                lblMsg.Location = new Point(18, 16);
                lblMsg.Size = new Size(484, 78);
                dlg.Controls.Add(lblMsg);

                Label lblUrlCap = new Label();
                lblUrlCap.Text = "官網下載網址：";
                lblUrlCap.Location = new Point(18, 102);
                lblUrlCap.AutoSize = true;
                lblUrlCap.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold);
                dlg.Controls.Add(lblUrlCap);

                LinkLabel lnkUrl = new LinkLabel();
                lnkUrl.Text = downloadUrl;
                lnkUrl.Location = new Point(122, 102);
                lnkUrl.AutoSize = true;
                lnkUrl.LinkClicked += delegate { OpenUrlInBrowser(downloadUrl); };
                dlg.Controls.Add(lnkUrl);

                Button btnDownload = new Button();
                btnDownload.Text = "前往官網下載";
                btnDownload.Location = new Point(18, 146);
                btnDownload.Size = new Size(126, 34);
                btnDownload.BackColor = Color.FromArgb(25, 118, 210);
                btnDownload.ForeColor = Color.White;
                btnDownload.FlatStyle = FlatStyle.Flat;
                btnDownload.FlatAppearance.BorderSize = 0;
                btnDownload.Click += delegate
                {
                    OpenUrlInBrowser(downloadUrl);
                };
                dlg.Controls.Add(btnDownload);

                Button btnBrowsePath = new Button();
                btnBrowsePath.Text = "手動選擇安裝路徑...";
                btnBrowsePath.Location = new Point(156, 146);
                btnBrowsePath.Size = new Size(166, 34);
                btnBrowsePath.Click += delegate
                {
                    if (isLdPlayer)
                    {
                        using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                        {
                            fbd.Description = "選擇雷電模擬器安裝資料夾（內含 ldconsole.exe）";
                            if (fbd.ShowDialog(dlg) == DialogResult.OK)
                            {
                                string picked = NormalizePath(fbd.SelectedPath);
                                if (File.Exists(Path.Combine(picked, "ldconsole.exe")))
                                {
                                    _customLdPlayerDir = picked;
                                    selectedPath = picked;
                                    SaveGuiSettings();
                                    dlg.DialogResult = DialogResult.OK;
                                    dlg.Close();
                                }
                                else
                                {
                                    MessageBox.Show(dlg, "所選資料夾內找不到 ldconsole.exe，請重新選擇雷電模擬器主程式資料夾。", "路徑無效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                }
                            }
                        }
                    }
                    else
                    {
                        using (OpenFileDialog ofd = new OpenFileDialog())
                        {
                            ofd.Title = "選擇 Reqable.exe";
                            ofd.Filter = "Reqable.exe|Reqable.exe|執行檔 (*.exe)|*.exe";
                            if (ofd.ShowDialog(dlg) == DialogResult.OK && File.Exists(ofd.FileName))
                            {
                                string picked = NormalizePath(ofd.FileName);
                                _customReqableExe = picked;
                                selectedPath = picked;
                                SaveGuiSettings();
                                dlg.DialogResult = DialogResult.OK;
                                dlg.Close();
                            }
                        }
                    }
                };
                dlg.Controls.Add(btnBrowsePath);

                Button btnClose = new Button();
                btnClose.Text = "取消";
                btnClose.Location = new Point(416, 146);
                btnClose.Size = new Size(86, 34);
                btnClose.DialogResult = DialogResult.Cancel;
                dlg.Controls.Add(btnClose);

                dlg.CancelButton = btnClose;
                dlg.ShowDialog(this);
            }

            return selectedPath;
        }

        private static void OpenUrlInBrowser(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        private void OnRestoreClick(object sender, EventArgs e)
        {
            if (_isRunning) return;

            bool noRelaunch = _chkNoRelaunch.Checked;
            _rtbLog.Clear();
            SetRunningState(true);
            _workerDoneEvent.Reset();

            _workerThread = new Thread(delegate()
            {
                try
                {
                    _engine.RunRestoreOnly(noRelaunch);
                }
                finally
                {
                    _isRunning = false;
                    _workerDoneEvent.Set();
                }

                BeginInvokeSafe(delegate()
                {
                    FinishWorkerOnUi(null);
                });
            });
            _workerThread.IsBackground = false;
            _workerThread.Start();
        }

        private void FinishWorkerOnUi(Action onNormalComplete)
        {
            SetRunningState(false);
            RefreshRestoreButtonBadge();
            if (_closeAfterStop)
            {
                this.Close();
                return;
            }
            if (onNormalComplete != null)
            {
                onNormalComplete();
            }
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            Thread wt = _workerThread;
            bool workerStillActive = _isRunning || !_workerDoneEvent.WaitOne(0) || (wt != null && wt.IsAlive);

            if (workerStillActive)
            {
                e.Cancel = true;
                if (_closeAfterStop) return;

                DialogResult ans = MessageBox.Show(
                    this,
                    "目前正在執行作業，關閉視窗將會先中斷並等待背景還原模擬器、憑證與代理設定完成後自動關閉。\n確定要中斷並關閉嗎？",
                    "確認關閉",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                if (ans == DialogResult.Yes)
                {
                    _closeAfterStop = true;
                    _btnCancel.Enabled = false;
                    _btnCancel.Text = "正在還原...";
                    ApplyPromptStyle("正在中斷流程並等待還原完成，完成後將自動關閉視窗，請稍候...", PromptLevel.Warning);
                    _engine.RequestCancel();

                    // Wait off the UI thread (never Join on UI thread to avoid deadlock)
                    Thread closeWaiter = new Thread(delegate()
                    {
                        _workerDoneEvent.WaitOne();
                        BeginInvokeSafe(delegate()
                        {
                            if (!this.IsDisposed)
                            {
                                this.Close();
                            }
                        });
                    });
                    closeWaiter.IsBackground = true;
                    closeWaiter.Start();
                }
                return;
            }

            try { _workerDoneEvent.Close(); } catch { }
        }

        private void SetRunningState(bool running)
        {
            _isRunning = running;
            _cboServer.Enabled = !running;
            _cboCaptureMode.Enabled = !running;
            _cboMode.Enabled = !running;
            _cboLdVersion.Enabled = !running;
            _txtOutputDir.Enabled = !running;
            _btnBrowse.Enabled = !running;
            _btnResetDir.Enabled = !running;
            _numIndex.Enabled = !running;
            _numTimeout.Enabled = !running;
            _chkAutoEnter.Enabled = !running;
            _chkNoRelaunch.Enabled = !running;
            _btnStart.Enabled = !running;
            _btnStart.BackColor = running ? Color.FromArgb(144, 184, 224) : Color.FromArgb(25, 118, 210);
            _btnSanitizeFile.Enabled = !running;
            _btnPathSettings.Enabled = !running;
            _btnRestore.Enabled = !running;
            _btnCancel.Enabled = running;
            _btnCancel.Text = "停止並還原";
        }

        private void RefreshRestoreButtonBadge()
        {
            if (_engine.HasPendingRestoreState())
            {
                _btnRestore.Text = "手動還原設定 (!)";
                _btnRestore.ForeColor = Color.FromArgb(198, 40, 40);
            }
            else
            {
                _btnRestore.Text = "手動還原設定";
                _btnRestore.ForeColor = SystemColors.ControlText;
            }
        }

        private string GetEffectiveOutputDir()
        {
            string txt = (_txtOutputDir.Text ?? "").Trim();
            return string.IsNullOrEmpty(txt) ? _defaultOutputDir : NormalizePath(txt);
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            try
            {
                string norm = Path.GetFullPath(path.Trim());
                if (norm.Length > 3) norm = norm.TrimEnd('\\', '/');
                return norm;
            }
            catch
            {
                return path.Trim();
            }
        }

        private static void OpenInExplorer(string filePath, string folderPath)
        {
            string normFile = !string.IsNullOrEmpty(filePath) ? NormalizePath(filePath) : null;
            string normFolder = !string.IsNullOrEmpty(folderPath) ? NormalizePath(folderPath) : null;

            // Prefer native Shell API SHOpenFolderAndSelectItems (handles hidden dirs, Unicode, and exact file selection)
            if (!string.IsNullOrEmpty(normFile) && File.Exists(normFile))
            {
                string parentDir = Path.GetDirectoryName(normFile);
                IntPtr pidlFolder = IntPtr.Zero;
                IntPtr pidlFile = IntPtr.Zero;
                try
                {
                    uint attrs;
                    int hr1 = SHParseDisplayName(parentDir, IntPtr.Zero, out pidlFolder, 0, out attrs);
                    int hr2 = SHParseDisplayName(normFile, IntPtr.Zero, out pidlFile, 0, out attrs);
                    if (hr1 == 0 && hr2 == 0 && pidlFolder != IntPtr.Zero && pidlFile != IntPtr.Zero)
                    {
                        IntPtr[] items = new IntPtr[] { pidlFile };
                        int hrOpen = SHOpenFolderAndSelectItems(pidlFolder, 1, items, 0);
                        if (hrOpen == 0) return;
                    }
                }
                catch { }
                finally
                {
                    if (pidlFile != IntPtr.Zero) ILFree(pidlFile);
                    if (pidlFolder != IntPtr.Zero) ILFree(pidlFolder);
                }

                try
                {
                    Process.Start("explorer.exe", "/select,\"" + normFile + "\"");
                    return;
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(normFolder) && Directory.Exists(normFolder))
            {
                try
                {
                    Process.Start("explorer.exe", "\"" + normFolder + "\"");
                }
                catch { }
            }
        }

        private void HandleEngineStage(int percent, string stageTitle, string userHint, PromptLevel level)
        {
            BeginInvokeSafe(delegate()
            {
                int clamped = Math.Max(0, Math.Min(100, percent));
                _progressBar.Value = clamped;
                _lblPercent.Text = clamped + "%";
                _lblStage.Text = stageTitle;
                ApplyPromptStyle(userHint, level);
            });
        }

        private void ApplyPromptStyle(string text, PromptLevel level)
        {
            _lblPrompt.Text = text;
            switch (level)
            {
                case PromptLevel.ActionRequired:
                    _pnlPrompt.BackColor = Color.FromArgb(255, 244, 206);
                    _lblPrompt.ForeColor = Color.FromArgb(128, 72, 0);
                    _lblPrompt.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold);
                    break;
                case PromptLevel.Success:
                    _pnlPrompt.BackColor = Color.FromArgb(230, 244, 234);
                    _lblPrompt.ForeColor = Color.FromArgb(19, 115, 51);
                    _lblPrompt.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold);
                    break;
                case PromptLevel.Warning:
                    _pnlPrompt.BackColor = Color.FromArgb(254, 243, 224);
                    _lblPrompt.ForeColor = Color.FromArgb(176, 96, 0);
                    _lblPrompt.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold);
                    break;
                case PromptLevel.Error:
                    _pnlPrompt.BackColor = Color.FromArgb(252, 232, 230);
                    _lblPrompt.ForeColor = Color.FromArgb(197, 34, 31);
                    _lblPrompt.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Bold);
                    break;
                case PromptLevel.Working:
                    _pnlPrompt.BackColor = Color.FromArgb(232, 240, 254);
                    _lblPrompt.ForeColor = Color.FromArgb(25, 103, 210);
                    _lblPrompt.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Regular);
                    break;
                default:
                    _pnlPrompt.BackColor = Color.FromArgb(241, 243, 244);
                    _lblPrompt.ForeColor = Color.FromArgb(60, 64, 67);
                    _lblPrompt.Font = new Font("Microsoft JhengHei UI", 9.5f, FontStyle.Regular);
                    break;
            }
        }

        private void HandleEngineLog(LogLevel level, string message)
        {
            BeginInvokeSafe(delegate()
            {
                AppendLogUi(level, message);
            });
        }

        private void AppendLogUi(LogLevel level, string message)
        {
            string stamp = DateTime.Now.ToString("HH:mm:ss");
            Color color;
            switch (level)
            {
                case LogLevel.Step:
                    color = Color.FromArgb(100, 181, 246);
                    break;
                case LogLevel.Success:
                    color = Color.FromArgb(129, 199, 132);
                    break;
                case LogLevel.Warn:
                    color = Color.FromArgb(255, 213, 79);
                    break;
                case LogLevel.Error:
                    color = Color.FromArgb(239, 154, 154);
                    break;
                default:
                    color = Color.FromArgb(224, 228, 234);
                    break;
            }

            _rtbLog.SelectionStart = _rtbLog.TextLength;
            _rtbLog.SelectionLength = 0;
            _rtbLog.SelectionColor = Color.FromArgb(130, 138, 150);
            _rtbLog.AppendText("[" + stamp + "] ");

            _rtbLog.SelectionStart = _rtbLog.TextLength;
            _rtbLog.SelectionLength = 0;
            _rtbLog.SelectionColor = color;
            _rtbLog.AppendText(message + Environment.NewLine);
            _rtbLog.ScrollToCaret();
        }

        private void BeginInvokeSafe(Action action)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                if (this.InvokeRequired)
                {
                    this.BeginInvoke(action);
                }
                else
                {
                    action();
                }
            }
            catch { }
        }

        private void LoadGuiSettings()
        {
            _suppressEvents = true;
            try
            {
                if (!File.Exists(_settingsPath)) return;
                string txt = File.ReadAllText(_settingsPath, Encoding.UTF8);
                JavaScriptSerializer jss = new JavaScriptSerializer();
                GuiSettings s = jss.Deserialize<GuiSettings>(txt);
                if (s == null) return;

                if (s.ServerIndex >= 0 && s.ServerIndex < _cboServer.Items.Count)
                {
                    _cboServer.SelectedIndex = s.ServerIndex;
                }
                if (s.CaptureModeIndex >= 0 && s.CaptureModeIndex < _cboCaptureMode.Items.Count)
                {
                    _cboCaptureMode.SelectedIndex = s.CaptureModeIndex;
                }
                if (s.ModeIndex >= 0 && s.ModeIndex < _cboMode.Items.Count)
                {
                    _cboMode.SelectedIndex = s.ModeIndex;
                }
                if (!string.IsNullOrEmpty(s.OutputDir))
                {
                    _txtOutputDir.Text = NormalizePath(s.OutputDir);
                }
                if (!string.IsNullOrEmpty(s.CustomLdPlayerDir))
                {
                    _customLdPlayerDir = NormalizePath(s.CustomLdPlayerDir);
                }
                if (!string.IsNullOrEmpty(s.CustomReqableExe))
                {
                    _customReqableExe = NormalizePath(s.CustomReqableExe);
                }
                if (s.InstanceIndex >= _numIndex.Minimum && s.InstanceIndex <= _numIndex.Maximum)
                {
                    _numIndex.Value = s.InstanceIndex;
                }
                if (s.TimeoutSeconds >= _numTimeout.Minimum && s.TimeoutSeconds <= _numTimeout.Maximum)
                {
                    _numTimeout.Value = s.TimeoutSeconds;
                }
                _chkAutoEnter.Checked = s.AutoEnterGame;
                _chkNoRelaunch.Checked = s.NoRelaunch;
            }
            catch { }
            finally
            {
                _suppressEvents = false;
            }
        }

        private void SaveGuiSettings()
        {
            try
            {
                GuiSettings s = new GuiSettings();
                s.ServerIndex = _cboServer.SelectedIndex;
                s.CaptureModeIndex = _cboCaptureMode.SelectedIndex;
                s.ModeIndex = _cboMode.SelectedIndex;
                s.OutputDir = GetEffectiveOutputDir();
                s.CustomLdPlayerDir = _customLdPlayerDir;
                s.CustomReqableExe = _customReqableExe;
                s.InstanceIndex = (int)_numIndex.Value;
                s.TimeoutSeconds = (int)_numTimeout.Value;
                s.AutoEnterGame = _chkAutoEnter.Checked;
                s.NoRelaunch = _chkNoRelaunch.Checked;
                JavaScriptSerializer jss = new JavaScriptSerializer();
                File.WriteAllText(_settingsPath, jss.Serialize(s), new UTF8Encoding(false));
            }
            catch { }
        }
    }
}

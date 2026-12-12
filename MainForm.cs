using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SimpleVirtualDrive
{
    public class MainForm : Form
    {
        private readonly string[] _startupArgs;
        private readonly HashSet<string> _knownIsoPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly string _historyFilePath;
        private float _dpiScale = 1.0f;

        private TabControl _tabControl;

        // 标签页1：挂载 ISO
        private ListView _lvMounted;
        private Button _btnMountIso;
        private Button _btnOpenDrive;
        private Button _btnUnmountSelected;
        private Button _btnUnmountAll;
        private Button _btnRefresh;
        private CheckBox _chkUnmountOnExit;
        private Label _lblMountStatus;

        // 标签页2：制作 ISO
        private ListView _lvSources;
        private Button _btnAddFiles;
        private Button _btnAddFolder;
        private Button _btnRemoveSource;
        private Button _btnClearSources;
        private TextBox _txtVolumeLabel;
        private Label _lblTotalSize;
        private ProgressBar _progressBar;
        private Label _lblBuildStatus;
        private Button _btnCreateIso;

        private readonly List<IsoSourceItem> _sourceItems = new List<IsoSourceItem>();
        private CancellationTokenSource _buildCts;
        private bool _isBuilding;

        // 标签页3：制作音乐 CD 镜像 (WAV+CUE / BIN+CUE)
        private ListView _lvAudioTracks;
        private Button _btnAddAudio;
        private Button _btnMoveTrackUp;
        private Button _btnMoveTrackDown;
        private Button _btnRemoveAudio;
        private Button _btnClearAudio;
        private TextBox _txtAlbumTitle;
        private TextBox _txtAlbumPerformer;
        private ComboBox _cmbPregap;
        private ComboBox _cmbAudioFormat;
        private Label _lblAudioTotalDuration;
        private ProgressBar _audioProgressBar;
        private Label _lblAudioStatus;
        private Button _btnCreateAudioCd;

        private readonly List<AudioTrackItem> _audioTracks = new List<AudioTrackItem>();
        private CancellationTokenSource _audioBuildCts;
        private bool _isAudioBuilding;

        public MainForm(string[] startupArgs)
        {
            _startupArgs = startupArgs ?? new string[0];

            string appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SimpleVirtualDrive");
            _historyFilePath = Path.Combine(appData, "mounted_history.txt");

            using (Graphics g = CreateGraphics())
            {
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);
            }

            LoadHistory();
            InitializeUi();
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private void InitializeUi()
        {
            Text = "极简虚拟光驱 & 音乐 CD 制盘工具";
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(S(900), S(620));
            MinimumSize = new Size(S(780), S(540));
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            BackColor = Color.White;

            _tabControl = new TabControl();
            _tabControl.Dock = DockStyle.Fill;
            _tabControl.Padding = new Point(S(14), S(6));

            TabPage tabMount = new TabPage("虚拟光驱（挂载 ISO）");
            tabMount.BackColor = Color.White;
            tabMount.Padding = new Padding(S(12));
            BuildMountTab(tabMount);

            TabPage tabCreate = new TabPage("制作数据 ISO");
            tabCreate.BackColor = Color.White;
            tabCreate.Padding = new Padding(S(12));
            BuildCreateTab(tabCreate);

            TabPage tabAudioCd = new TabPage("制作音乐 CD（EAC 刻录镜像）");
            tabAudioCd.BackColor = Color.White;
            tabAudioCd.Padding = new Padding(S(12));
            BuildAudioCdTab(tabAudioCd);

            _tabControl.TabPages.Add(tabMount);
            _tabControl.TabPages.Add(tabCreate);
            _tabControl.TabPages.Add(tabAudioCd);
            Controls.Add(_tabControl);

            Load += MainForm_Load;
            FormClosing += MainForm_FormClosing;
        }

        private void BuildMountTab(TabPage page)
        {
            FlowLayoutPanel topBar = new FlowLayoutPanel();
            topBar.Dock = DockStyle.Top;
            topBar.AutoSize = true;
            topBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            topBar.FlowDirection = FlowDirection.LeftToRight;
            topBar.WrapContents = true;
            topBar.Padding = new Padding(0, 0, 0, S(8));

            _btnMountIso = CreateButton("挂载 ISO...", true);
            _btnMountIso.Click += BtnMountIso_Click;

            _btnOpenDrive = CreateButton("打开盘符", false);
            _btnOpenDrive.Click += BtnOpenDrive_Click;

            _btnUnmountSelected = CreateButton("卸载选中", false);
            _btnUnmountSelected.Click += BtnUnmountSelected_Click;

            _btnUnmountAll = CreateButton("全部卸载", false);
            _btnUnmountAll.Click += BtnUnmountAll_Click;

            _btnRefresh = CreateButton("刷新", false);
            _btnRefresh.Click += delegate { RefreshMountedList(); };

            topBar.Controls.Add(_btnMountIso);
            topBar.Controls.Add(_btnOpenDrive);
            topBar.Controls.Add(_btnUnmountSelected);
            topBar.Controls.Add(_btnUnmountAll);
            topBar.Controls.Add(_btnRefresh);

            _lvMounted = new ListView();
            _lvMounted.Dock = DockStyle.Fill;
            _lvMounted.View = View.Details;
            _lvMounted.FullRowSelect = true;
            _lvMounted.GridLines = true;
            _lvMounted.MultiSelect = false;
            _lvMounted.HideSelection = false;
            _lvMounted.AllowDrop = true;
            _lvMounted.Columns.Add("盘符", S(80));
            _lvMounted.Columns.Add("光盘卷标", S(180));
            _lvMounted.Columns.Add("ISO 文件路径", S(560));
            _lvMounted.DragEnter += LvMounted_DragEnter;
            _lvMounted.DragDrop += LvMounted_DragDrop;
            _lvMounted.DoubleClick += BtnOpenDrive_Click;

            TableLayoutPanel bottomPanel = new TableLayoutPanel();
            bottomPanel.Dock = DockStyle.Bottom;
            bottomPanel.AutoSize = true;
            bottomPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            bottomPanel.ColumnCount = 1;
            bottomPanel.RowCount = 2;
            bottomPanel.Padding = new Padding(0, S(10), 0, 0);
            bottomPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _chkUnmountOnExit = new CheckBox();
            _chkUnmountOnExit.Text = "退出软件时自动卸载全部虚拟光驱";
            _chkUnmountOnExit.AutoSize = true;
            _chkUnmountOnExit.Margin = new Padding(0, 0, 0, S(6));

            _lblMountStatus = new Label();
            _lblMountStatus.Text = "提示：直接将 .iso 文件拖入上方列表即可立即挂载，双击列表项打开光驱。";
            _lblMountStatus.ForeColor = Color.FromArgb(90, 90, 90);
            _lblMountStatus.AutoSize = true;
            _lblMountStatus.Margin = new Padding(0, S(2), 0, S(2));

            bottomPanel.Controls.Add(_chkUnmountOnExit, 0, 0);
            bottomPanel.Controls.Add(_lblMountStatus, 0, 1);

            page.Controls.Add(_lvMounted);
            page.Controls.Add(topBar);
            page.Controls.Add(bottomPanel);
        }

        private void BuildCreateTab(TabPage page)
        {
            FlowLayoutPanel topBar = new FlowLayoutPanel();
            topBar.Dock = DockStyle.Top;
            topBar.AutoSize = true;
            topBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            topBar.FlowDirection = FlowDirection.LeftToRight;
            topBar.WrapContents = true;
            topBar.Padding = new Padding(0, 0, 0, S(8));

            _btnAddFiles = CreateButton("添加文件...", false);
            _btnAddFiles.Click += BtnAddFiles_Click;

            _btnAddFolder = CreateButton("添加文件夹...", false);
            _btnAddFolder.Click += BtnAddFolder_Click;

            _btnRemoveSource = CreateButton("移除选中", false);
            _btnRemoveSource.Click += BtnRemoveSource_Click;

            _btnClearSources = CreateButton("清空列表", false);
            _btnClearSources.Click += BtnClearSources_Click;

            topBar.Controls.Add(_btnAddFiles);
            topBar.Controls.Add(_btnAddFolder);
            topBar.Controls.Add(_btnRemoveSource);
            topBar.Controls.Add(_btnClearSources);

            _lvSources = new ListView();
            _lvSources.Dock = DockStyle.Fill;
            _lvSources.View = View.Details;
            _lvSources.FullRowSelect = true;
            _lvSources.GridLines = true;
            _lvSources.HideSelection = false;
            _lvSources.AllowDrop = true;
            _lvSources.Columns.Add("名称", S(210));
            _lvSources.Columns.Add("类型", S(80));
            _lvSources.Columns.Add("大小", S(110));
            _lvSources.Columns.Add("源路径", S(420));
            _lvSources.DragEnter += LvSources_DragEnter;
            _lvSources.DragDrop += LvSources_DragDrop;

            TableLayoutPanel bottomPanel = new TableLayoutPanel();
            bottomPanel.Dock = DockStyle.Bottom;
            bottomPanel.AutoSize = true;
            bottomPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            bottomPanel.ColumnCount = 1;
            bottomPanel.RowCount = 3;
            bottomPanel.Padding = new Padding(0, S(10), 0, 0);
            bottomPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            // 第1行：光盘卷标 + 总大小
            TableLayoutPanel row1 = new TableLayoutPanel();
            row1.Dock = DockStyle.Fill;
            row1.AutoSize = true;
            row1.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row1.ColumnCount = 3;
            row1.Margin = new Padding(0, 0, 0, S(8));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(210)));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label lblVol = new Label();
            lblVol.Text = "光盘卷标：";
            lblVol.AutoSize = true;
            lblVol.Anchor = AnchorStyles.Left;
            lblVol.Margin = new Padding(0, 0, S(6), 0);

            _txtVolumeLabel = new TextBox();
            _txtVolumeLabel.Text = "NEW_DISC";
            _txtVolumeLabel.MaxLength = 16;
            _txtVolumeLabel.Dock = DockStyle.Fill;
            _txtVolumeLabel.MinimumSize = new Size(S(180), 0);
            _txtVolumeLabel.Margin = new Padding(0, S(2), S(16), S(2));

            _lblTotalSize = new Label();
            _lblTotalSize.Text = "已选总大小：0 B / 4.00 GB（ISO 9660 + Joliet 通用刻录格式）";
            _lblTotalSize.AutoSize = true;
            _lblTotalSize.Anchor = AnchorStyles.Left;
            _lblTotalSize.ForeColor = Color.FromArgb(60, 60, 60);

            row1.Controls.Add(lblVol, 0, 0);
            row1.Controls.Add(_txtVolumeLabel, 1, 0);
            row1.Controls.Add(_lblTotalSize, 2, 0);

            // 第2行：进度条 + 生成按钮
            TableLayoutPanel row2 = new TableLayoutPanel();
            row2.Dock = DockStyle.Fill;
            row2.AutoSize = true;
            row2.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row2.ColumnCount = 2;
            row2.Margin = new Padding(0, 0, 0, S(6));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _progressBar = new ProgressBar();
            _progressBar.Dock = DockStyle.Fill;
            _progressBar.Height = S(26);
            _progressBar.Margin = new Padding(0, S(4), S(12), S(4));
            _progressBar.Minimum = 0;
            _progressBar.Maximum = 100;

            _btnCreateIso = CreateButton("生成 ISO", true);
            _btnCreateIso.MinimumSize = new Size(S(140), S(34));
            _btnCreateIso.Margin = new Padding(0);
            _btnCreateIso.Click += BtnCreateIso_Click;

            row2.Controls.Add(_progressBar, 0, 0);
            row2.Controls.Add(_btnCreateIso, 1, 0);

            // 第3行：状态提示
            _lblBuildStatus = new Label();
            _lblBuildStatus.Text = "提示：直接将文件或文件夹拖入上方列表，生成的 ISO 可被刻录软件直接识别。";
            _lblBuildStatus.ForeColor = Color.FromArgb(90, 90, 90);
            _lblBuildStatus.AutoSize = true;
            _lblBuildStatus.Margin = new Padding(0, S(2), 0, S(2));

            bottomPanel.Controls.Add(row1, 0, 0);
            bottomPanel.Controls.Add(row2, 0, 1);
            bottomPanel.Controls.Add(_lblBuildStatus, 0, 2);

            page.Controls.Add(_lvSources);
            page.Controls.Add(topBar);
            page.Controls.Add(bottomPanel);
        }

        private Button CreateButton(string text, bool primary)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.AutoSize = true;
            btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btn.MinimumSize = new Size(S(88), S(34));
            btn.Padding = new Padding(S(12), S(4), S(12), S(4));
            btn.Margin = new Padding(0, 0, S(8), 0);
            btn.FlatStyle = FlatStyle.Flat;
            if (primary)
            {
                btn.BackColor = Color.FromArgb(0, 120, 215);
                btn.ForeColor = Color.White;
                btn.FlatAppearance.BorderColor = Color.FromArgb(0, 102, 184);
            }
            else
            {
                btn.BackColor = Color.FromArgb(245, 245, 245);
                btn.ForeColor = Color.FromArgb(30, 30, 30);
                btn.FlatAppearance.BorderColor = Color.FromArgb(204, 204, 204);
            }
            return btn;
        }

        private void MainForm_Load(object sender, EventArgs e)
        {
            // 若通过命令行/拖放到 exe 传入 ISO 文件，启动即自动挂载
            foreach (string arg in _startupArgs)
            {
                if (File.Exists(arg) && arg.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                {
                    MountIsoFile(arg, false);
                }
            }
            RefreshMountedList();
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_isBuilding || _isAudioBuilding)
            {
                DialogResult dr = MessageBox.Show(
                    "正在生成光盘镜像，确定要取消并退出吗？",
                    "提示",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (dr != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                if (_buildCts != null)
                {
                    _buildCts.Cancel();
                }
                if (_audioBuildCts != null)
                {
                    _audioBuildCts.Cancel();
                }
            }

            if (_chkUnmountOnExit.Checked)
            {
                UnmountAllSilent();
            }

            SaveHistory();
        }

        #region 挂载 ISO 逻辑

        private void BtnMountIso_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "选择要挂载的 ISO 镜像文件";
                ofd.Filter = "ISO 光盘镜像 (*.iso)|*.iso|所有文件 (*.*)|*.*";
                ofd.Multiselect = true;
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    foreach (string file in ofd.FileNames)
                    {
                        MountIsoFile(file, true);
                    }
                    RefreshMountedList();
                }
            }
        }

        private void MountIsoFile(string isoPath, bool showFeedback)
        {
            try
            {
                Cursor = Cursors.WaitCursor;
                MountedIsoInfo info = IsoMounter.MountIso(isoPath);
                _knownIsoPaths.Add(info.IsoPath);
                SaveHistory();

                if (showFeedback)
                {
                    _lblMountStatus.ForeColor = Color.FromArgb(0, 128, 0);
                    _lblMountStatus.Text = string.Format("已挂载到盘符 {0}  ({1})",
                        string.IsNullOrEmpty(info.DriveLetter) ? "(已就绪)" : info.DriveLetter,
                        Path.GetFileName(info.IsoPath));
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "挂载失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void RefreshMountedList()
        {
            _lvMounted.BeginUpdate();
            _lvMounted.Items.Clear();
            try
            {
                List<MountedIsoInfo> list = IsoMounter.GetAllMountedCdDrives(_knownIsoPaths);
                foreach (MountedIsoInfo info in list)
                {
                    ListViewItem lvi = new ListViewItem(info.DriveLetter);
                    lvi.SubItems.Add(string.IsNullOrEmpty(info.VolumeLabel) ? "(无卷标)" : info.VolumeLabel);
                    lvi.SubItems.Add(info.IsoPath);
                    lvi.Tag = info;
                    _lvMounted.Items.Add(lvi);
                }

                if (list.Count == 0)
                {
                    _lblMountStatus.ForeColor = Color.FromArgb(90, 90, 90);
                    _lblMountStatus.Text = "当前没有已挂载的虚拟光驱。直接将 .iso 文件拖入列表即可挂载。";
                }
            }
            catch (Exception ex)
            {
                _lblMountStatus.ForeColor = Color.Red;
                _lblMountStatus.Text = "刷新列表失败：" + ex.Message;
            }
            finally
            {
                _lvMounted.EndUpdate();
            }
        }

        private void BtnOpenDrive_Click(object sender, EventArgs e)
        {
            if (_lvMounted.SelectedItems.Count == 0)
            {
                return;
            }
            MountedIsoInfo info = _lvMounted.SelectedItems[0].Tag as MountedIsoInfo;
            if (info != null && !string.IsNullOrEmpty(info.DriveLetter))
            {
                try
                {
                    Process.Start("explorer.exe", info.DriveLetter + "\\");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "无法打开盘符：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void BtnUnmountSelected_Click(object sender, EventArgs e)
        {
            if (_lvMounted.SelectedItems.Count == 0)
            {
                MessageBox.Show(this, "请先在列表中选择要卸载的虚拟光驱。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            MountedIsoInfo info = _lvMounted.SelectedItems[0].Tag as MountedIsoInfo;
            if (info == null)
            {
                return;
            }

            try
            {
                Cursor = Cursors.WaitCursor;
                UnmountSingle(info);
                _lblMountStatus.ForeColor = Color.FromArgb(0, 100, 180);
                _lblMountStatus.Text = string.Format("已卸载虚拟光驱 {0}。", info.DriveLetter);
                RefreshMountedList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "卸载失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void BtnUnmountAll_Click(object sender, EventArgs e)
        {
            if (_lvMounted.Items.Count == 0)
            {
                return;
            }

            Cursor = Cursors.WaitCursor;
            try
            {
                UnmountAllSilent();
                RefreshMountedList();
                _lblMountStatus.ForeColor = Color.FromArgb(0, 100, 180);
                _lblMountStatus.Text = "已尝试卸载全部虚拟光驱。";
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void UnmountSingle(MountedIsoInfo info)
        {
            if (!string.IsNullOrEmpty(info.IsoPath) && File.Exists(info.IsoPath))
            {
                IsoMounter.DismountIso(info.IsoPath);
            }
            else if (!string.IsNullOrEmpty(info.DriveLetter))
            {
                IsoMounter.EjectDrive(info.DriveLetter);
            }
        }

        private void UnmountAllSilent()
        {
            List<MountedIsoInfo> list = IsoMounter.GetAllMountedCdDrives(_knownIsoPaths);
            foreach (MountedIsoInfo info in list)
            {
                try
                {
                    UnmountSingle(info);
                }
                catch
                {
                }
            }
        }

        private void LvMounted_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                foreach (string f in files)
                {
                    if (f.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                    {
                        e.Effect = DragDropEffects.Copy;
                        return;
                    }
                }
            }
            e.Effect = DragDropEffects.None;
        }

        private void LvMounted_DragDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }
            string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
            bool mountedAny = false;
            foreach (string f in files)
            {
                if (File.Exists(f) && f.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                {
                    MountIsoFile(f, true);
                    mountedAny = true;
                }
            }
            if (mountedAny)
            {
                RefreshMountedList();
            }
        }

        #endregion

        #region 制作 ISO 逻辑

        private void BtnAddFiles_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "选择要打包进 ISO 的文件";
                ofd.Filter = "所有文件 (*.*)|*.*";
                ofd.Multiselect = true;
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    AddSourcePaths(ofd.FileNames);
                }
            }
        }

        private void BtnAddFolder_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "选择要打包进 ISO 的文件夹";
                if (fbd.ShowDialog(this) == DialogResult.OK)
                {
                    AddSourcePaths(new string[] { fbd.SelectedPath });
                }
            }
        }

        private void BtnRemoveSource_Click(object sender, EventArgs e)
        {
            if (_lvSources.SelectedItems.Count == 0)
            {
                return;
            }

            List<IsoSourceItem> toRemove = new List<IsoSourceItem>();
            foreach (ListViewItem lvi in _lvSources.SelectedItems)
            {
                IsoSourceItem item = lvi.Tag as IsoSourceItem;
                if (item != null)
                {
                    toRemove.Add(item);
                }
            }

            foreach (IsoSourceItem item in toRemove)
            {
                _sourceItems.Remove(item);
            }
            RefreshSourceList();
        }

        private void BtnClearSources_Click(object sender, EventArgs e)
        {
            _sourceItems.Clear();
            RefreshSourceList();
        }

        private void LvSources_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
            }
            else
            {
                e.Effect = DragDropEffects.None;
            }
        }

        private void LvSources_DragDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] paths = (string[])e.Data.GetData(DataFormats.FileDrop);
                AddSourcePaths(paths);
            }
        }

        private void AddSourcePaths(string[] paths)
        {
            if (paths == null || paths.Length == 0)
            {
                return;
            }

            Cursor = Cursors.WaitCursor;
            try
            {
                foreach (string rawPath in paths)
                {
                    string fullPath = Path.GetFullPath(rawPath).TrimEnd('\\');
                    bool isDir = Directory.Exists(fullPath);
                    bool isFile = File.Exists(fullPath);
                    if (!isDir && !isFile)
                    {
                        continue;
                    }

                    string name = Path.GetFileName(fullPath);
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    bool duplicate = false;
                    foreach (IsoSourceItem existing in _sourceItems)
                    {
                        if (string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (duplicate)
                    {
                        MessageBox.Show(this,
                            string.Format("光盘根目录已存在同名项目 \"{0}\"，已跳过。", name),
                            "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        continue;
                    }

                    string oversized;
                    long size = IsoCreator.CalculateSize(fullPath, out oversized);
                    if (oversized != null)
                    {
                        MessageBox.Show(this,
                            "单个文件超过 4GB 上限（ISO 9660 标准限制），无法添加：\n" + oversized,
                            "超出限制", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        continue;
                    }

                    _sourceItems.Add(new IsoSourceItem
                    {
                        FullPath = fullPath,
                        Name = name,
                        IsDirectory = isDir,
                        SizeBytes = size
                    });

                    if (_sourceItems.Count == 1 && _txtVolumeLabel.Text == "NEW_DISC")
                    {
                        string autoName = isDir ? name : Path.GetFileNameWithoutExtension(name);
                        _txtVolumeLabel.Text = IsoCreator.SanitizeVolumeLabel(autoName);
                    }
                }

                RefreshSourceList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "添加项目时出错：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void RefreshSourceList()
        {
            _lvSources.BeginUpdate();
            _lvSources.Items.Clear();

            long total = 0;
            foreach (IsoSourceItem item in _sourceItems)
            {
                total += item.SizeBytes;
                ListViewItem lvi = new ListViewItem(item.Name);
                lvi.SubItems.Add(item.IsDirectory ? "文件夹" : "文件");
                lvi.SubItems.Add(IsoCreator.FormatSize(item.SizeBytes));
                lvi.SubItems.Add(item.FullPath);
                lvi.Tag = item;
                _lvSources.Items.Add(lvi);
            }
            _lvSources.EndUpdate();

            if (total > IsoCreator.MaxTotalSizeBytes)
            {
                _lblTotalSize.ForeColor = Color.Red;
                _lblTotalSize.Text = string.Format("已选总大小：{0}（已超过 4.00 GB 上限！）", IsoCreator.FormatSize(total));
            }
            else
            {
                _lblTotalSize.ForeColor = Color.FromArgb(60, 60, 60);
                _lblTotalSize.Text = string.Format("已选总大小：{0} / 4.00 GB（ISO 9660 + Joliet 通用刻录格式）",
                    IsoCreator.FormatSize(total));
            }
        }

        private async void BtnCreateIso_Click(object sender, EventArgs e)
        {
            if (_isBuilding)
            {
                if (_buildCts != null)
                {
                    _buildCts.Cancel();
                    _lblBuildStatus.Text = "正在取消生成...";
                }
                return;
            }

            if (_sourceItems.Count == 0)
            {
                MessageBox.Show(this, "请先添加要打包的文件或文件夹。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            long total = 0;
            foreach (IsoSourceItem item in _sourceItems)
            {
                total += item.SizeBytes;
            }
            if (total > IsoCreator.MaxTotalSizeBytes)
            {
                MessageBox.Show(this, "所选内容总大小超过 4.00 GB 上限，请先移除部分文件。", "超出限制", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string cleanLabel = IsoCreator.SanitizeVolumeLabel(_txtVolumeLabel.Text);
            _txtVolumeLabel.Text = cleanLabel;

            string outputIsoPath;
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "保存生成的 ISO 镜像";
                sfd.Filter = "ISO 光盘镜像 (*.iso)|*.iso";
                sfd.FileName = cleanLabel + ".iso";
                if (sfd.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                outputIsoPath = sfd.FileName;
            }

            List<IsoSourceItem> snapshot = new List<IsoSourceItem>(_sourceItems);
            _buildCts = new CancellationTokenSource();
            SetBuildUiState(true);

            try
            {
                await Task.Run(delegate
                {
                    IsoCreator.CreateIso(
                        snapshot,
                        cleanLabel,
                        outputIsoPath,
                        delegate(int percent, string status)
                        {
                            BeginInvoke((Action)delegate
                            {
                                _progressBar.Value = Math.Max(0, Math.Min(100, percent));
                                _lblBuildStatus.Text = status;
                            });
                        },
                        _buildCts.Token);
                });

                _lblBuildStatus.ForeColor = Color.FromArgb(0, 128, 0);
                _lblBuildStatus.Text = "生成成功：" + outputIsoPath;

                DialogResult dr = MessageBox.Show(
                    this,
                    string.Format("ISO 镜像生成成功！\n保存位置：{0}\n\n是否立即挂载此 ISO 进行查看？", outputIsoPath),
                    "生成完成",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (dr == DialogResult.Yes)
                {
                    _tabControl.SelectedIndex = 0;
                    MountIsoFile(outputIsoPath, true);
                    RefreshMountedList();
                }
            }
            catch (OperationCanceledException)
            {
                _progressBar.Value = 0;
                _lblBuildStatus.ForeColor = Color.FromArgb(160, 100, 0);
                _lblBuildStatus.Text = "已取消生成 ISO。";
            }
            catch (Exception ex)
            {
                _progressBar.Value = 0;
                _lblBuildStatus.ForeColor = Color.Red;
                _lblBuildStatus.Text = "生成失败：" + ex.Message;
                MessageBox.Show(this, "生成 ISO 失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (_buildCts != null)
                {
                    _buildCts.Dispose();
                    _buildCts = null;
                }
                SetBuildUiState(false);
            }
        }

        private void SetBuildUiState(bool building)
        {
            _isBuilding = building;
            _btnAddFiles.Enabled = !building;
            _btnAddFolder.Enabled = !building;
            _btnRemoveSource.Enabled = !building;
            _btnClearSources.Enabled = !building;
            _txtVolumeLabel.Enabled = !building;
            _lvSources.AllowDrop = !building;

            if (building)
            {
                _progressBar.Value = 0;
                _lblBuildStatus.ForeColor = Color.FromArgb(40, 40, 40);
                _btnCreateIso.Text = "取消生成";
                _btnCreateIso.BackColor = Color.FromArgb(200, 50, 50);
                _btnCreateIso.FlatAppearance.BorderColor = Color.FromArgb(170, 35, 35);
            }
            else
            {
                _btnCreateIso.Text = "生成 ISO";
                _btnCreateIso.BackColor = Color.FromArgb(0, 120, 215);
                _btnCreateIso.FlatAppearance.BorderColor = Color.FromArgb(0, 102, 184);
            }
        }

        #endregion

        #region 制作音乐 CD 逻辑 (WAV+CUE / BIN+CUE)

        private void BuildAudioCdTab(TabPage page)
        {
            FlowLayoutPanel topBar = new FlowLayoutPanel();
            topBar.Dock = DockStyle.Top;
            topBar.AutoSize = true;
            topBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            topBar.FlowDirection = FlowDirection.LeftToRight;
            topBar.WrapContents = true;
            topBar.Padding = new Padding(0, 0, 0, S(8));

            _btnAddAudio = CreateButton("添加音乐...", false);
            _btnAddAudio.Click += BtnAddAudio_Click;

            _btnMoveTrackUp = CreateButton("上移", false);
            _btnMoveTrackUp.Click += BtnMoveTrackUp_Click;

            _btnMoveTrackDown = CreateButton("下移", false);
            _btnMoveTrackDown.Click += BtnMoveTrackDown_Click;

            _btnRemoveAudio = CreateButton("移除选中", false);
            _btnRemoveAudio.Click += BtnRemoveAudio_Click;

            _btnClearAudio = CreateButton("清空列表", false);
            _btnClearAudio.Click += BtnClearAudio_Click;

            topBar.Controls.Add(_btnAddAudio);
            topBar.Controls.Add(_btnMoveTrackUp);
            topBar.Controls.Add(_btnMoveTrackDown);
            topBar.Controls.Add(_btnRemoveAudio);
            topBar.Controls.Add(_btnClearAudio);

            _lvAudioTracks = new ListView();
            _lvAudioTracks.Dock = DockStyle.Fill;
            _lvAudioTracks.View = View.Details;
            _lvAudioTracks.FullRowSelect = true;
            _lvAudioTracks.GridLines = true;
            _lvAudioTracks.HideSelection = false;
            _lvAudioTracks.AllowDrop = true;
            _lvAudioTracks.Columns.Add("轨号", S(58));
            _lvAudioTracks.Columns.Add("曲目名称（双击修改）", S(230));
            _lvAudioTracks.Columns.Add("时长", S(76));
            _lvAudioTracks.Columns.Add("规格 / 转换方式", S(180));
            _lvAudioTracks.Columns.Add("源文件路径", S(280));
            _lvAudioTracks.DragEnter += LvAudioTracks_DragEnter;
            _lvAudioTracks.DragDrop += LvAudioTracks_DragDrop;
            _lvAudioTracks.DoubleClick += LvAudioTracks_DoubleClick;

            // 使用 TableLayoutPanel 自适应高 DPI，绝不截断、绝不重叠
            TableLayoutPanel bottomPanel = new TableLayoutPanel();
            bottomPanel.Dock = DockStyle.Bottom;
            bottomPanel.AutoSize = true;
            bottomPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            bottomPanel.ColumnCount = 1;
            bottomPanel.RowCount = 4;
            bottomPanel.Padding = new Padding(0, S(10), 0, 0);
            bottomPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            // 第1行：专辑名称 + 艺术家 + 曲间停顿
            TableLayoutPanel row1 = new TableLayoutPanel();
            row1.Dock = DockStyle.Fill;
            row1.AutoSize = true;
            row1.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row1.ColumnCount = 6;
            row1.Margin = new Padding(0, 0, 0, S(8));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(150)));

            Label lblAlbum = new Label();
            lblAlbum.Text = "专辑名称：";
            lblAlbum.AutoSize = true;
            lblAlbum.Anchor = AnchorStyles.Left;
            lblAlbum.Margin = new Padding(0, 0, S(4), 0);

            _txtAlbumTitle = new TextBox();
            _txtAlbumTitle.Text = "My Audio CD";
            _txtAlbumTitle.Dock = DockStyle.Fill;
            _txtAlbumTitle.MinimumSize = new Size(S(180), 0);
            _txtAlbumTitle.Margin = new Padding(0, S(2), S(14), S(2));

            Label lblPerformer = new Label();
            lblPerformer.Text = "艺术家：";
            lblPerformer.AutoSize = true;
            lblPerformer.Anchor = AnchorStyles.Left;
            lblPerformer.Margin = new Padding(0, 0, S(4), 0);

            _txtAlbumPerformer = new TextBox();
            _txtAlbumPerformer.Text = "";
            _txtAlbumPerformer.Dock = DockStyle.Fill;
            _txtAlbumPerformer.MinimumSize = new Size(S(180), 0);
            _txtAlbumPerformer.Margin = new Padding(0, S(2), S(14), S(2));

            Label lblGap = new Label();
            lblGap.Text = "曲间停顿：";
            lblGap.AutoSize = true;
            lblGap.Anchor = AnchorStyles.Left;
            lblGap.Margin = new Padding(0, 0, S(4), 0);

            _cmbPregap = new ComboBox();
            _cmbPregap.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbPregap.Dock = DockStyle.Fill;
            _cmbPregap.Margin = new Padding(0, S(2), 0, S(2));
            _cmbPregap.Items.Add("2 秒（标准）");
            _cmbPregap.Items.Add("0 秒（无缝）");
            _cmbPregap.SelectedIndex = 0;
            _cmbPregap.SelectedIndexChanged += delegate { UpdateAudioDurationSummary(); };

            row1.Controls.Add(lblAlbum, 0, 0);
            row1.Controls.Add(_txtAlbumTitle, 1, 0);
            row1.Controls.Add(lblPerformer, 2, 0);
            row1.Controls.Add(_txtAlbumPerformer, 3, 0);
            row1.Controls.Add(lblGap, 4, 0);
            row1.Controls.Add(_cmbPregap, 5, 0);

            // 第2行：镜像格式 + 总时长
            TableLayoutPanel row2 = new TableLayoutPanel();
            row2.Dock = DockStyle.Fill;
            row2.AutoSize = true;
            row2.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row2.ColumnCount = 3;
            row2.Margin = new Padding(0, 0, 0, S(8));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(310)));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label lblFormat = new Label();
            lblFormat.Text = "镜像格式：";
            lblFormat.AutoSize = true;
            lblFormat.Anchor = AnchorStyles.Left;
            lblFormat.Margin = new Padding(0, 0, S(4), 0);

            _cmbAudioFormat = new ComboBox();
            _cmbAudioFormat.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbAudioFormat.Dock = DockStyle.Fill;
            _cmbAudioFormat.Margin = new Padding(0, S(2), S(16), S(2));
            _cmbAudioFormat.Items.Add("整轨 WAV + CUE（EAC / ImgBurn 推荐）");
            _cmbAudioFormat.Items.Add("BIN + CUE（纯 CD-DA 音轨镜像）");
            _cmbAudioFormat.SelectedIndex = 0;

            _lblAudioTotalDuration = new Label();
            _lblAudioTotalDuration.Text = "总时长：00:00 / 80:00（标准 700MB CD-R）";
            _lblAudioTotalDuration.AutoSize = true;
            _lblAudioTotalDuration.Anchor = AnchorStyles.Left;
            _lblAudioTotalDuration.ForeColor = Color.FromArgb(60, 60, 60);

            row2.Controls.Add(lblFormat, 0, 0);
            row2.Controls.Add(_cmbAudioFormat, 1, 0);
            row2.Controls.Add(_lblAudioTotalDuration, 2, 0);

            // 第3行：进度条 + 生成按钮
            TableLayoutPanel row3 = new TableLayoutPanel();
            row3.Dock = DockStyle.Fill;
            row3.AutoSize = true;
            row3.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row3.ColumnCount = 2;
            row3.Margin = new Padding(0, 0, 0, S(6));
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _audioProgressBar = new ProgressBar();
            _audioProgressBar.Dock = DockStyle.Fill;
            _audioProgressBar.Height = S(26);
            _audioProgressBar.Margin = new Padding(0, S(4), S(12), S(4));
            _audioProgressBar.Minimum = 0;
            _audioProgressBar.Maximum = 100;

            _btnCreateAudioCd = CreateButton("生成音乐 CD 镜像", true);
            _btnCreateAudioCd.MinimumSize = new Size(S(165), S(34));
            _btnCreateAudioCd.Margin = new Padding(0);
            _btnCreateAudioCd.Click += BtnCreateAudioCd_Click;

            row3.Controls.Add(_audioProgressBar, 0, 0);
            row3.Controls.Add(_btnCreateAudioCd, 1, 0);

            // 第4行：提示文本
            _lblAudioStatus = new Label();
            _lblAudioStatus.Text = "提示：拖入 WAV/FLAC/DSF/DFF/MP3 等音乐文件排序后生成，拷到台式机用 EAC 加载 .cue 即可直接刻录。";
            _lblAudioStatus.ForeColor = Color.FromArgb(90, 90, 90);
            _lblAudioStatus.AutoSize = true;
            _lblAudioStatus.Margin = new Padding(0, S(2), 0, S(2));

            bottomPanel.Controls.Add(row1, 0, 0);
            bottomPanel.Controls.Add(row2, 0, 1);
            bottomPanel.Controls.Add(row3, 0, 2);
            bottomPanel.Controls.Add(_lblAudioStatus, 0, 3);

            page.Controls.Add(_lvAudioTracks);
            page.Controls.Add(topBar);
            page.Controls.Add(bottomPanel);
        }

        private void BtnAddAudio_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "选择要制作音乐 CD 的音频文件";
                ofd.Filter = "音频文件 (*.wav;*.flac;*.dsf;*.dff;*.mp3;*.m4a;*.ape;*.ogg;*.wma;*.aiff;*.wv)|*.wav;*.flac;*.dsf;*.dff;*.mp3;*.m4a;*.ape;*.ogg;*.wma;*.aiff;*.aif;*.wv;*.aac;*.opus|DSD 音频文件 (*.dsf;*.dff)|*.dsf;*.dff|所有文件 (*.*)|*.*";
                ofd.Multiselect = true;
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    AddAudioPaths(ofd.FileNames);
                }
            }
        }

        private void LvAudioTracks_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
            }
            else
            {
                e.Effect = DragDropEffects.None;
            }
        }

        private void LvAudioTracks_DragDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] paths = (string[])e.Data.GetData(DataFormats.FileDrop);
                AddAudioPaths(paths);
            }
        }

        private void AddAudioPaths(string[] rawPaths)
        {
            if (rawPaths == null || rawPaths.Length == 0)
            {
                return;
            }

            List<string> audioFiles = new List<string>();
            foreach (string p in rawPaths)
            {
                if (Directory.Exists(p))
                {
                    string[] dirFiles = Directory.GetFiles(p, "*.*", SearchOption.TopDirectoryOnly);
                    Array.Sort(dirFiles, StringComparer.OrdinalIgnoreCase);
                    foreach (string df in dirFiles)
                    {
                        if (AudioCdCreator.IsSupportedAudioFile(df))
                        {
                            audioFiles.Add(df);
                        }
                    }

                    if (_audioTracks.Count == 0 && _txtAlbumTitle.Text == "My Audio CD")
                    {
                        string folderName = Path.GetFileName(p.TrimEnd('\\'));
                        if (!string.IsNullOrEmpty(folderName))
                        {
                            _txtAlbumTitle.Text = folderName;
                        }
                    }
                }
                else if (File.Exists(p) && AudioCdCreator.IsSupportedAudioFile(p))
                {
                    audioFiles.Add(p);
                }
            }

            if (audioFiles.Count == 0)
            {
                MessageBox.Show(this, "未找到支持的音频文件（支持 WAV / FLAC / DSF / DFF / MP3 / M4A / APE 等）。",
                    "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Cursor = Cursors.WaitCursor;
            try
            {
                foreach (string file in audioFiles)
                {
                    if (_audioTracks.Count >= 99)
                    {
                        MessageBox.Show(this, "标准音乐 CD 最多支持 99 首音轨，多余曲目已跳过。",
                            "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        break;
                    }

                    try
                    {
                        AudioTrackItem track = AudioCdCreator.InspectTrack(file);
                        _audioTracks.Add(track);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, ex.Message, "无法添加音频", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                RefreshAudioTrackList(-1);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void BtnMoveTrackUp_Click(object sender, EventArgs e)
        {
            if (_lvAudioTracks.SelectedIndices.Count != 1)
            {
                return;
            }
            int idx = _lvAudioTracks.SelectedIndices[0];
            if (idx <= 0)
            {
                return;
            }
            AudioTrackItem item = _audioTracks[idx];
            _audioTracks.RemoveAt(idx);
            _audioTracks.Insert(idx - 1, item);
            RefreshAudioTrackList(idx - 1);
        }

        private void BtnMoveTrackDown_Click(object sender, EventArgs e)
        {
            if (_lvAudioTracks.SelectedIndices.Count != 1)
            {
                return;
            }
            int idx = _lvAudioTracks.SelectedIndices[0];
            if (idx < 0 || idx >= _audioTracks.Count - 1)
            {
                return;
            }
            AudioTrackItem item = _audioTracks[idx];
            _audioTracks.RemoveAt(idx);
            _audioTracks.Insert(idx + 1, item);
            RefreshAudioTrackList(idx + 1);
        }

        private void BtnRemoveAudio_Click(object sender, EventArgs e)
        {
            if (_lvAudioTracks.SelectedIndices.Count == 0)
            {
                return;
            }
            List<int> indices = new List<int>();
            foreach (int idx in _lvAudioTracks.SelectedIndices)
            {
                indices.Add(idx);
            }
            indices.Sort();
            for (int i = indices.Count - 1; i >= 0; i--)
            {
                _audioTracks.RemoveAt(indices[i]);
            }
            RefreshAudioTrackList(-1);
        }

        private void BtnClearAudio_Click(object sender, EventArgs e)
        {
            _audioTracks.Clear();
            RefreshAudioTrackList(-1);
        }

        private void LvAudioTracks_DoubleClick(object sender, EventArgs e)
        {
            if (_isAudioBuilding || _lvAudioTracks.SelectedIndices.Count != 1)
            {
                return;
            }
            int idx = _lvAudioTracks.SelectedIndices[0];
            AudioTrackItem track = _audioTracks[idx];
            string newTitle = ShowInputDialog("编辑曲目名称（写入 CD-Text）", "曲目名称：", track.Title);
            if (newTitle != null)
            {
                track.Title = newTitle.Trim();
                RefreshAudioTrackList(idx);
            }
        }

        private string ShowInputDialog(string caption, string prompt, string defaultValue)
        {
            using (Form dlg = new Form())
            {
                dlg.Text = caption;
                dlg.AutoScaleMode = AutoScaleMode.None;
                dlg.ClientSize = new Size(S(440), S(135));
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.Font = Font;
                dlg.Padding = new Padding(S(14));

                TableLayoutPanel layout = new TableLayoutPanel();
                layout.Dock = DockStyle.Fill;
                layout.ColumnCount = 1;
                layout.RowCount = 3;
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

                Label lbl = new Label();
                lbl.Text = prompt;
                lbl.AutoSize = true;
                lbl.Margin = new Padding(0, 0, 0, S(6));

                TextBox tb = new TextBox();
                tb.Text = defaultValue ?? string.Empty;
                tb.Dock = DockStyle.Fill;
                tb.Margin = new Padding(0, 0, 0, S(12));

                FlowLayoutPanel btnPanel = new FlowLayoutPanel();
                btnPanel.Dock = DockStyle.Fill;
                btnPanel.FlowDirection = FlowDirection.RightToLeft;

                Button cancel = CreateButton("取消", false);
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Margin = new Padding(0);

                Button ok = CreateButton("确定", true);
                ok.DialogResult = DialogResult.OK;
                ok.Margin = new Padding(0, 0, S(8), 0);

                btnPanel.Controls.Add(cancel);
                btnPanel.Controls.Add(ok);

                layout.Controls.Add(lbl, 0, 0);
                layout.Controls.Add(tb, 0, 1);
                layout.Controls.Add(btnPanel, 0, 2);

                dlg.Controls.Add(layout);
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;

                return dlg.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
            }
        }

        private void RefreshAudioTrackList(int selectIndex)
        {
            _lvAudioTracks.BeginUpdate();
            _lvAudioTracks.Items.Clear();

            for (int i = 0; i < _audioTracks.Count; i++)
            {
                AudioTrackItem t = _audioTracks[i];
                ListViewItem lvi = new ListViewItem(string.Format("{0:D2}", i + 1));
                lvi.SubItems.Add(t.Title);
                lvi.SubItems.Add(AudioCdCreator.FormatDuration(t.DurationSeconds));
                lvi.SubItems.Add(t.FormatInfo);
                lvi.SubItems.Add(t.FilePath);
                lvi.Tag = t;
                _lvAudioTracks.Items.Add(lvi);
            }

            if (selectIndex >= 0 && selectIndex < _lvAudioTracks.Items.Count)
            {
                _lvAudioTracks.Items[selectIndex].Selected = true;
                _lvAudioTracks.Items[selectIndex].Focused = true;
                _lvAudioTracks.EnsureVisible(selectIndex);
            }

            _lvAudioTracks.EndUpdate();
            UpdateAudioDurationSummary();
        }

        private void UpdateAudioDurationSummary()
        {
            double totalSeconds = 0;
            foreach (AudioTrackItem t in _audioTracks)
            {
                totalSeconds += t.DurationSeconds;
            }
            int pregapSec = (_cmbPregap.SelectedIndex == 0) ? 2 : 0;
            if (_audioTracks.Count > 1 && pregapSec > 0)
            {
                totalSeconds += (_audioTracks.Count - 1) * pregapSec;
            }

            string formatted = AudioCdCreator.FormatDuration(totalSeconds);
            if (totalSeconds > AudioCdCreator.MaxStandardCdSeconds)
            {
                _lblAudioTotalDuration.ForeColor = Color.Red;
                _lblAudioTotalDuration.Text = string.Format("总时长：{0}（已超过 80:00 标准 CD-R 上限！）", formatted);
            }
            else
            {
                _lblAudioTotalDuration.ForeColor = Color.FromArgb(60, 60, 60);
                _lblAudioTotalDuration.Text = string.Format("总时长：{0} / 80:00（标准 700MB CD-R，共 {1} 首）",
                    formatted, _audioTracks.Count);
            }
        }

        private async void BtnCreateAudioCd_Click(object sender, EventArgs e)
        {
            if (_isAudioBuilding)
            {
                if (_audioBuildCts != null)
                {
                    _audioBuildCts.Cancel();
                    _lblAudioStatus.Text = "正在取消生成...";
                }
                return;
            }

            if (_audioTracks.Count == 0)
            {
                MessageBox.Show(this, "请先添加至少一首音乐文件。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int pregapSec = (_cmbPregap.SelectedIndex == 0) ? 2 : 0;
            double totalSeconds = 0;
            foreach (AudioTrackItem t in _audioTracks)
            {
                totalSeconds += t.DurationSeconds;
            }
            if (_audioTracks.Count > 1 && pregapSec > 0)
            {
                totalSeconds += (_audioTracks.Count - 1) * pregapSec;
            }

            if (totalSeconds > AudioCdCreator.MaxStandardCdSeconds)
            {
                DialogResult warn = MessageBox.Show(
                    this,
                    string.Format("当前总时长为 {0}，已超过标准 80 分钟 CD-R 容量，普通光盘可能无法刻录。\n确定仍要继续生成吗？",
                        AudioCdCreator.FormatDuration(totalSeconds)),
                    "时长超限提示",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (warn != DialogResult.Yes)
                {
                    return;
                }
            }

            AudioCdImageFormat format = (_cmbAudioFormat.SelectedIndex == 0)
                ? AudioCdImageFormat.WavAndCue
                : AudioCdImageFormat.BinAndCue;

            string albumTitle = _txtAlbumTitle.Text.Trim();
            string albumPerformer = _txtAlbumPerformer.Text.Trim();
            string defaultFileName = string.IsNullOrEmpty(albumTitle) ? "AudioCD" : albumTitle;
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                defaultFileName = defaultFileName.Replace(c, '_');
            }

            string outputCuePath;
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "保存音乐 CD 镜像（将同时生成 .cue 和音频镜像文件）";
                sfd.Filter = "音乐 CD 镜像表 (*.cue)|*.cue";
                sfd.FileName = defaultFileName + ".cue";
                if (sfd.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                outputCuePath = sfd.FileName;
            }

            List<AudioTrackItem> snapshot = new List<AudioTrackItem>(_audioTracks);
            _audioBuildCts = new CancellationTokenSource();
            SetAudioBuildUiState(true);

            try
            {
                await Task.Run(delegate
                {
                    AudioCdCreator.CreateAudioCdImage(
                        snapshot,
                        albumTitle,
                        albumPerformer,
                        pregapSec,
                        format,
                        outputCuePath,
                        delegate(int percent, string status)
                        {
                            BeginInvoke((Action)delegate
                            {
                                _audioProgressBar.Value = Math.Max(0, Math.Min(100, percent));
                                _lblAudioStatus.Text = status;
                            });
                        },
                        _audioBuildCts.Token);
                });

                string audioFile = Path.Combine(
                    Path.GetDirectoryName(outputCuePath) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(outputCuePath) + (format == AudioCdImageFormat.WavAndCue ? ".wav" : ".bin"));

                _lblAudioStatus.ForeColor = Color.FromArgb(0, 128, 0);
                _lblAudioStatus.Text = "生成成功：" + outputCuePath;

                DialogResult openDir = MessageBox.Show(
                    this,
                    string.Format(
                        "音乐 CD 镜像已生成成功！\n\n1. {0}\n2. {1}\n\n将这两个文件一起拷到台式机，用 EAC（Write CD-R -> Load CUE Sheet）或 ImgBurn 加载 .cue 即可直接刻录。\n\n是否立即打开输出文件夹？",
                        Path.GetFileName(outputCuePath),
                        Path.GetFileName(audioFile)),
                    "生成完成",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (openDir == DialogResult.Yes)
                {
                    Process.Start("explorer.exe", "/select,\"" + outputCuePath + "\"");
                }
            }
            catch (OperationCanceledException)
            {
                _audioProgressBar.Value = 0;
                _lblAudioStatus.ForeColor = Color.FromArgb(160, 100, 0);
                _lblAudioStatus.Text = "已取消生成音乐 CD 镜像。";
            }
            catch (Exception ex)
            {
                _audioProgressBar.Value = 0;
                _lblAudioStatus.ForeColor = Color.Red;
                _lblAudioStatus.Text = "生成失败：" + ex.Message;
                MessageBox.Show(this, "生成音乐 CD 镜像失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (_audioBuildCts != null)
                {
                    _audioBuildCts.Dispose();
                    _audioBuildCts = null;
                }
                SetAudioBuildUiState(false);
            }
        }

        private void SetAudioBuildUiState(bool building)
        {
            _isAudioBuilding = building;
            _btnAddAudio.Enabled = !building;
            _btnMoveTrackUp.Enabled = !building;
            _btnMoveTrackDown.Enabled = !building;
            _btnRemoveAudio.Enabled = !building;
            _btnClearAudio.Enabled = !building;
            _txtAlbumTitle.Enabled = !building;
            _txtAlbumPerformer.Enabled = !building;
            _cmbPregap.Enabled = !building;
            _cmbAudioFormat.Enabled = !building;
            _lvAudioTracks.AllowDrop = !building;

            if (building)
            {
                _audioProgressBar.Value = 0;
                _lblAudioStatus.ForeColor = Color.FromArgb(40, 40, 40);
                _btnCreateAudioCd.Text = "取消生成";
                _btnCreateAudioCd.BackColor = Color.FromArgb(200, 50, 50);
                _btnCreateAudioCd.FlatAppearance.BorderColor = Color.FromArgb(170, 35, 35);
            }
            else
            {
                _btnCreateAudioCd.Text = "生成音乐 CD 镜像";
                _btnCreateAudioCd.BackColor = Color.FromArgb(0, 120, 215);
                _btnCreateAudioCd.FlatAppearance.BorderColor = Color.FromArgb(0, 102, 184);
            }
        }

        #endregion

        #region 历史路径记录

        private void LoadHistory()
        {
            try
            {
                if (!File.Exists(_historyFilePath))
                {
                    return;
                }
                string[] lines = File.ReadAllLines(_historyFilePath);
                foreach (string line in lines)
                {
                    string trimmed = line.Trim();
                    if (!string.IsNullOrEmpty(trimmed) && File.Exists(trimmed))
                    {
                        _knownIsoPaths.Add(trimmed);
                    }
                }
            }
            catch
            {
            }
        }

        private void SaveHistory()
        {
            try
            {
                string dir = Path.GetDirectoryName(_historyFilePath);
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                List<string> valid = new List<string>();
                foreach (string p in _knownIsoPaths)
                {
                    if (File.Exists(p))
                    {
                        valid.Add(p);
                    }
                }
                File.WriteAllLines(_historyFilePath, valid.ToArray());
            }
            catch
            {
            }
        }

        #endregion
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Coffer.Core.IO;
using Coffer.Core.Results;
using Coffer.Core.Services;
using Coffer.Core.Time;
using Coffer.Features;
using Coffer.Infrastructure;
using Coffer.Jobs;

namespace Coffer
{
    /// <summary>
    /// 主窗口：左边一列页签，六页共用一套任务队列。
    /// 控件都在 MainForm.Designer.cs 里摆好、事件也在那儿接好，这里只放点下去之后要干的事。
    /// </summary>
    public partial class MainForm : Form
    {
        private readonly AppHost? _host;
        private BatchRunner _encBatch = null!;
        private BatchRunner _decBatch = null!;
        private BatchRunner _arcBatch = null!;
        private BatchRunner _skillBatch = null!;
        private BatchRunner _proBatch = null!;
        private Icon? _smallIcon;
        private Icon? _railLogo;
        private UiScale? _uiScale;

        /// <summary>界面里显示的版本号取自程序集，免得升级后状态栏还写着旧版本。</summary>
        private static readonly string VersionText =
            typeof(MainForm).Assembly.GetName().Version is { } version ? version.ToString(3) : "2.0.0";

        public MainForm()
            : this(null)
        {
        }

        public MainForm(AppHost? host)
        {
            InitializeComponent();
            _railLogo = LoadIconAt(new Size(40, 40));

            Icon = LoadWindowIcon();

            if (host is null)
            {
                // 设计器只是 new 一个窗体看看样子，运行期的东西一样都不碰
                return;
            }

            _host = host;

            _encBatch = new BatchRunner(host, "加密", _encBanner, _encProgress, _encPrimary, _encCancel, _encClear, SetEncryptInputsEnabled, OnEncryptBatchFinished);
            _decBatch = new BatchRunner(host, "解密", _decBanner, _decProgress, _decPrimary, _decCancel, _decClear, SetDecryptInputsEnabled, OnDecryptBatchFinished);
            _arcBatch = new BatchRunner(host, "压缩", _arcBanner, _arcProgress, _arcPrimary, _arcCancel, _arcClear, SetArchiveInputsEnabled, OnArchiveBatchFinished);
            _skillBatch = new BatchRunner(host, "Skill", _skillBanner, _skillProgress, _skillPrimary, _skillCancel, _skillClear, SetSkillInputsEnabled, OnSkillBatchFinished);
            _proBatch = new BatchRunner(host, "程序保护", _proBanner, _proProgress, _proPrimary, _proCancel, _proClear, SetProtectInputsEnabled, OnProtectBatchFinished);

            _encExpiry.Value = DateTime.Now.AddDays(7);
            _decOverwrite.Checked = host.Settings.OverwriteExisting;
            _arcOverwrite.Checked = host.Settings.OverwriteExisting;
            _skillOverwrite.Checked = host.Settings.OverwriteExisting;
            _proOverwrite.Checked = host.Settings.OverwriteExisting;
            RestoreSettings(host);
            ApplyArchiveMode();
            ApplySkillMode();
            WireEnterSubmit();
            _abtIcon.Image = LoadAppIcon();

            _statusTimer.Start();
            ActiveControl = null;
        }


        /// <summary>侧栏品牌区与底部版本信息，全部矢量绘制，不依赖位图资源。</summary>
        private void OnRailPaint(object? sender, PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;

            using (var fill = new SolidBrush(Theme.Rail))
            {
                graphics.FillRectangle(fill, _railNav.ClientRectangle);
            }

            int pad = Theme.S(20);
            int logoSize = Theme.S(40);
            if (_railLogo is not null)
            {
                graphics.DrawIcon(_railLogo, new Rectangle(pad, Theme.S(26), logoSize, logoSize));
            }

            using var titleFont = new Font("Microsoft YaHei UI", 15F * Theme.FontScale, FontStyle.Bold, GraphicsUnit.Point);
            using var smallFont = new Font("Microsoft YaHei UI", 8.25F * Theme.FontScale, FontStyle.Regular, GraphicsUnit.Point);

            TextRenderer.DrawText(
                graphics,
                "Coffer",
                titleFont,
                new Rectangle(pad + logoSize + Theme.S(10), Theme.S(24), _rail.Width - pad - logoSize - Theme.S(10), Theme.S(30)),
                Theme.RailTextSelected,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(
                graphics,
                "本地文件保险箱",
                smallFont,
                new Rectangle(pad + logoSize + Theme.S(10), Theme.S(52), _rail.Width - pad - logoSize - Theme.S(10), Theme.S(20)),
                Theme.RailTextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            using (var divider = new Pen(Theme.RailDivider))
            {
                graphics.DrawLine(divider, pad, Theme.S(96), _rail.Width - pad, Theme.S(96));
            }

            TextRenderer.DrawText(
                graphics,
                $"v{VersionText}",
                smallFont,
                new Rectangle(pad, _railNav.Height - Theme.S(56), _railNav.Width - pad * 2, Theme.S(20)),
                Theme.RailText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(
                graphics,
                "AES-256 · 本机处理",
                smallFont,
                new Rectangle(pad, _railNav.Height - Theme.S(36), _railNav.Width - pad * 2, Theme.S(20)),
                Theme.RailTextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        /// <summary>把上次的设置接回来：以前只写不读，等于白存。</summary>
        private void RestoreSettings(AppHost host)
        {
            _encNeverExpires.Checked = host.Settings.NeverExpires;

            RestoreDirectory(host.Settings.LastEncryptOutput, _encOutput);
            RestoreDirectory(host.Settings.LastDecryptOutput, _decOutput);

            string? lastSource = host.Settings.LastArchiveSource;
            if (!string.IsNullOrWhiteSpace(lastSource) && Directory.Exists(lastSource))
            {
                _arcSourceFolder.SetPaths(new[] { lastSource });
            }

            RestoreDirectory(host.Settings.LastArchiveOutput, _arcCompressOutput);
            RestoreDirectory(host.Settings.LastArchiveOutput, _arcDecompressOutput);

            string? lastSkillSource = host.Settings.LastSkillSource;
            if (!string.IsNullOrWhiteSpace(lastSkillSource) && Directory.Exists(lastSkillSource))
            {
                _skillSourceFolder.SetPaths(new[] { lastSkillSource });
            }

            string? lastSkillPackage = host.Settings.LastSkillPackage;
            if (!string.IsNullOrWhiteSpace(lastSkillPackage) && File.Exists(lastSkillPackage))
            {
                _skillPackageFile.SetPaths(new[] { lastSkillPackage });
            }

            RestoreDirectory(host.Settings.LastSkillOutput, _skillPackOutput);
            RestoreDirectory(host.Settings.LastSkillOutput, _skillUnpackOutput);

            string? lastProtectInput = host.Settings.LastProtectInput;
            if (!string.IsNullOrWhiteSpace(lastProtectInput) && File.Exists(lastProtectInput))
            {
                _proInput.SetPaths(new[] { lastProtectInput });
            }

            RestoreDirectory(host.Settings.LastProtectOutput, _proOutput);
        }

        private static void RestoreDirectory(string? path, PathPicker picker)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                picker.SetPaths(new[] { path });
            }
        }

        public int TabCount => _tabMain.TabPages.Count;

        /// <summary>供自检与截图脚本切换页签。</summary>
        public void SelectPage(int index)
        {
            if (index >= 0 && index < _tabMain.TabPages.Count)
            {
                _tabMain.SelectedIndex = index;
                ActiveControl = null;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null;
            RefreshStatus();
        }

        /// <summary>设计器宿主里只做可视化摆放，不运行缩放、图标注入等运行期逻辑。</summary>
        private bool IsDesignTime => LicenseManager.UsageMode == LicenseUsageMode.Designtime || DesignMode;

        private void OnRailResize(object? sender, EventArgs e) => _railNav.Invalidate();
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (IsDesignTime)
            {
                return;
            }

            // 设计器里是 96 DPI 的绝对坐标，这里按屏幕与系统缩放统一乘一个倍率
            _uiScale = new UiScale(this);
            _uiScale.Refresh();
            CenterToScreen();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (IsDesignTime)
            {
                return;
            }

            _uiScale?.Refresh();
            CenterToScreen();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (IsDesignTime)
            {
                return;
            }

            // Icon 属性只会挑一个大图标；标题栏那 16px 得单独塞，不然是缩放出来的糊图
            Icon? small = LoadIconAt(SystemInformation.SmallIconSize);
            _smallIcon?.Dispose();
            _smallIcon = small;
            SendMessage(Handle, SetIconMessage, IconSmall, small.Handle);
        }

        private static Icon LoadWindowIcon() => LoadIconAt(SystemInformation.IconSize);

        private static Icon LoadIconAt(Size size)
        {
            using Stream? stream = typeof(MainForm).Assembly.GetManifestResourceStream("Coffer.icon.ico");
            return stream is null ? SystemIcons.Application : new Icon(stream, size);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private const int SetIconMessage = 0x0080;
        private static readonly IntPtr IconSmall = IntPtr.Zero;

        private void OnFormKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D6)
            {
                SelectPage(e.KeyCode - Keys.D1);
                e.Handled = true;
            }
        }

        private void OnFormClosing(object? sender, FormClosingEventArgs e)
        {
            if (_host is null)
            {
                return;
            }

            if (_host.Jobs.IsBusy || _host.Jobs.PendingCount > 0)
            {
                DialogResult answer = MessageBox.Show(
                    this,
                    "还有任务正在执行，退出会中断当前文件处理。\r\n确定要退出吗？",
                    "Coffer",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);

                if (answer != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }

            _statusTimer.Stop();
            _host.SaveSettings();
        }

        // ── 页签与状态栏 ───────────────────────────────────────────────

        /// <summary>把侧栏各项的选中态对齐到当前页。</summary>
        private void UpdateNav()
        {
            int index = _tabMain.SelectedIndex;
            _navEncrypt.Selected = index == 0;
            _navDecrypt.Selected = index == 1;
            _navArchive.Selected = index == 2;
            _navSkill.Selected = index == 3;
            _navProtect.Selected = index == 4;
            _navAbout.Selected = index == 5;
        }

        private void OnNavEncryptClick(object? sender, EventArgs e) => SelectPage(0);

        private void OnNavDecryptClick(object? sender, EventArgs e) => SelectPage(1);

        private void OnNavArchiveClick(object? sender, EventArgs e) => SelectPage(2);

        private void OnNavSkillClick(object? sender, EventArgs e) => SelectPage(3);

        private void OnNavProtectClick(object? sender, EventArgs e) => SelectPage(4);

        private void OnNavAboutClick(object? sender, EventArgs e) => SelectPage(5);

        private void OnPageChanged(object? sender, EventArgs e) => UpdateNav();

        private void OnStatusBarPaint(object? sender, PaintEventArgs e)
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, _statusBar.Width, 0);
        }

        private void OnStatusTimerTick(object? sender, EventArgs e) => RefreshStatus();

        private void RefreshStatus()
        {
            if (_host is null)
            {
                return;
            }

            int pending = _host.Jobs.PendingCount;
            bool busy = _host.Jobs.IsBusy || pending > 0;

            string left = busy ? "正在处理，请勿关闭程序" : "就绪";
            string right = busy
                ? $"队列：运行 {(_host.Jobs.IsBusy ? 1 : 0)} · 等待 {pending}"
                : $"队列空闲 · Coffer {VersionText}";

            // 定时器每 400ms 敲一次，内容没变就别再排版重绘
            if (_statusLeft.Text != left)
            {
                _statusLeft.Text = left;
            }

            if (_statusRight.Text != right)
            {
                _statusRight.Text = right;
            }
        }

        // ── 加密页 ───────────────────────────────────────────────────

        private void OnEncryptClick(object? sender, EventArgs e)
        {
            if (_encBatch.Busy || !TryValidateEncryptInputs(out string password, out DateTime expiry, out bool neverExpires, out string outputDirectory))
            {
                return;
            }

            string? sfxIcon = null;
            if (_encSfx.Checked)
            {
                _encIcon.SetError(false);
                if (_encIcon.HasSelection)
                {
                    sfxIcon = _encIcon.Paths[0];
                    if (!IconPatcher.TryLoad(sfxIcon, out _, out string? iconError))
                    {
                        _encIcon.SetError(true);
                        _encBatch.ShowError("图标文件无效：" + iconError);
                        _encIcon.FocusInput();
                        return;
                    }
                }
            }

            _host!.Settings.LastEncryptOutput = outputDirectory;
            _host.Settings.NeverExpires = _encNeverExpires.Checked;
            _host.SaveSettings();

            List<JobRequest> requests;
            if (_encSfx.Checked)
            {
                // 自包含加密包：单个文件输出 <名称>-sfx.exe；多选先打 zip 再封装成 Coffer-加密包.exe
                string outputExe = BuildSfxOutputPath(outputDirectory, _encFiles.Paths);
                requests = new List<JobRequest>
                {
                    new SfxJob(_encFiles.Paths.ToArray(), outputExe, password, expiry, neverExpires, IconPath: sfxIcon),
                };
                _encBatch.SuccessMessage = "已完成：自包含加密包已生成，双击输入密码即可解包。";
            }
            else
            {
                requests = new List<JobRequest>();
                foreach (string path in _encFiles.Paths)
                {
                    requests.Add(new EncryptJob(new EncryptRequest(path, outputDirectory, password, expiry, neverExpires)));
                }

                _encBatch.SuccessMessage = null;
            }

            // 密码不驻留在界面控件里，入队后立即清空
            ClearPasswordFields();

            _encBatch.Start(requests, outputDirectory);
        }

        private void OnEncryptCancelClick(object? sender, EventArgs e) => _encBatch.CancelAll();

        private void OnEncryptClearClick(object? sender, EventArgs e)
        {
            _encFiles.Clear();
            _encOutput.Clear();
            ClearPasswordFields();
            _encNeverExpires.Checked = false;
            _encExpiry.Value = DateTime.Now.AddDays(7);
            _encFiles.SetError(false);
            _encOutput.SetError(false);
            _encPassword.IsError = false;
            _encConfirm.IsError = false;
            _encSfx.Checked = false;
            _encIconLabel.Enabled = false;
            _encIcon.Enabled = false;
            _encIcon.Clear();
            _encIcon.SetError(false);
            _encBatch.ClearBanner();
        }

        private void OnEncryptFilesChanged(object? sender, EventArgs e) => FillEncryptOutput();

        private void OnEncryptShowPasswordChanged(object? sender, EventArgs e) => SyncEncryptPasswordMask();

        private void OnEncryptNeverExpiresChanged(object? sender, EventArgs e)
            => _encExpiry.Enabled = !_encNeverExpires.Checked;

        private void OnEncryptSfxChanged(object? sender, EventArgs e)
        {
            bool iconEnabled = _encSfx.Checked && _encFiles.Enabled;
            _encIcon.Enabled = iconEnabled;
            _encIconLabel.Enabled = iconEnabled;
            _encIcon.SetError(false);
            _encPrimary.Text = _encSfx.Checked ? "生成加密包" : "开始加密";
            _encBatch?.ClearBanner();
        }

        private void OnEncryptIconChanged(object? sender, EventArgs e)
        {
            if (_encIconLabel is not null)
            {
                _encIcon.SetError(false);
                _encBatch?.ClearBanner();
            }
        }

        /// <summary>密码输入框按回车直接触发当前页的主操作，免去鼠标点按钮。</summary>
        private void WireEnterSubmit()
        {
            WireEnterSubmit(_encPassword.Input, () => OnEncryptClick(_encPrimary, EventArgs.Empty));
            WireEnterSubmit(_encConfirm.Input, () => OnEncryptClick(_encPrimary, EventArgs.Empty));
            WireEnterSubmit(_decPassword.Input, () => OnDecryptClick(_decPrimary, EventArgs.Empty));
            WireEnterSubmit(_skillPackPassword.Input, () => OnSkillClick(_skillPrimary, EventArgs.Empty));
            WireEnterSubmit(_skillPackConfirm.Input, () => OnSkillClick(_skillPrimary, EventArgs.Empty));
            WireEnterSubmit(_skillUnpackPassword.Input, () => OnSkillClick(_skillPrimary, EventArgs.Empty));
        }

        private static void WireEnterSubmit(TextBox input, Action submit)
        {
            input.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter)
                {
                    return;
                }

                e.Handled = true;
                e.SuppressKeyPress = true;
                submit();
            };
        }

        private void OnEncryptBatchFinished() => ClearPasswordFields();

        private void ClearPasswordFields()
        {
            // 只清加密页自己的两个框：加密跑完不该顺手把解密页里用户输入的密码抹掉
            _encPassword.Text = string.Empty;
            _encConfirm.Text = string.Empty;
            _encShowPassword.Checked = false;
        }

        private void SetEncryptInputsEnabled(bool enabled)
        {
            _encFiles.Enabled = enabled;
            _encOutput.Enabled = enabled;
            _encPassword.Enabled = enabled;
            _encConfirm.Enabled = enabled;
            _encShowPassword.Enabled = enabled;
            _encNeverExpires.Enabled = enabled;
            _encExpiry.Enabled = enabled && !_encNeverExpires.Checked;
            _encSfx.Enabled = enabled;
            _encIcon.Enabled = enabled && _encSfx.Checked;
            _encIconLabel.Enabled = _encIcon.Enabled;
        }

        private void SyncEncryptPasswordMask()
        {
            _encPassword.UseSystemPasswordChar = !_encShowPassword.Checked;
            _encConfirm.UseSystemPasswordChar = !_encShowPassword.Checked;
        }

        private void FillEncryptOutput()
        {
            if (!_encFiles.HasSelection || _encOutput.HasSelection)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(_encFiles.Paths[0]);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                _encOutput.SetPaths(new[] { directory });
            }
        }

        private bool TryValidateEncryptInputs(
            out string password,
            out DateTime expiry,
            out bool neverExpires,
            out string outputDirectory)
        {
            password = string.Empty;
            expiry = DateTime.MaxValue;
            neverExpires = false;
            outputDirectory = _encOutput.PrimaryPath ?? string.Empty;

            _encBatch.ClearBanner();
            _encFiles.SetError(false);
            _encOutput.SetError(false);
            _encPassword.IsError = false;
            _encConfirm.IsError = false;

            if (!_encFiles.HasSelection)
            {
                _encFiles.SetError(true);
                _encBatch.ShowError("请先选择要加密的文件，或直接把文件拖入输入框。");
                _encFiles.FocusInput();
                return false;
            }

            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                outputDirectory = Path.GetDirectoryName(_encFiles.Paths[0]) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(outputDirectory))
                {
                    _encOutput.SetError(true);
                    _encBatch.ShowError("请选择输出目录。");
                    return false;
                }

                _encOutput.SetPaths(new[] { outputDirectory });
            }

            password = _encPassword.Text;
            if (password.Length < 8)
            {
                _encPassword.IsError = true;
                _encBatch.ShowError("密码至少 8 位，建议混合大小写、数字与符号。");
                _encPassword.FocusInput();
                return false;
            }

            if (!string.Equals(password, _encConfirm.Text, StringComparison.Ordinal))
            {
                _encConfirm.IsError = true;
                _encBatch.ShowError("两次输入的密码不一致。");
                _encConfirm.FocusInput();
                return false;
            }

            neverExpires = _encNeverExpires.Checked;
            expiry = neverExpires ? DateTime.MaxValue : _encExpiry.Value;
            if (!neverExpires && expiry <= DateTime.Now.AddMinutes(1))
            {
                _encBatch.ShowError("许可时间必须晚于当前时间，或勾选「永不过期」。");
                return false;
            }

            return true;
        }

        private static string BuildSfxOutputPath(string directory, IReadOnlyList<string> inputs)
        {
            string stem = inputs.Count == 1
                ? Path.GetFileNameWithoutExtension(inputs[0]) + "-sfx"
                : "Coffer-加密包";
            return GetUniqueFilePath(directory, stem, ".exe");
        }

        private static string GetUniqueFilePath(string directory, string stem, string extension)
        {
            string candidate = Path.Combine(directory, stem + extension);
            int index = 2;
            while (File.Exists(candidate) || Directory.Exists(candidate))
            {
                candidate = Path.Combine(directory, $"{stem} ({index++}){extension}");
            }

            return candidate;
        }

        // ── 解密页 ───────────────────────────────────────────────────

        private void OnDecryptClick(object? sender, EventArgs e)
        {
            if (_decBatch.Busy || !TryBuildDecryptRequests(out List<JobRequest> requests, out string outputDirectory))
            {
                return;
            }

            _host!.Settings.LastDecryptOutput = outputDirectory;
            _host.Settings.OverwriteExisting = _decOverwrite.Checked;
            _host.SaveSettings();

            _decPassword.Text = string.Empty;
            _decShowPassword.Checked = false;

            _decBatch.Start(requests, outputDirectory);
        }

        private void OnDecryptCancelClick(object? sender, EventArgs e) => _decBatch.CancelAll();

        private void OnDecryptClearClick(object? sender, EventArgs e)
        {
            _decFiles.Clear();
            _decOutput.Clear();
            _decPassword.Text = string.Empty;
            _decShowPassword.Checked = false;
            _decFiles.SetError(false);
            _decOutput.SetError(false);
            _decPassword.IsError = false;
            _decBatch.ClearBanner();
        }

        private void OnDecryptFilesChanged(object? sender, EventArgs e) => FillDecryptOutput();

        private void OnDecryptShowPasswordChanged(object? sender, EventArgs e)
            => _decPassword.UseSystemPasswordChar = !_decShowPassword.Checked;

        private void OnDecryptBatchFinished()
        {
            _decPassword.Text = string.Empty;
            _decShowPassword.Checked = false;
        }

        private void SetDecryptInputsEnabled(bool enabled)
        {
            _decFiles.Enabled = enabled;
            _decOutput.Enabled = enabled;
            _decPassword.Enabled = enabled;
            _decShowPassword.Enabled = enabled;
            _decOverwrite.Enabled = enabled;
        }

        private void FillDecryptOutput()
        {
            if (!_decFiles.HasSelection || _decOutput.HasSelection)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(_decFiles.Paths[0]);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                _decOutput.SetPaths(new[] { directory });
            }
        }

        private bool TryBuildDecryptRequests(out List<JobRequest> requests, out string outputDirectory)
        {
            requests = new List<JobRequest>();
            outputDirectory = _decOutput.PrimaryPath ?? string.Empty;

            _decBatch.ClearBanner();
            _decFiles.SetError(false);
            _decOutput.SetError(false);
            _decPassword.IsError = false;

            if (!_decFiles.HasSelection)
            {
                _decFiles.SetError(true);
                _decBatch.ShowError("请先选择要解密的 .cfr 文件。");
                _decFiles.FocusInput();
                return false;
            }

            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                outputDirectory = Path.GetDirectoryName(_decFiles.Paths[0]) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(outputDirectory))
                {
                    _decOutput.SetError(true);
                    _decBatch.ShowError("请选择输出目录。");
                    return false;
                }

                _decOutput.SetPaths(new[] { outputDirectory });
            }

            string password = _decPassword.Text;
            if (password.Length == 0)
            {
                _decPassword.IsError = true;
                _decBatch.ShowError("请输入解密密码。");
                _decPassword.FocusInput();
                return false;
            }

            CollisionPolicy policy = _decOverwrite.Checked ? CollisionPolicy.Overwrite : CollisionPolicy.Rename;
            foreach (string path in _decFiles.Paths)
            {
                requests.Add(new DecryptJob(new DecryptRequest(path, outputDirectory, password, policy)));
            }

            return true;
        }

        // ── 打包解包页 ───────────────────────────────────────────────

        private void OnArchiveClick(object? sender, EventArgs e)
        {
            if (_arcBatch.Busy)
            {
                return;
            }

            if (_arcCompressOption.Checked)
            {
                StartCompress();
            }
            else
            {
                StartDecompress();
            }
        }

        private void OnArchiveCancelClick(object? sender, EventArgs e) => _arcBatch.CancelAll();

        private void OnArchiveModeChanged(object? sender, EventArgs e) => ApplyArchiveMode();

        private void OnArchiveClearClick(object? sender, EventArgs e)
        {
            _arcSourceFolder.Clear();
            _arcCompressOutput.Clear();
            _arcArchiveFile.Clear();
            _arcDecompressOutput.Clear();
            _arcSourceFolder.SetError(false);
            _arcCompressOutput.SetError(false);
            _arcArchiveFile.SetError(false);
            _arcDecompressOutput.SetError(false);
            _arcBatch.ClearBanner();
        }

        private void OnArchiveSourceChanged(object? sender, EventArgs e) => FillArchiveOutputFromSource();

        private void OnArchiveFileChanged(object? sender, EventArgs e) => FillArchiveOutputFromArchive();

        private void OnArchiveBatchFinished()
        {
        }

        private void SetArchiveInputsEnabled(bool enabled)
        {
            _arcCompressOption.Enabled = enabled;
            _arcDecompressOption.Enabled = enabled;
            _arcSourceFolder.Enabled = enabled;
            _arcCompressOutput.Enabled = enabled;
            _arcArchiveFile.Enabled = enabled;
            _arcDecompressOutput.Enabled = enabled;
            _arcOverwrite.Enabled = enabled;
        }

        private void ApplyArchiveMode()
        {
            bool compress = _arcCompressOption.Checked;
            _arcCompressGroup.Visible = compress;
            _arcDecompressGroup.Visible = !compress;
            _arcPrimary.Text = compress ? "开始压缩" : "开始解压";
            _arcBanner.Clear();
        }

        private void StartCompress()
        {
            _arcBatch.ClearBanner();
            _arcSourceFolder.SetError(false);
            _arcCompressOutput.SetError(false);

            if (!_arcSourceFolder.HasSelection)
            {
                _arcSourceFolder.SetError(true);
                _arcBatch.ShowError("请选择要压缩的文件夹。");
                return;
            }

            string source = _arcSourceFolder.Paths[0];
            string output = _arcCompressOutput.PrimaryPath ?? Directory.GetParent(source)?.FullName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(output))
            {
                _arcCompressOutput.SetError(true);
                _arcBatch.ShowError("请选择输出目录。");
                return;
            }

            if (IsInside(output, source))
            {
                _arcCompressOutput.SetError(true);
                _arcBatch.ShowError("输出目录不能位于待压缩文件夹内部，否则会把自己打进去。");
                return;
            }

            _arcCompressOutput.SetPaths(new[] { output });

            _host!.Settings.LastArchiveSource = source;
            _host.Settings.LastArchiveOutput = output;
            _host.SaveSettings();

            _arcBatch.Start(new JobRequest[] { new CompressJob(new CompressRequest(source, output)) }, output);
        }

        private void StartDecompress()
        {
            _arcBatch.ClearBanner();
            _arcArchiveFile.SetError(false);
            _arcDecompressOutput.SetError(false);

            if (!_arcArchiveFile.HasSelection)
            {
                _arcArchiveFile.SetError(true);
                _arcBatch.ShowError("请选择要解压的 .zip 压缩包。");
                return;
            }

            string archive = _arcArchiveFile.Paths[0];
            string output = _arcDecompressOutput.PrimaryPath ?? Path.GetDirectoryName(archive) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(output))
            {
                _arcDecompressOutput.SetError(true);
                _arcBatch.ShowError("请选择输出目录。");
                return;
            }

            _arcDecompressOutput.SetPaths(new[] { output });

            _host!.Settings.LastArchiveOutput = output;
            _host.Settings.OverwriteExisting = _arcOverwrite.Checked;
            _host.SaveSettings();

            CollisionPolicy policy = _arcOverwrite.Checked ? CollisionPolicy.Overwrite : CollisionPolicy.Rename;
            _arcBatch.Start(new JobRequest[] { new DecompressJob(new DecompressRequest(archive, output, policy)) }, output);
        }

        private void FillArchiveOutputFromSource()
        {
            if (!_arcSourceFolder.HasSelection || _arcCompressOutput.HasSelection)
            {
                return;
            }

            string? parent = Directory.GetParent(_arcSourceFolder.Paths[0])?.FullName;
            if (!string.IsNullOrWhiteSpace(parent))
            {
                _arcCompressOutput.SetPaths(new[] { parent });
            }
        }

        private void FillArchiveOutputFromArchive()
        {
            if (!_arcArchiveFile.HasSelection || _arcDecompressOutput.HasSelection)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(_arcArchiveFile.Paths[0]);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                _arcDecompressOutput.SetPaths(new[] { directory });
            }
        }

        private static bool IsInside(string candidate, string root)
        {
            string fullCandidate = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar);
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            return fullCandidate.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) ||
                   fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        // ── Skill 加密页 ──────────────────────────────────────────────

        private void OnSkillClick(object? sender, EventArgs e)
        {
            if (_skillBatch.Busy)
            {
                return;
            }

            _skillBatch.ClearBanner();
            _skillSourceFolder.SetError(false);
            _skillPackOutput.SetError(false);
            _skillPackPassword.IsError = false;
            _skillPackConfirm.IsError = false;
            _skillPackageFile.SetError(false);
            _skillUnpackOutput.SetError(false);
            _skillUnpackPassword.IsError = false;

            if (_skillPackOption.Checked)
            {
                StartSkillPack();
            }
            else
            {
                StartSkillUnpack();
            }
        }

        private void OnSkillCancelClick(object? sender, EventArgs e) => _skillBatch.CancelAll();

        private void OnSkillModeChanged(object? sender, EventArgs e) => ApplySkillMode();

        private void OnSkillClearClick(object? sender, EventArgs e)
        {
            _skillSourceFolder.Clear();
            _skillPackOutput.Clear();
            _skillPackPassword.Text = string.Empty;
            _skillPackConfirm.Text = string.Empty;
            _skillPackShowPassword.Checked = false;
            _skillPackageFile.Clear();
            _skillUnpackOutput.Clear();
            _skillUnpackPassword.Text = string.Empty;
            _skillUnpackShowPassword.Checked = false;
            _skillOverwrite.Checked = false;
            _skillSourceFolder.SetError(false);
            _skillPackOutput.SetError(false);
            _skillPackPassword.IsError = false;
            _skillPackConfirm.IsError = false;
            _skillPackageFile.SetError(false);
            _skillUnpackOutput.SetError(false);
            _skillUnpackPassword.IsError = false;
            _skillBatch.ClearBanner();
        }

        private void OnSkillSourceChanged(object? sender, EventArgs e)
        {
            if (!_skillSourceFolder.HasSelection || _skillPackOutput.HasSelection)
            {
                return;
            }

            string? parent = Directory.GetParent(_skillSourceFolder.Paths[0])?.FullName;
            if (!string.IsNullOrWhiteSpace(parent))
            {
                _skillPackOutput.SetPaths(new[] { parent });
            }
        }

        private void OnSkillPackageChanged(object? sender, EventArgs e)
        {
            if (!_skillPackageFile.HasSelection || _skillUnpackOutput.HasSelection)
            {
                return;
            }

            string archive = _skillPackageFile.Paths[0];
            string? directory = Path.GetDirectoryName(archive);
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }

            string stem = Path.GetFileNameWithoutExtension(archive);
            _skillUnpackOutput.SetPaths(new[] { Path.Combine(directory, stem + "-decrypted") });
        }

        private void OnSkillPackShowPasswordChanged(object? sender, EventArgs e)
        {
            bool mask = !_skillPackShowPassword.Checked;
            _skillPackPassword.UseSystemPasswordChar = mask;
            _skillPackConfirm.UseSystemPasswordChar = mask;
        }

        private void OnSkillUnpackShowPasswordChanged(object? sender, EventArgs e)
            => _skillUnpackPassword.UseSystemPasswordChar = !_skillUnpackShowPassword.Checked;

        private void OnSkillBatchFinished()
        {
            _skillPackPassword.Text = string.Empty;
            _skillPackConfirm.Text = string.Empty;
            _skillPackShowPassword.Checked = false;
            _skillUnpackPassword.Text = string.Empty;
            _skillUnpackShowPassword.Checked = false;
        }

        private void SetSkillInputsEnabled(bool enabled)
        {
            _skillPackOption.Enabled = enabled;
            _skillUnpackOption.Enabled = enabled;
            _skillSourceFolder.Enabled = enabled;
            _skillPackOutput.Enabled = enabled;
            _skillPackPassword.Enabled = enabled;
            _skillPackConfirm.Enabled = enabled;
            _skillPackShowPassword.Enabled = enabled;
            _skillPackageFile.Enabled = enabled;
            _skillUnpackOutput.Enabled = enabled;
            _skillUnpackPassword.Enabled = enabled;
            _skillUnpackShowPassword.Enabled = enabled;
            _skillOverwrite.Enabled = enabled;
        }

        private void ApplySkillMode()
        {
            bool pack = _skillPackOption.Checked;
            _skillPackGroup.Visible = pack;
            _skillUnpackGroup.Visible = !pack;
            _skillPrimary.Text = pack ? "加密 Skill" : "解开 Skill 包";
            _skillBatch?.ClearBanner();
        }

        private void StartSkillPack()
        {
            if (!_skillSourceFolder.HasSelection)
            {
                _skillSourceFolder.SetError(true);
                _skillBatch.ShowError("请选择要加密的 Skill 目录。");
                _skillSourceFolder.FocusInput();
                return;
            }

            string source = _skillSourceFolder.Paths[0];
            if (!Directory.Exists(source))
            {
                _skillSourceFolder.SetError(true);
                _skillBatch.ShowError("Skill 目录不存在。");
                _skillSourceFolder.FocusInput();
                return;
            }

            if (!File.Exists(Path.Combine(source, "SKILL.md")))
            {
                _skillSourceFolder.SetError(true);
                _skillBatch.ShowError("该目录不是有效的 Skill：根目录缺少 SKILL.md。");
                _skillSourceFolder.FocusInput();
                return;
            }

            string output = _skillPackOutput.PrimaryPath ?? Directory.GetParent(source)?.FullName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(output))
            {
                _skillPackOutput.SetError(true);
                _skillBatch.ShowError("请选择输出目录。");
                return;
            }

            if (IsInside(output, source))
            {
                _skillPackOutput.SetError(true);
                _skillBatch.ShowError("输出目录不能位于 Skill 目录内部，否则会把加密包写进原 Skill。");
                return;
            }

            string password = _skillPackPassword.Text;
            if (password.Length < 8)
            {
                _skillPackPassword.IsError = true;
                _skillBatch.ShowError("密码至少 8 位，建议混合大小写、数字与符号。");
                _skillPackPassword.FocusInput();
                return;
            }

            if (!string.Equals(password, _skillPackConfirm.Text, StringComparison.Ordinal))
            {
                _skillPackConfirm.IsError = true;
                _skillBatch.ShowError("两次输入的密码不一致。");
                _skillPackConfirm.FocusInput();
                return;
            }

            _skillPackOutput.SetPaths(new[] { output });
            _host!.Settings.LastSkillSource = source;
            _host.Settings.LastSkillOutput = output;
            _host.SaveSettings();

            string dirName = new DirectoryInfo(source).Name;
            string outputZip = GetUniqueFilePath(output, dirName + "-locked", ".zip");

            _skillPackPassword.Text = string.Empty;
            _skillPackConfirm.Text = string.Empty;
            _skillPackShowPassword.Checked = false;

            _skillBatch.SuccessMessage = "已完成：加密 Skill 包已生成，可按标准 Skill 包导入。";
            _skillBatch.Start(new JobRequest[] { new SkillPackJob(source, outputZip, password) }, output);
        }

        private void StartSkillUnpack()
        {
            if (!_skillPackageFile.HasSelection)
            {
                _skillPackageFile.SetError(true);
                _skillBatch.ShowError("请选择要解开的加密 Skill 包（.zip）。");
                _skillPackageFile.FocusInput();
                return;
            }

            string package = _skillPackageFile.Paths[0];
            if (!File.Exists(package) || !package.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                _skillPackageFile.SetError(true);
                _skillBatch.ShowError("请选择有效的加密 Skill 包（.zip）。");
                _skillPackageFile.FocusInput();
                return;
            }

            string output = _skillUnpackOutput.PrimaryPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(output))
            {
                string? directory = Path.GetDirectoryName(package);
                string stem = Path.GetFileNameWithoutExtension(package);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    output = Path.Combine(directory, stem + "-decrypted");
                }
            }

            if (string.IsNullOrWhiteSpace(output))
            {
                _skillUnpackOutput.SetError(true);
                _skillBatch.ShowError("请选择输出目录。");
                return;
            }

            string password = _skillUnpackPassword.Text;
            if (password.Length == 0)
            {
                _skillUnpackPassword.IsError = true;
                _skillBatch.ShowError("请输入加密 Skill 的密码。");
                _skillUnpackPassword.FocusInput();
                return;
            }

            _skillUnpackOutput.SetPaths(new[] { output });
            _host!.Settings.LastSkillPackage = package;
            _host.Settings.LastSkillOutput = output;
            _host.Settings.OverwriteExisting = _skillOverwrite.Checked;
            _host.SaveSettings();

            _skillUnpackPassword.Text = string.Empty;
            _skillUnpackShowPassword.Checked = false;

            _skillBatch.SuccessMessage = "已完成：真实 Skill 已释放到输出目录。";
            _skillBatch.Start(
                new JobRequest[] { new SkillUnpackJob(package, password, output, _skillOverwrite.Checked) },
                output);
        }

        // ── 程序保护页 ───────────────────────────────────────────────

        private void OnProtectClick(object? sender, EventArgs e)
        {
            if (_proBatch.Busy)
            {
                return;
            }

            _proBatch.ClearBanner();
            _proInput.SetError(false);
            _proOutput.SetError(false);
            _proIcon.SetError(false);

            if (!_proInput.HasSelection)
            {
                _proInput.SetError(true);
                _proBatch.ShowError("请选择要保护的 Windows 程序（.exe）。");
                _proInput.FocusInput();
                return;
            }

            string input = _proInput.Paths[0];
            if (!File.Exists(input) || !input.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                _proInput.SetError(true);
                _proBatch.ShowError("请选择有效的 .exe 程序文件。");
                _proInput.FocusInput();
                return;
            }

            string output = _proOutput.PrimaryPath ?? Path.GetDirectoryName(input) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(output) || !Directory.Exists(output))
            {
                _proOutput.SetError(true);
                _proBatch.ShowError("请选择输出目录。");
                _proOutput.FocusInput();
                return;
            }

            _proOutput.SetPaths(new[] { output });

            string stem = Path.GetFileNameWithoutExtension(input);
            if (string.IsNullOrWhiteSpace(stem))
            {
                stem = "program";
            }

            string outputExe = _proOverwrite.Checked
                ? Path.Combine(output, stem + "-protected.exe")
                : GetUniqueFilePath(output, stem + "-protected", ".exe");

            if (string.Equals(Path.GetFullPath(outputExe), Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase))
            {
                _proOutput.SetError(true);
                _proBatch.ShowError("输出会覆盖源程序本身，请换一个输出目录。");
                return;
            }

            string? iconPath = _proIcon.HasSelection ? _proIcon.Paths[0] : null;
            if (iconPath is not null && !IconPatcher.TryLoad(iconPath, out _, out string? iconError))
            {
                _proIcon.SetError(true);
                _proBatch.ShowError("图标文件无效：" + iconError);
                _proIcon.FocusInput();
                return;
            }

            _host!.Settings.LastProtectInput = input;
            _host.Settings.LastProtectOutput = output;
            _host.Settings.OverwriteExisting = _proOverwrite.Checked;
            _host.SaveSettings();

            _proBatch.SuccessMessage = "已完成：保护版已生成，可直接双击运行，无需输入密码。";
            _proBatch.Start(new JobRequest[] { new ProgramProtectJob(input, outputExe, _proOverwrite.Checked, iconPath) }, output);
        }

        private void OnProtectCancelClick(object? sender, EventArgs e) => _proBatch.CancelAll();

        private void OnProtectClearClick(object? sender, EventArgs e)
        {
            _proInput.Clear();
            _proOutput.Clear();
            _proIcon.Clear();
            _proIcon.SetError(false);
            _proOverwrite.Checked = false;
            _proInput.SetError(false);
            _proOutput.SetError(false);
            _proBatch.ClearBanner();
        }

        private void OnProtectIconChanged(object? sender, EventArgs e)
        {
            if (_proIconLabel is not null)
            {
                _proIcon.SetError(false);
                _proBatch?.ClearBanner();
            }
        }

        private void OnProtectInputChanged(object? sender, EventArgs e)
        {
            if (!_proInput.HasSelection)
            {
                return;
            }

            _proInput.SetError(false);
            if (_proOutput.HasSelection)
            {
                return;
            }

            string? directory = Path.GetDirectoryName(_proInput.Paths[0]);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                _proOutput.SetPaths(new[] { directory });
            }
        }

        private void OnProtectBatchFinished()
        {
            // 成功后保留输入路径方便连续处理其他程序；这里只清理校验红框。
            _proInput.SetError(false);
            _proOutput.SetError(false);
        }

        private void SetProtectInputsEnabled(bool enabled)
        {
            _proInput.Enabled = enabled;
            _proOutput.Enabled = enabled;
            _proIcon.Enabled = enabled;
            _proIconLabel.Enabled = enabled;
            _proOverwrite.Enabled = enabled;
        }

        // ── 关于页 ───────────────────────────────────────────────────

        private static Image? LoadAppIcon()
        {
            try
            {
                // 图标按大尺寸取一份，缩放由 PictureBox 的 Zoom 负责，免得小图放大发糊
                using Icon icon = LoadIconAt(new Size(128, 128));
                return icon.ToBitmap();
            }
            catch (Exception)
            {
                // 取不到图标时留空，不影响页面其余内容
                return null;
            }
        }

        private async void OnAboutClockClick(object? sender, EventArgs e) => await CheckClockAsync();

        private async Task CheckClockAsync()
        {
            _abtClockButton.Enabled = false;
            _abtClockStatus.Text = "正在查询 NTP…";

            try
            {
                TrustedTime time = await _host!.Clock.GetTrustedTimeAsync(CancellationToken.None, forceRefresh: true);
                if (IsDisposed)
                {
                    return;
                }

                _abtClockStatus.Text = time.IsSynchronized
                    ? $"时间源：{time.Source} · {time.LocalNow:yyyy-MM-dd HH:mm:ss}"
                    : "时间源不可用，已回退本机时间";
            }
            catch (Exception)
            {
                if (IsDisposed)
                {
                    return;
                }

                _abtClockStatus.Text = "时间源不可用，已回退本机时间";
            }
            finally
            {
                if (!IsDisposed)
                {
                    _abtClockButton.Enabled = true;
                }
            }
        }

        private void OnAboutOpenClick(object? sender, EventArgs e) => OpenFolder(AppContext.BaseDirectory);

        private static void OpenFolder(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
            }
            catch (Exception)
            {
                // 打不开资源管理器时静默失败
            }
        }

        // ── 批量处理 ─────────────────────────────────────────────────

        /// <summary>
        /// 一个页签的批量处理：把请求一个个丢进任务队列，汇总进度、结果和按钮状态。
        /// 加密、解密、打包三页各持有一个，互不干扰。
        /// </summary>
        private sealed class BatchRunner
        {
            private readonly AppHost _host;
            private readonly string _verb;
            private readonly InlineBanner _banner;
            private readonly ProgressStrip _progress;
            private readonly FlatButton _primary;
            private readonly FlatButton _cancel;
            private readonly FlatButton _clear;
            private readonly Action<bool> _setInputs;
            private readonly Action _onFinished;
            private readonly List<JobTicket> _tickets = new();
            private readonly Queue<JobRequest> _waiting = new();

            private System.Windows.Forms.Timer? _pumpTimer;
            private SynchronizationContext? _uiContext;
            private int _finished;
            private int _succeeded;
            private int _failed;
            private int _cancelled;
            private int _total;
            private string? _firstFailure;
            private string? _outputDirectory;

            public BatchRunner(
                AppHost host,
                string verb,
                InlineBanner banner,
                ProgressStrip progress,
                FlatButton primary,
                FlatButton cancel,
                FlatButton clear,
                Action<bool> setInputs,
                Action onFinished)
            {
                _host = host;
                _verb = verb;
                _banner = banner;
                _progress = progress;
                _primary = primary;
                _cancel = cancel;
                _clear = clear;
                _setInputs = setInputs;
                _onFinished = onFinished;

                _banner.ActionClicked += () => OpenFolder(_outputDirectory);
            }

            public bool Busy { get; private set; }

            /// <summary>单个任务成功时替换默认“完成：1 个文件处理成功。”文案（如加密包、Skill）。</summary>
            public string? SuccessMessage { get; set; }

            public void ShowError(string message) => _banner.Show(BannerKind.Danger, message);

            public void ShowWarning(string message) => _banner.Show(BannerKind.Warning, message);

            public void ShowSuccess(string message, string? actionText = null)
                => _banner.Show(BannerKind.Success, message, actionText);

            public void ClearBanner() => _banner.Clear();

            /// <summary>把一批文件作为独立任务提交，按顺序串行执行；超过队列容量的部分由界面线程分批补入。</summary>
            public void Start(IReadOnlyList<JobRequest> requests, string outputDirectory)
            {
                if (requests.Count == 0)
                {
                    return;
                }

                StopPumpTimer();
                _tickets.Clear();
                _waiting.Clear();
                _finished = 0;
                _succeeded = 0;
                _failed = 0;
                _cancelled = 0;
                _firstFailure = null;
                _total = requests.Count;
                _outputDirectory = outputDirectory;
                _uiContext = UiContext;
                foreach (JobRequest request in requests)
                {
                    _waiting.Enqueue(request);
                }

                _banner.Clear();
                SetBusy(true);
                _setInputs(false);
                _progress.ShowProgress(new ProgressReport(ProgressPhase.Preparing, 0, 0), $"{_verb} 0/{_total}");
                PumpQueue();
            }

            /// <summary>把等待列表里的请求依次送入队列，队列满时留给定时重试，避免大批量文件被直接拒绝。</summary>
            private void PumpQueue()
            {
                if (!Busy)
                {
                    return;
                }

                while (_waiting.Count > 0)
                {
                    JobTicket ticket = _host.Jobs.Enqueue(_waiting.Peek(), _uiContext);
                    if (ticket.RejectedBecauseFull)
                    {
                        EnsurePumpTimer();
                        return;
                    }

                    _waiting.Dequeue();
                    ticket.ProgressChanged += report => OnProgress(ticket, report);
                    ticket.Completed += OnCompleted;
                    _tickets.Add(ticket);
                }

                StopPumpTimer();
            }

            private void EnsurePumpTimer()
            {
                if (_pumpTimer is null)
                {
                    _pumpTimer = new System.Windows.Forms.Timer { Interval = 100 };
                    _pumpTimer.Tick += (_, _) => PumpQueue();
                }

                if (!_pumpTimer.Enabled)
                {
                    _pumpTimer.Start();
                }
            }

            private void StopPumpTimer()
            {
                if (_pumpTimer is not null)
                {
                    _pumpTimer.Stop();
                }
            }

            /// <summary>任务完成后要把事件送回界面线程；环境里的上下文不是 WinForms 的就自己造一个。</summary>
            private static SynchronizationContext UiContext
                => SynchronizationContext.Current is WindowsFormsSynchronizationContext current
                    ? current
                    : new WindowsFormsSynchronizationContext();

            public void CancelAll()
            {
                if (!Busy)
                {
                    return;
                }

                // 还没能入队的请求不必再送给队列，直接计入已取消，避免队列腾空后又被启动。
                int dropped = _waiting.Count;
                _waiting.Clear();
                _cancelled += dropped;
                _total -= dropped;
                StopPumpTimer();

                foreach (JobTicket ticket in _tickets)
                {
                    ticket.Cancel();
                }

                _cancel.Enabled = false;
                if (_finished >= _total)
                {
                    Finish();
                }
            }

            private void SetBusy(bool busy)
            {
                Busy = busy;
                _primary.Enabled = !busy;
                _clear.Enabled = !busy;
                _cancel.Enabled = busy;
            }

            private void OnProgress(JobTicket ticket, ProgressReport report)
            {
                string prefix = _total > 1
                    ? $"{_verb} {_finished + 1}/{_total} · {ticket.Request.DisplayName}"
                    : $"{_verb} · {ticket.Request.DisplayName}";
                _progress.ShowProgress(report, prefix);
            }

            private void OnCompleted(JobTicket ticket)
            {
                OperationResult result = ticket.Result ?? OperationResult.Fail(CofferError.InternalFailure, "任务未返回结果。");
                _finished++;

                if (result.Succeeded)
                {
                    _succeeded++;
                }
                else if (result.Error == CofferError.Cancelled)
                {
                    _cancelled++;
                }
                else
                {
                    _failed++;
                    _firstFailure ??= $"{ticket.Request.DisplayName}：{result.Message}";
                }

                if (Busy && _finished >= _total)
                {
                    Finish();
                }
            }

            private void Finish()
            {
                StopPumpTimer();
                _pumpTimer?.Dispose();
                _pumpTimer = null;
                _waiting.Clear();

                SetBusy(false);
                _setInputs(true);
                _progress.Reset();

                if (_failed == 0 && _cancelled == 0)
                {
                    string message = _total == 1
                        ? (string.IsNullOrWhiteSpace(SuccessMessage) ? $"完成：{_succeeded} 个文件处理成功。" : SuccessMessage!)
                        : $"完成：{_succeeded} 个文件全部处理成功。";
                    ShowSuccess(message, _outputDirectory is null ? null : "打开输出目录");
                    _onFinished();
                    return;
                }

                if (_failed == 0)
                {
                    ShowWarning($"已取消：{_cancelled} 个文件未处理，{_succeeded} 个已完成。");
                    _onFinished();
                    return;
                }

                string reason = _firstFailure is null ? string.Empty : $" 首个失败：{_firstFailure}";
                _banner.Show(
                    BannerKind.Warning,
                    $"完成：{_succeeded} 个成功，{_failed} 个失败。{reason}",
                    _outputDirectory is null ? null : "打开输出目录");

                _onFinished();
            }
        }
    }
}

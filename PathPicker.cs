namespace Coffer;

public enum PathPickerMode
{
    /// <summary>待加密文件：常见文档、图片与压缩包，默认“所有文件”兜底。</summary>
    OpenDocuments,

    /// <summary>Coffer 容器：只认 .cfr，同样留“所有文件”兜底。</summary>
    OpenCoffer,

    /// <summary>ZIP 压缩包。</summary>
    OpenArchive,

    /// <summary>加密 Skill 包：外层同样是 Skill 规范的标准 zip。</summary>
    OpenSkillPackage,

    /// <summary>待保护的 Windows 可执行程序：只认 .exe。</summary>
    OpenProgramExe,

    /// <summary>输出 exe 的自定义图标：只认 .ico。</summary>
    OpenIcon,

    /// <summary>文件夹。</summary>
    Folder,
}

/// <summary>路径选择器：只读输入框 + 浏览按钮，支持拖拽与多选摘要。</summary>
public sealed class PathPicker : UserControl
{
    /// <summary>加密页默认过滤器：常见文档、图片、压缩包与密钥文件。</summary>
    private const string DocumentsFilter =
        "常见文件 (*.pdf;*.doc;*.docx;*.xls;*.xlsx;*.ppt;*.pptx;*.txt;*.md;*.csv;*.json;" +
        "*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.psd;*.zip;*.7z;*.rar;*.key;*.pem;*.pfx)" +
        "|*.pdf;*.doc;*.docx;*.xls;*.xlsx;*.ppt;*.pptx;*.txt;*.md;*.csv;*.json;" +
        "*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.psd;*.zip;*.7z;*.rar;*.key;*.pem;*.pfx" +
        "|所有文件 (*.*)|*.*";

    /// <summary>解密页过滤器：只认 Coffer 容器，但保留“所有文件”兜底。</summary>
    private const string CofferFilter = "Coffer 加密文件 (*.cfr)|*.cfr|所有文件 (*.*)|*.*";

    /// <summary>打包解包页过滤器。</summary>
    private const string ArchiveFilter = "ZIP 压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*";

    /// <summary>加密 Skill 包过滤器。</summary>
    private const string SkillPackageFilter = "加密 Skill 包 (*.zip)|*.zip|所有文件 (*.*)|*.*";

    /// <summary>待保护程序过滤器。</summary>
    private const string ProgramExeFilter = "Windows 可执行程序 (*.exe)|*.exe|所有文件 (*.*)|*.*";

    /// <summary>自定义图标过滤器。</summary>
    private const string IconFilter = "图标 (*.ico)|*.ico";

    /// <summary>多选文件时悬停提示最多列出的路径条数，避免选很多文件时拼出超长提示文本。</summary>
    private const int MaxTooltipPaths = 30;

    private readonly FlatTextBox _box = new();
    private readonly FlatButton _browse;
    private readonly ToolTip _tooltip = new() { AutoPopDelay = 12000, InitialDelay = 400 };
    private string[] _paths = Array.Empty<string>();
    private PathPickerMode _mode = PathPickerMode.OpenDocuments;

    public PathPicker()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        Height = Theme.ControlHeight;
        Margin = new Padding(0);
        _box.Dock = DockStyle.Fill;
        _box.ReadOnly = true;
        _box.PlaceholderText = "拖拽文件到此处，或点击右侧浏览";

        _browse = new FlatButton("浏览…")
        {
            Dock = DockStyle.Fill,
            Variant = ButtonVariant.Secondary,
            Margin = new Padding(Theme.S(8), 0, 0, 0),
        };
        _browse.Click += (_, _) => Browse();

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.S(72)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.Controls.Add(_box, 0, 0);
        layout.Controls.Add(_browse, 1, 0);
        Controls.Add(layout);

        WireDragDrop(this);
        WireDragDrop(_box);
        WireDragDrop(_box.Input);
    }

    public PathPicker(PathPickerMode mode, bool multiselect = false)
        : this()
    {
        Multiselect = multiselect;
        Mode = mode;
    }

    public event EventHandler? PathsChanged;

    [System.ComponentModel.DefaultValue(PathPickerMode.OpenDocuments)]
    public PathPickerMode Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            _box.PlaceholderText = value switch
            {
                PathPickerMode.Folder => "拖拽文件夹到此处，或点击右侧浏览",
                PathPickerMode.OpenIcon => "默认图标（可选 .ico）",
                _ => "拖拽文件到此处，或点击右侧浏览",
            };
        }
    }

    [System.ComponentModel.DefaultValue(false)]
    public bool Multiselect { get; set; }

    public IReadOnlyList<string> Paths => _paths;

    public string? PrimaryPath => _paths.Length > 0 ? _paths[0] : null;

    public bool HasSelection => _paths.Length > 0;

    public void SetPaths(IEnumerable<string> paths)
    {
        _paths = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        UpdateSummary();
        PathsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Clear() => SetPaths(Array.Empty<string>());

    public void SetError(bool error) => _box.IsError = error;

    public void FocusInput() => _box.FocusInput();

    private void UpdateSummary()
    {
        if (_paths.Length == 0)
        {
            _box.Text = string.Empty;
            _tooltip.SetToolTip(_box, string.Empty);
            _tooltip.SetToolTip(_box.Input, string.Empty);
            return;
        }

        if (_paths.Length == 1 && Mode == PathPickerMode.Folder)
        {
            _box.Text = _paths[0];
            _tooltip.SetToolTip(_box, _paths[0]);
            _tooltip.SetToolTip(_box.Input, _paths[0]);
            return;
        }

        if (_paths.Length == 1)
        {
            _box.Text = _paths[0];
            _tooltip.SetToolTip(_box, _paths[0]);
            _tooltip.SetToolTip(_box.Input, _paths[0]);
            return;
        }

        long total = 0;
        foreach (string path in _paths)
        {
            try
            {
                total += new FileInfo(path).Length;
            }
            catch (Exception)
            {
                // 单个文件读取失败不影响摘要
            }
        }

        _box.Text = $"{_paths.Length} 个文件 · 共 {Theme.FormatSize(total)}";
        string tooltip = BuildPathsTooltip();
        _tooltip.SetToolTip(_box, tooltip);
        _tooltip.SetToolTip(_box.Input, tooltip);
    }

    private string BuildPathsTooltip()
    {
        int shown = Math.Min(_paths.Length, MaxTooltipPaths);
        string text = string.Join(Environment.NewLine, _paths, 0, shown);
        if (_paths.Length > shown)
        {
            text += Environment.NewLine + $"… 其余 {_paths.Length - shown} 个文件未列出";
        }

        return text;
    }

    private void Browse()
    {
        if (Mode == PathPickerMode.Folder)
        {
            using var dialog = new FolderBrowserDialog { Description = "选择文件夹", ShowNewFolderButton = true };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                SetPaths(new[] { dialog.SelectedPath });
            }

            return;
        }

        using var fileDialog = new OpenFileDialog
        {
            Title = Mode switch
            {
                PathPickerMode.OpenArchive => "选择 ZIP 压缩包",
                PathPickerMode.OpenSkillPackage => "选择加密 Skill 包",
                PathPickerMode.OpenProgramExe => "选择要保护的 Windows 程序",
                PathPickerMode.OpenIcon => "选择自定义图标",
                PathPickerMode.OpenCoffer => "选择 .cfr 文件",
                _ => "选择文件",
            },
            Filter = Mode switch
            {
                PathPickerMode.OpenArchive => ArchiveFilter,
                PathPickerMode.OpenSkillPackage => SkillPackageFilter,
                PathPickerMode.OpenProgramExe => ProgramExeFilter,
                PathPickerMode.OpenIcon => IconFilter,
                PathPickerMode.OpenCoffer => CofferFilter,
                _ => DocumentsFilter,
            },
            Multiselect = Multiselect,
            CheckFileExists = true,
        };

        if (fileDialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            SetPaths(fileDialog.FileNames);
        }
    }

    private void WireDragDrop(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += (s, e) =>
        {
            if (!TryExtract(e.Data, out string[] preview) || preview.Length == 0)
            {
                e.Effect = DragDropEffects.None;
                return;
            }

            e.Effect = DragDropEffects.Copy;
        };

        control.DragDrop += (_, e) =>
        {
            if (!TryExtract(e.Data, out string[] accepted))
            {
                return;
            }

            SetPaths(accepted);
        };
    }

    private bool TryExtract(IDataObject? data, out string[] accepted)
    {
        accepted = Array.Empty<string>();
        if (data is null || !data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        string[]? dropped = data.GetData(DataFormats.FileDrop) as string[];
        if (dropped is null)
        {
            return false;
        }

        var result = new List<string>();
        foreach (string path in dropped)
        {
            if (Mode == PathPickerMode.Folder)
            {
                if (Directory.Exists(path))
                {
                    result.Add(path);
                }
            }
            else if (File.Exists(path))
            {
                bool isAccepted = Mode switch
                {
                    PathPickerMode.OpenArchive or PathPickerMode.OpenSkillPackage =>
                        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
                    PathPickerMode.OpenIcon =>
                        path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase),
                    _ => true,
                };
                if (isAccepted)
                {
                    result.Add(path);
                }
            }

            if (!Multiselect && result.Count == 1)
            {
                break;
            }
        }

        accepted = result.Take(Multiselect ? result.Count : 1).ToArray();
        return accepted.Length > 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tooltip.Dispose();
        }

        base.Dispose(disposing);
    }
}

using System.Drawing.Drawing2D;

namespace Coffer;

/// <summary>输入框外壳：28px 高、1px 直角描边，里面是一个无边框 TextBox。</summary>
public sealed class FlatTextBox : Panel
{
    private readonly TextBox _input;
    private bool _focused;
    private bool _isError;

    public FlatTextBox()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        // 外壳只是画描边的容器，键盘焦点应始终落在内部 TextBox 上
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;

        Height = Theme.ControlHeight;
        BackColor = Theme.Surface;
        Padding = new Padding(Theme.S(8), Theme.S(6), Theme.S(8), Theme.S(6));
        Margin = new Padding(0);

        _input = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = Theme.Body,
            BackColor = Theme.Surface,
            ForeColor = Theme.Ink,
            Dock = DockStyle.Fill,
        };

        _input.GotFocus += (_, _) =>
        {
            _focused = true;
            Invalidate();
        };
        _input.LostFocus += (_, _) =>
        {
            _focused = false;
            Invalidate();
        };
        _input.TextChanged += (_, _) => OnTextChanged(EventArgs.Empty);

        Controls.Add(_input);
    }

    public TextBox Input => _input;

    [System.Diagnostics.CodeAnalysis.AllowNull]
    [System.ComponentModel.DefaultValue("")]
    public override string Text
    {
        get => _input.Text;
        set => _input.Text = value ?? string.Empty;
    }

    [System.ComponentModel.DefaultValue("")]
    public string PlaceholderText
    {
        get => _input.PlaceholderText;
        set => _input.PlaceholderText = value;
    }

    [System.ComponentModel.DefaultValue(false)]
    public bool ReadOnly
    {
        get => _input.ReadOnly;
        set
        {
            _input.ReadOnly = value;
            _input.TabStop = !value;
        }
    }

    [System.ComponentModel.DefaultValue(false)]
    public bool UseSystemPasswordChar
    {
        get => _input.UseSystemPasswordChar;
        set => _input.UseSystemPasswordChar = value;
    }

    [System.ComponentModel.DefaultValue(false)]
    public bool IsError
    {
        get => _isError;
        set
        {
            if (_isError == value)
            {
                return;
            }

            _isError = value;
            Invalidate();
        }
    }

    public override Size GetPreferredSize(Size proposedSize) => new(proposedSize.Width, Theme.ControlHeight);

    public void FocusInput() => _input.Focus();

    protected override void OnEnabledChanged(EventArgs e)
    {
        _input.Enabled = Enabled;
        _input.BackColor = Enabled ? Theme.Surface : Theme.Canvas;
        _input.ForeColor = Enabled ? Theme.Ink : Theme.DisabledText;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.None;

        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        Color border = IsError ? Theme.Danger : _focused ? Theme.Accent : Theme.ControlBorder;
        using var pen = new Pen(border);
        graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

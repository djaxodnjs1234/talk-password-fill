using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TalkPasswordFill;

/// <summary>Logo, password, launch-at-sign-in, Save. Nothing else.</summary>
internal sealed class SettingsForm : Form
{
    private const int ContentWidth = 300;
    private const int Edge = 28;
    private const int LogoSize = 56;
    private const int FieldHeight = 40;

    private readonly PictureBox logo = new() { SizeMode = PictureBoxSizeMode.CenterImage, TabStop = false };
    private readonly PasswordBox box = new();
    private bool passwordSaved;

    internal CheckBox StartAtSignIn { get; } = new() { Text = Strings.StartAtSignIn, AutoSize = true, FlatStyle = FlatStyle.System };
    internal AccentButton Save { get; } = new() { Text = Strings.Save };
    internal TextBox Password => box.Input;

    internal SettingsForm()
    {
        SuspendLayout();
        Text = Strings.AppName;
        Icon = Brand.WindowIcon();
        BackColor = Color.White;
        Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        AcceptButton = Save;

        Save.Font = new Font(Font, FontStyle.Bold);
        Save.AccessibleName = Strings.Save;
        Password.AccessibleName = Strings.PasswordPlaceholder;
        Password.TextChanged += (_, _) => UpdateSaveEnabled();
        Controls.AddRange([logo, box, StartAtSignIn, Save]);
        ResumeLayout(false);
        ApplyMetrics();
    }

    /// <summary>Whether a password is already stored, which allows saving with an empty box.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool PasswordSaved
    {
        get => passwordSaved;
        set
        {
            passwordSaved = value;
            box.Cue = value ? Strings.SavedPlaceholder : Strings.PasswordPlaceholder;
            UpdateSaveEnabled();
        }
    }

    internal void ClearPassword()
    {
        Password.Clear();
        UpdateSaveEnabled();
    }

    private void UpdateSaveEnabled() => Save.Enabled = passwordSaved || Password.TextLength > 0;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Password.Focus();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyMetrics();
    }

    private int S(int logical) => LogicalToDeviceUnits(logical);

    private void ApplyMetrics()
    {
        logo.Image?.Dispose();
        logo.Image = Brand.Logo(S(LogoSize));
        int width = S(ContentWidth);
        int x = S(Edge);
        int y = S(Edge);
        logo.Bounds = new Rectangle(x, y, width, S(LogoSize));
        y += S(LogoSize) + S(24);
        box.Bounds = new Rectangle(x, y, width, S(FieldHeight));
        y += S(FieldHeight) + S(14);
        StartAtSignIn.Location = new Point(x + S(2), y);
        y += StartAtSignIn.PreferredSize.Height + S(24);
        Save.Bounds = new Rectangle(x, y, width, S(FieldHeight));
        y += S(FieldHeight) + S(Edge);
        ClientSize = new Size(width + x * 2, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (!Password.IsDisposed) Password.Clear();
            logo.Image?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>A borderless masked text box inside a rounded outline that turns gold while focused.</summary>
internal sealed class PasswordBox : Control
{
    private const int CueBanner = 0x1501;
    private string cue = "";

    internal TextBox Input { get; } = new()
    {
        BorderStyle = BorderStyle.None,
        UseSystemPasswordChar = true,
        MaxLength = 512,
        BackColor = Color.White,
    };

    internal PasswordBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.IBeam;
        Controls.Add(Input);
        Input.GotFocus += (_, _) => Invalidate();
        Input.LostFocus += (_, _) => Invalidate();
        Input.HandleCreated += (_, _) => ApplyCue();
    }

    /// <summary>Hint shown while the box is empty, including while it has focus.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string Cue
    {
        get => cue;
        set
        {
            cue = value;
            ApplyCue();
        }
    }

    private void ApplyCue()
    {
        if (Input.IsHandleCreated) SendMessage(Input.Handle, CueBanner, 1, cue);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Input.Focus();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        Input.Font = Font;
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int inset = LogicalToDeviceUnits(12);
        int height = Input.PreferredHeight;
        Input.Bounds = new Rectangle(inset, (Height - height) / 2, Math.Max(0, Width - inset * 2), height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.Clear(Parent?.BackColor ?? Color.White);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        bool focused = Input.Focused;
        float stroke = LogicalToDeviceUnits(focused ? 2 : 1);
        var bounds = new RectangleF(stroke / 2, stroke / 2, Width - stroke, Height - stroke);
        using GraphicsPath outline = Shapes.Rounded(bounds, LogicalToDeviceUnits(6));
        using var fill = new SolidBrush(Color.White);
        using var pen = new Pen(focused ? Brand.AccentPressed : Color.FromArgb(206, 206, 206), stroke);
        graphics.FillPath(fill, outline);
        graphics.DrawPath(pen, outline);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint window, int message, nint wParam, string lParam);
}

/// <summary>A rounded gold button that keeps the Button semantics for Enter and accessibility.</summary>
internal sealed class AccentButton : Button
{
    private bool hover;
    private bool pressed;

    internal AccentButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.Clear(Parent?.BackColor ?? Color.White);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Color background = !Enabled ? Color.FromArgb(238, 238, 238)
            : pressed ? Brand.AccentPressed
            : hover ? Brand.AccentHover
            : Brand.Accent;
        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        float radius = LogicalToDeviceUnits(6);
        using (GraphicsPath shape = Shapes.Rounded(bounds, radius))
        using (var fill = new SolidBrush(background))
        {
            graphics.FillPath(fill, shape);
        }
        if (Focused && ShowFocusCues)
        {
            float inset = LogicalToDeviceUnits(2);
            using GraphicsPath ring = Shapes.Rounded(RectangleF.Inflate(bounds, -inset, -inset), radius - inset);
            using var pen = new Pen(Brand.Ink, LogicalToDeviceUnits(1));
            graphics.DrawPath(pen, ring);
        }
        TextRenderer.DrawText(graphics, Text, Font, ClientRectangle, Enabled ? Brand.Ink : Color.FromArgb(160, 160, 160),
            background, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

internal static class Shapes
{
    internal static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        float diameter = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

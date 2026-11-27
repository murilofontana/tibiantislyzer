using System.Drawing;

namespace Tibiantislyzer.UI;

/// <summary>
/// Translucent fullscreen selector for calibrating a single screen point (window / HP bar / Mana bar)
/// or dragging a screen rectangle (Server Log region). ESC cancels.
/// </summary>
public sealed class RegionSelectorForm : Form
{
    public enum SelectionMode { Point, Rectangle }

    private readonly SelectionMode _mode;
    private readonly string _instruction;
    private bool _dragging;
    private Point _startScreen;
    private Point _currScreen;

    public Point? SelectedPoint { get; private set; }
    public Rectangle? SelectedRectangle { get; private set; }

    public RegionSelectorForm(SelectionMode mode, string instruction)
    {
        _mode = mode;
        _instruction = instruction;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = SystemInformation.VirtualScreen;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        BackColor = Color.Black;
        Opacity = 0.28;
        Cursor = Cursors.Cross;
        KeyPreview = true;

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        };

        MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var pt = PointToScreen(e.Location);
            if (_mode == SelectionMode.Point)
            {
                SelectedPoint = pt;
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                _dragging = true;
                _startScreen = pt;
                _currScreen = pt;
                Invalidate();
            }
        };

        MouseMove += (_, e) =>
        {
            if (!_dragging) return;
            _currScreen = PointToScreen(e.Location);
            Invalidate();
        };

        MouseUp += (_, e) =>
        {
            if (!_dragging || e.Button != MouseButtons.Left) return;
            _dragging = false;
            _currScreen = PointToScreen(e.Location);
            var rect = MakeRect(_startScreen, _currScreen);
            if (rect.Width >= 20 && rect.Height >= 12)
            {
                SelectedRectangle = rect;
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                Invalidate();
            }
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;

        var primary = Screen.PrimaryScreen?.Bounds ?? Bounds;
        int bannerX = primary.Left - Left + (primary.Width - 620) / 2;
        int bannerY = primary.Top - Top + 36;

        using var bannerBg = new SolidBrush(Color.FromArgb(230, 20, 22, 28));
        using var bannerBorder = new Pen(Theme.Gold, 2);
        using var textBrush = new SolidBrush(Color.White);
        var bannerRect = new Rectangle(bannerX, bannerY, 620, 48);
        g.FillRectangle(bannerBg, bannerRect);
        g.DrawRectangle(bannerBorder, bannerRect);

        var sz = g.MeasureString(_instruction, Theme.FontBold);
        g.DrawString(_instruction, Theme.FontBold, textBrush,
            bannerRect.X + (bannerRect.Width - sz.Width) / 2f,
            bannerRect.Y + (bannerRect.Height - sz.Height) / 2f);

        if (_dragging)
        {
            var r = MakeRect(_startScreen, _currScreen);
            r.Offset(-Left, -Top);
            using var fill = new SolidBrush(Color.FromArgb(80, 224, 184, 72));
            using var pen = new Pen(Theme.Gold, 2);
            g.FillRectangle(fill, r);
            g.DrawRectangle(pen, r);
        }
    }

    private static Rectangle MakeRect(Point a, Point b)
    {
        int x = Math.Min(a.X, b.X);
        int y = Math.Min(a.Y, b.Y);
        int w = Math.Abs(a.X - b.X);
        int h = Math.Abs(a.Y - b.Y);
        return new Rectangle(x, y, w, h);
    }
}

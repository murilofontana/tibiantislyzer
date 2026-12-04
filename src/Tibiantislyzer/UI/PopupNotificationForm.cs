using System.Drawing;
using Tibiantislyzer.Capture;

namespace Tibiantislyzer.UI;

/// <summary>
/// Tibialyzer-style toast notification popup for Rare Loot, Look Price Check, and Level/Skill advancements.
/// Uses WS_EX_NOACTIVATE so it NEVER steals focus from Tibiantis, and cleanly reflows vertical stacking on the UI thread.
/// </summary>
public sealed class PopupNotificationForm : Form
{
    private const int PopupWidth = 330;
    private const int PopupHeight = 76;
    private const int PopupSpacing = 86;
    private const int MaxVisiblePopups = 4;

    private static readonly List<PopupNotificationForm> ActivePopups = new();

    private readonly System.Windows.Forms.Timer _lifeTimer;
    private readonly Color _accentColor;
    private readonly string _badge;
    private readonly string _title;
    private readonly string _subtitle;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeWin32.WS_EX_TOPMOST
                        | NativeWin32.WS_EX_NOACTIVATE
                        | NativeWin32.WS_EX_TOOLWINDOW
                        | NativeWin32.WS_EX_LAYERED;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeWin32.WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)NativeWin32.MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    private PopupNotificationForm(string badge, string title, string subtitle, Color accentColor, int durationMs)
    {
        _badge = badge;
        _title = title;
        _subtitle = subtitle;
        _accentColor = accentColor;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(PopupWidth, PopupHeight);
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        BackColor = Theme.BgPanel;
        Opacity = 0.94;

        Click += (_, _) => Close();

        _lifeTimer = new System.Windows.Forms.Timer { Interval = durationMs };
        _lifeTimer.Tick += (_, _) =>
        {
            _lifeTimer.Stop();
            Close();
        };
        _lifeTimer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _lifeTimer.Dispose();
        ActivePopups.Remove(this);
        ReflowActivePopups();
        base.OnFormClosed(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;

        using var bg = new SolidBrush(Theme.BgPanel);
        using var accent = new SolidBrush(_accentColor);
        using var border = new Pen(Theme.Border, 1);

        g.FillRectangle(bg, ClientRectangle);
        g.FillRectangle(accent, 0, 0, 6, Height);
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

        using var badgeBrush = new SolidBrush(_accentColor);
        using var titleBrush = new SolidBrush(Theme.TextPrimary);
        using var subBrush = new SolidBrush(Theme.TextMuted);

        g.DrawString(_badge.ToUpperInvariant(), Theme.FontSmall, badgeBrush, 16, 8);
        g.DrawString(_title, Theme.FontTitle, titleBrush, 16, 25);
        g.DrawString(_subtitle, Theme.FontSmall, subBrush, 16, 49);
    }

    public static void ShowPopup(string badge, string title, string subtitle, Color accentColor, int durationMs = 5500)
    {
        while (ActivePopups.Count >= MaxVisiblePopups)
        {
            var oldest = ActivePopups[0];
            ActivePopups.RemoveAt(0);
            oldest.Close();
        }

        var popup = new PopupNotificationForm(badge, title, subtitle, accentColor, durationMs);
        ActivePopups.Add(popup);
        ReflowActivePopups();
        popup.Show();
        if (popup.IsHandleCreated && !popup.IsDisposed)
        {
            NativeWin32.SetWindowPos(
                popup.Handle,
                NativeWin32.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeWin32.SWP_NOMOVE | NativeWin32.SWP_NOSIZE | NativeWin32.SWP_NOACTIVATE | NativeWin32.SWP_SHOWWINDOW);
        }
    }

    public static void CloseAll()
    {
        foreach (var popup in ActivePopups.ToArray())
            popup.Close();
        ActivePopups.Clear();
    }

    private static void ReflowActivePopups()
    {
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        for (int i = 0; i < ActivePopups.Count; i++)
        {
            var p = ActivePopups[i];
            if (!p.IsDisposed)
            {
                p.Location = new Point(
                    wa.Right - PopupWidth - 18,
                    wa.Bottom - PopupHeight - 18 - i * PopupSpacing);
            }
        }
    }
}

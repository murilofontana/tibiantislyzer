using System.Drawing;

namespace Tibiantislyzer.UI;

internal static class Theme
{
    public static readonly Color BgDark = Color.FromArgb(20, 22, 28);
    public static readonly Color BgPanel = Color.FromArgb(30, 34, 43);
    public static readonly Color BgCard = Color.FromArgb(38, 43, 54);
    public static readonly Color Border = Color.FromArgb(58, 66, 82);

    public static readonly Color TextPrimary = Color.FromArgb(236, 240, 245);
    public static readonly Color TextMuted = Color.FromArgb(154, 165, 184);

    public static readonly Color Gold = Color.FromArgb(224, 184, 72);
    public static readonly Color HpRed = Color.FromArgb(217, 65, 65);
    public static readonly Color HpBack = Color.FromArgb(62, 24, 24);
    public static readonly Color ManaBlue = Color.FromArgb(59, 130, 246);
    public static readonly Color ManaBack = Color.FromArgb(22, 42, 74);
    public static readonly Color LootGreen = Color.FromArgb(52, 211, 153);
    public static readonly Color Danger = Color.FromArgb(248, 113, 113);
    public static readonly Color Accent = Color.FromArgb(79, 124, 255);

    public static readonly Font FontUi = new("Segoe UI", 9.5f, FontStyle.Regular);
    public static readonly Font FontBold = new("Segoe UI", 9.5f, FontStyle.Bold);
    public static readonly Font FontSmall = new("Segoe UI", 8.5f, FontStyle.Regular);
    public static readonly Font FontStatValue = new("Segoe UI", 13.5f, FontStyle.Bold);
    public static readonly Font FontTitle = new("Segoe UI", 11.5f, FontStyle.Bold);

    public static void StyleButton(Button btn, Color? bg = null)
    {
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderColor = Border;
        btn.FlatAppearance.BorderSize = 1;
        btn.BackColor = bg ?? BgCard;
        btn.ForeColor = TextPrimary;
        btn.Font = FontBold;
        btn.Cursor = Cursors.Hand;
    }

    public static void StyleListView(ListView lv)
    {
        lv.BackColor = BgPanel;
        lv.ForeColor = TextPrimary;
        lv.BorderStyle = BorderStyle.FixedSingle;
        lv.FullRowSelect = true;
        lv.GridLines = false;
        lv.View = View.Details;
        lv.Font = FontUi;
    }
}

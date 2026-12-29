using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Sync;

/// <summary>Main: the one ember button a page may have. Plain: every other one. Quiet: blue text, for a button in a row. Nav: a sidebar item.</summary>
public enum ButtonLook { Main, Plain, Quiet, Nav }

/// <summary>
/// A button in the site's look, with an icon from the font Windows ships. Still a real Button underneath, so
/// Tab, Space, Enter and screen readers work as on any other.
/// </summary>
public sealed class FlatButton : Button
{
    /// <summary>The crossed eye is drawn here, eye plus line: the font's own isn't on Microsoft's list, so Windows 10 may lack it.</summary>
    public const char Eye = '\uE890', CrossedEye = '\0';

    private readonly Theme t;
    private readonly ButtonLook look;
    private readonly string glyph;
    private readonly bool crossed;
    private bool over, down;
    private bool selected;

    public FlatButton(Theme theme, ButtonLook look, string text, char glyph)
    {
        t = theme;
        this.look = look;
        crossed = glyph == CrossedEye;
        this.glyph = (crossed ? Eye : glyph).ToString();
        Text = text;
        Cursor = Cursors.Hand;
        Font = look == ButtonLook.Main ? Theme.Strong : Theme.Body;
        BackColor = look == ButtonLook.Nav ? t.Sidebar : t.Panel;
        // Also how the window tells two looks of the same button apart when it redraws.
        ForeColor = look switch { ButtonLook.Main => t.ButtonText, ButtonLook.Quiet => t.Brand, _ => t.Text };
        AutoSize = look != ButtonLook.Nav;
    }

    /// <summary>The sidebar item of the page on screen.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => selected;
        set
        {
            selected = value;
            Font = value ? Theme.Strong : Theme.Body;
            AccessibleDescription = value ? "Current page" : null;
            Invalidate();
        }
    }

    private int Px(int logical) => LogicalToDeviceUnits(logical);

    // Room around the button for the keyboard's ring. Labels start 3 px in too, so the button lines up with them.
    private int Ring => Px(3);
    private int Pad => Px(look == ButtonLook.Quiet ? 8 : 14);
    private int IconSize => Px(look == ButtonLook.Nav ? 18 : 14);
    private int Gap => Px(look == ButtonLook.Nav ? 12 : 7);

    public override Size GetPreferredSize(Size proposed) => new(
        Ring * 2 + Pad * 2 + IconSize + Gap + TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width,
        Ring * 2 + Px(look == ButtonLook.Quiet ? 28 : 34));

    protected override void OnMouseEnter(EventArgs e) { over = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { over = down = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { down = e.Button == MouseButtons.Left; base.OnMouseDown(e); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; base.OnMouseUp(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var nav = look == ButtonLook.Nav;
        var face = nav ? ClientRectangle : Rectangle.Inflate(ClientRectangle, -Ring, -Ring);
        var fill = look switch
        {
            ButtonLook.Main => over ? t.ButtonHover : t.Button,
            ButtonLook.Plain => over ? t.Hover : t.Raised,
            _ => nav && Selected ? t.NavSelected : over ? t.Hover : BackColor,
        };

        if (nav)
        {
            using var brush = new SolidBrush(fill);
            g.FillRectangle(brush, face);
            if (Selected)
            {
                using var edge = new SolidBrush(t.Brand);
                g.FillRectangle(edge, 0, 0, Px(3), Height);
            }
        }
        else
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Rounded(face, Px(6));
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
            if (look == ButtonLook.Plain)
            {
                using var border = new Pen(t.BorderStrong, Px(1));
                g.DrawPath(border, path);
            }
        }

        // Pressed: the label sits a pixel lower, as on the site.
        var left = nav ? Px(18) : face.Left + Pad;
        var top = face.Top + (down ? Px(1) : 0);
        using (var icons = new Font("Segoe MDL2 Assets", IconSize, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(Selected ? t.Brand : nav && ForeColor == t.Text ? t.TextMuted : ForeColor))
        using (var center = new StringFormat(StringFormatFlags.NoClip) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.DrawString(glyph, icons, brush, new RectangleF(left, top + Px(1), IconSize, face.Height), center);
            if (crossed)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var line = new Pen(brush, Px(1) * 1.4f);
                var y = top + (face.Height - IconSize) / 2;
                g.DrawLine(line, left + Px(2), y + Px(2), left + IconSize - Px(2), y + IconSize - Px(2));
            }
        }
        TextRenderer.DrawText(g, Text, Font,
            new Rectangle(left + IconSize + Gap, top, Width, face.Height), Selected ? t.Text : ForeColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

        // Windows shows focus only once the keyboard is used, so a mouse click leaves no ring behind.
        if (!Focused || !ShowFocusCues) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var ring = new Pen(t.Brand, Px(2));
        var around = Rectangle.Inflate(ClientRectangle, -Px(1), -Px(1));
        if (nav) g.DrawRectangle(ring, around);
        else
        {
            using var path = Rounded(around, Px(8));
            g.DrawPath(ring, path);
        }
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        // A pixel short on the far sides: GDI+ draws a line on the edge, not inside it.
        path.AddRoundedRectangle(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), new Size(radius * 2, radius * 2));
        return path;
    }
}

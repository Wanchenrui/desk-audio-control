using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

internal enum Tone { Ink, Muted, Accent, Good, Warn, Bad }

// Design tokens shared by the custom controls. Colors follow the Windows app light/dark setting.
internal static class Theme
{
    public static bool Dark;
    public static Color Window, Surface, SurfaceHi, Border, Ink, Muted, Accent, AccentSoft, OnAccent, Good, Warn, Bad, Track;
    // Enamel faceplate and illuminated index. The fader stays the same
    // physical colour in light and dark mode.
    public static readonly Color Deck=C(40,42,41), DeckInk=C(249,248,241), DeckLabel=C(201,203,194),
        DeckRule=C(77,80,76), Signal=C(255,119,70), Slot=C(102,105,100);
    public static event EventHandler Changed;
    static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

    static Theme()
    {
        Apply();
        try { SystemEvents.UserPreferenceChanged += delegate { bool was = Dark; Apply(); EventHandler h = Changed; if (was != Dark && h != null) h(null, EventArgs.Empty); }; }
        catch (Exception) { }
    }
    static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }
    static void Apply()
    {
        bool dark = false;
        try {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                dark = key != null && Object.Equals(key.GetValue("AppsUseLightTheme"), 0);
        } catch (Exception) { }
        Palette(dark);
    }
    internal static void Palette(bool dark)
    {
        Dark = dark;
        if (dark) {
            Window = C(28,30,29); Surface = C(35,37,36); SurfaceHi = C(49,52,50); Border = C(65,69,66);
            Ink = C(242,241,233); Muted = C(179,184,176); Accent = C(255,148,106); AccentSoft = C(64,46,37); OnAccent = C(39,25,17);
            Good = C(144,211,171); Warn = C(248,192,100); Bad = C(255,142,126); Track = C(83,87,81);
        } else {
            Window = C(246,246,241); Surface = C(253,253,249); SurfaceHi = C(235,236,230); Border = C(218,220,211);
            Ink = C(34,37,34); Muted = C(94,100,93); Accent = C(179,61,23); AccentSoft = C(250,233,220); OnAccent = C(255,255,253);
            Good = C(38,107,73); Warn = C(142,82,12); Bad = C(169,47,31); Track = C(201,204,196);
        }
    }

    static Font Cached(string name, float size, FontStyle style,float scale)
    {
        float px=(float)Math.Round(size*(96f/72f)*scale);
        string key = name + "|" + px + "|" + (int)style;
        lock (fonts) {
            Font f;
            if (!fonts.TryGetValue(key, out f)) {
                f = new Font(name, px, style, GraphicsUnit.Pixel);
                if (f.Name=="Microsoft Sans Serif" && f.Name!=name) {
                    f.Dispose();
                    f=new Font(name.StartsWith("Bahnschrift") ? "Segoe UI" : "Microsoft YaHei UI",px,
                        name.EndsWith("Medium") ? FontStyle.Bold : style,GraphicsUnit.Pixel);
                }
                fonts[key] = f;
            }
            return f;
        }
    }
    public static Font Face(Control c,float size,FontStyle style=FontStyle.Regular)
    {
        return Cached(style==FontStyle.Bold ? "Noto Sans SC Medium" : "Noto Sans SC",size,FontStyle.Regular,K(c));
    }
    public static Font MenuFont(Control anchor)
    {
        return Cached("Noto Sans SC",9.5f,FontStyle.Regular,anchor==null ? DpiWindow.ScaleAt(Screen.FromPoint(Cursor.Position)) : K(anchor));
    }
    public static Font Number(Control c,float size) { return Cached("Bahnschrift SemiBold",size,FontStyle.Regular,K(c)); }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetDpiForSystem();
    internal static float PreviewScale { get; set; }
    internal static readonly float SystemScale=DefaultScale();
    static float DefaultScale()
    {
        float dpi=96f;
        try { dpi=GetDpiForSystem(); }
        catch (EntryPointNotFoundException) { using (var g=Graphics.FromHwnd(IntPtr.Zero)) dpi=g.DpiX; }
        return Math.Max(1f,dpi/96f);
    }
    public static float K(Control c)
    {
        if (PreviewScale>0) return PreviewScale;
        var window=c==null ? null : c as DpiWindow ?? c.FindForm() as DpiWindow;
        return window!=null && window.UiScale>0 ? window.UiScale : SystemScale;
    }
    public static int Px(Control c, float v) { return (int)Math.Round(v * K(c)); }
    public static Color Pick(Tone t)
    {
        switch (t) {
            case Tone.Muted: return Muted;
            case Tone.Accent: return Accent;
            case Tone.Good: return Good;
            case Tone.Warn: return Warn;
            case Tone.Bad: return Bad;
            default: return Ink;
        }
    }
    public static Color Mix(Color a, Color b, float t)
    {
        t = Math.Max(0f, Math.Min(1f, t));
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }
    public static Color Meter(float v) { return v < 0.72f ? Good : (v < 0.9f ? Warn : Bad); }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window, string app, string list);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    // Asks Windows to draw a control's native parts (scroll bars, list headers) in the current light or dark look.
    public static void Native(Control c, bool header = false)
    {
        if (c == null || !c.IsHandleCreated) return;
        try {
            SetWindowTheme(c.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
            if (header) {
                IntPtr h = SendMessage(c.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero); // LVM_GETHEADER
                if (h != IntPtr.Zero) SetWindowTheme(h, Dark ? "DarkMode_ItemsView" : "Explorer", null);
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
    public static void Quality(Graphics g) { g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.Half; }
    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
    public static void Fill(Graphics g, RectangleF r, float radius, Color c)
    {
        using (var p = Round(r, radius)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
    }
    public static void Outline(Graphics g, RectangleF r, float radius, Color c, float width)
    {
        using (var p = Round(r, radius)) using (var pen = new Pen(c, width)) g.DrawPath(pen, p);
    }
    public static void Ring(Graphics g, RectangleF r, float radius, float k)
    {
        r.Inflate(-k, -k);
        Outline(g, r, radius, Accent, 2f * k);
    }
    public static void Draw(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags flags, bool middle = true)
    {
        if (r.Width<=0 || r.Height<=0) return;
        if ((flags & TextFormatFlags.WordBreak)==0) flags|=TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, s ?? "", f, r, c, flags | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | (middle ? TextFormatFlags.VerticalCenter : TextFormatFlags.Top));
    }
    public static int MeasureWrapped(string s, Font f, int width)
    {
        return TextRenderer.MeasureText(s ?? "", f, new Size(Math.Max(1, width), int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Height;
    }
    public static int Measure(string s, Font f)
    {
        return TextRenderer.MeasureText(s ?? "", f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
    }
}

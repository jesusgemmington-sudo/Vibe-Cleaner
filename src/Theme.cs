// Vibe Cleaner - dark theme: black, white and cyan (#0099CC).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VibeCleaner
{
    static class Theme
    {
        // Design tokens
        public static readonly Color Bg = Color.FromArgb(0x00, 0x00, 0x00);          // --bg-app
        public static readonly Color Panel = Color.FromArgb(0x11, 0x11, 0x11);       // --bg-panel
        public static readonly Color Raised = Color.FromArgb(0x1C, 0x1C, 0x1C);      // --bg-raised
        public static readonly Color Input = Color.FromArgb(0x05, 0x05, 0x05);       // --bg-input
        public static readonly Color Hover = Color.FromArgb(0x2E, 0x2E, 0x2E);       // --bg-hover over raised
        public static readonly Color Pressed = Color.FromArgb(0x3D, 0x3D, 0x3D);     // --bg-active over raised
        public static readonly Color Border = Color.FromArgb(0x38, 0x38, 0x38);      // --border (white 22%)
        public static readonly Color BorderStrong = Color.FromArgb(0x6B, 0x6B, 0x6B);// --border-strong
        public static readonly Color Text = Color.White;                             // --text
        public static readonly Color Muted = Color.FromArgb(0xBC, 0xBC, 0xBC);       // --text-muted
        public static readonly Color Faint = Color.FromArgb(0x94, 0x94, 0x94);       // --text-faint
        public static readonly Color Accent = Color.FromArgb(0x00, 0x99, 0xCC);      // --accent
        public static readonly Color AccentHover = Color.FromArgb(0x1A, 0xA8, 0xD6); // --accent-hover
        public static readonly Color AccentActive = Color.FromArgb(0x00, 0x86, 0xB3);// --accent-active
        public static readonly Color AccentText = Color.FromArgb(0x33, 0xB1, 0xDE);  // --accent-text-on-dark
        public static readonly Color AccentSoft = Color.FromArgb(0x00, 0x25, 0x31);  // --accent-soft over black
        public static readonly Color Selection = Color.FromArgb(0x00, 0x3B, 0x4F);   // cyan selection tint
        public static readonly Color Warning = Color.FromArgb(0xF5, 0xA5, 0x24);     // --warning
        public static readonly Color Danger = Color.FromArgb(0xE5, 0x48, 0x4D);      // --danger

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        // Undocumented but stable uxtheme exports used by Notepad++, Windows Terminal etc. for dark scrollbars.
        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        static extern int SetPreferredAppMode(int mode);
        [DllImport("uxtheme.dll", EntryPoint = "#133")]
        static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);

        // Call once at startup, before any window is created.
        public static void EnableDarkControls()
        {
            try { SetPreferredAppMode(2 /*ForceDark*/); } catch { }
        }

        static void DarkInput(IntPtr hwnd)
        {
            try { AllowDarkModeForWindow(hwnd, true); } catch { }
            SetWindowTheme(hwnd, "DarkMode_CFD", null);
        }

        static void DarkScrollbars(IntPtr hwnd)
        {
            try { AllowDarkModeForWindow(hwnd, true); } catch { }
            SetWindowTheme(hwnd, "DarkMode_Explorer", null);
            SendMessage(hwnd, 0x031A /*WM_THEMECHANGED*/, IntPtr.Zero, IntPtr.Zero);
        }

        // Black title bar with a cyan window border (Windows 11).
        public static void TitleBar(Form f)
        {
            Action apply = () =>
            {
                int on = 1, caption = ColorRef(Bg), border = ColorRef(Accent), text = ColorRef(Text);
                DwmSetWindowAttribute(f.Handle, 20, ref on, 4);       // DWMWA_USE_IMMERSIVE_DARK_MODE
                DwmSetWindowAttribute(f.Handle, 34, ref border, 4);   // DWMWA_BORDER_COLOR
                DwmSetWindowAttribute(f.Handle, 35, ref caption, 4);  // DWMWA_CAPTION_COLOR
                DwmSetWindowAttribute(f.Handle, 36, ref text, 4);     // DWMWA_TEXT_COLOR
            };
            if (f.IsHandleCreated) apply(); else f.HandleCreated += (s, e) => apply();
        }

        public static void MarkPrimary(Button b) { b.Tag = "primary"; }

        // Recursively styles standard controls.
        public static void Apply(Control root)
        {
            foreach (Control c in root.Controls)
            {
                var b = c as Button;
                if (b != null) StyleButton(b, (b.Tag as string) == "primary");
                else if (c is TextBox || c is ComboBox)
                {
                    // Windows' dark "common file dialog" theme gives inputs a dark border and drop-down.
                    c.BackColor = Input; c.ForeColor = Text;
                    var ctl = c;
                    if (ctl.IsHandleCreated) DarkInput(ctl.Handle); else ctl.HandleCreated += (s, e) => DarkInput(ctl.Handle);
                }
                else if (c is CheckBox)
                {
                    var ch = (CheckBox)c;
                    ch.FlatStyle = FlatStyle.Flat; ch.ForeColor = Text;
                    ch.FlatAppearance.BorderColor = BorderStrong; ch.FlatAppearance.CheckedBackColor = Accent;
                }
                else if (c is LinkLabel)
                {
                    var l = (LinkLabel)c;
                    l.LinkColor = AccentText; l.ActiveLinkColor = AccentHover; l.VisitedLinkColor = AccentText;
                    l.LinkBehavior = LinkBehavior.HoverUnderline;
                }
                else if (c is Label)
                {
                    if (c.ForeColor == SystemColors.GrayText) c.ForeColor = Faint;
                    else if (c.ForeColor == SystemColors.ControlText) c.ForeColor = Text;
                }
                var sc = c as ScrollableControl;
                if (sc != null && sc.AutoScroll)
                {
                    if (sc.IsHandleCreated) DarkScrollbars(sc.Handle); else sc.HandleCreated += (s, e) => DarkScrollbars(sc.Handle);
                }
                if (!(c is ListView)) Apply(c);
            }
        }

        static void StyleButton(Button b, bool primary)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.UseVisualStyleBackColor = false;
            b.Cursor = Cursors.Hand;
            b.FlatAppearance.BorderSize = 1;
            Action paint = () =>
            {
                bool p = primary && b.Enabled;
                b.BackColor = p ? Accent : Raised;
                b.ForeColor = Text;
                b.FlatAppearance.BorderColor = p ? Accent : Border;
                b.FlatAppearance.MouseOverBackColor = p ? AccentHover : Hover;
                b.FlatAppearance.MouseDownBackColor = p ? AccentActive : Pressed;
            };
            paint();
            b.EnabledChanged += (s, e) => paint();
        }

        // Dark, owner-drawn details ListView with cyan selection and checkboxes.
        public static void StyleListView(ListView lv, Func<int, int> px)
        {
            lv.BackColor = Panel;
            lv.ForeColor = Text;
            lv.BorderStyle = BorderStyle.None;
            lv.OwnerDraw = true;
            lv.GridLines = false;
            var dark = lv as DarkListView;
            if (dark != null) dark.Px = px;
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(lv, true, null);

            Action native = () =>
            {
                DarkScrollbars(lv.Handle);
                IntPtr header = SendMessage(lv.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero) SetWindowTheme(header, "DarkMode_ItemsView", null);
            };
            if (lv.IsHandleCreated) native(); else lv.HandleCreated += (s, e) => native();

            lv.DrawColumnHeader += (s, e) =>
            {
                using (var bg = new SolidBrush(Panel)) e.Graphics.FillRectangle(bg, e.Bounds);
                using (var pen = new Pen(Border))
                {
                    e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                    e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + px(6), e.Bounds.Right - 1, e.Bounds.Bottom - px(6));
                }
                var r = Rectangle.Inflate(e.Bounds, -px(8), 0);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
                if (e.Header.TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
                TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, r, Muted, flags);
            };
            lv.DrawItem += (s, e) => { if (lv.View != View.Details) e.DrawDefault = true; };
            lv.DrawSubItem += (s, e) =>
            {
                var g = e.Graphics;
                using (var bg = new SolidBrush(e.Item.Selected ? Selection : Panel)) g.FillRectangle(bg, e.Bounds);
                var r = e.Bounds;
                if (e.ColumnIndex == 0)
                {
                    if (lv.CheckBoxes)
                    {
                        int sz = px(14);
                        var box = new Rectangle(r.Left + px(6), r.Top + (r.Height - sz) / 2, sz, sz);
                        if (e.Item.Checked)
                        {
                            using (var fill = new SolidBrush(Accent)) g.FillRectangle(fill, box);
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            using (var pen = new Pen(Text, Math.Max(1.5f, px(2))))
                                g.DrawLines(pen, new[] {
                                    new Point(box.Left + sz * 3 / 14, box.Top + sz * 7 / 14),
                                    new Point(box.Left + sz * 6 / 14, box.Top + sz * 10 / 14),
                                    new Point(box.Left + sz * 11 / 14, box.Top + sz * 4 / 14) });
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.Default;
                        }
                        else using (var pen = new Pen(BorderStrong)) g.DrawRectangle(pen, box.X, box.Y, box.Width - 1, box.Height - 1);
                        r = new Rectangle(r.Left + px(28), r.Top, r.Width - px(28), r.Height);
                    }
                    else r = new Rectangle(r.Left + px(8), r.Top, r.Width - px(8), r.Height);
                }
                else r = Rectangle.Inflate(r, -px(8), 0);

                bool special = e.Item.ForeColor != lv.ForeColor && e.Item.ForeColor != SystemColors.WindowText;
                Color fore = special ? e.Item.ForeColor : (e.ColumnIndex == 0 ? Text : Muted);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                if (lv.Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right) flags |= TextFormatFlags.Right;
                TextRenderer.DrawText(g, e.SubItem.Text, lv.Font, r, fore, flags);
            };
            lv.ItemChecked += (s, e) => lv.Invalidate(e.Item.Bounds);
        }
    }

    // ListView that paints its own group headings (Windows draws them dark blue, unreadable on black).
    class DarkListView : ListView
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct NMHDR { public IntPtr hwndFrom; public UIntPtr idFrom; public int code; }   // padded to 24 bytes on x64

        [StructLayout(LayoutKind.Sequential)]
        struct NMLVCUSTOMDRAW
        {
            public NMHDR hdr;
            public int dwDrawStage; public IntPtr hdc; public RECT rc; public UIntPtr dwItemSpec; public uint uItemState; public IntPtr lItemlParam;
            public int clrText, clrTextBk, iSubItem, dwItemType, clrFace, iIconEffect, iIconPhase, iPartId, iStateId;
            public RECT rcText; public uint uAlign;
        }

        static readonly PropertyInfo GroupId = typeof(ListViewGroup).GetProperty("ID", BindingFlags.NonPublic | BindingFlags.Instance);
        public Func<int, int> Px = v => v;

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hwnd, out RECT r);

        int HeaderHeight()
        {
            IntPtr h = SendMessage(Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
            RECT r;
            return h != IntPtr.Zero && GetWindowRect(h, out r) ? r.Bottom - r.Top : 0;
        }

        protected override void WndProc(ref Message m)
        {
            const int OCM_NOTIFY = 0x204E, NM_CUSTOMDRAW = -12, CDDS_PREPAINT = 1, LVCDI_GROUP = 1, CDRF_SKIPDEFAULT = 4;
            if (m.Msg == OCM_NOTIFY && Marshal.ReadInt32(m.LParam, IntPtr.Size * 2) == NM_CUSTOMDRAW)
            {
                var cd = (NMLVCUSTOMDRAW)Marshal.PtrToStructure(m.LParam, typeof(NMLVCUSTOMDRAW));
                const int CDDS_POSTPAINT = 2, CDRF_NOTIFYPOSTPAINT = 0x10;
                bool listStage = cd.dwItemType == 0 || cd.dwItemType == 2;   // LVCDI_ITEM (whole control) or LVCDI_ITEMSLIST
                if (listStage && cd.dwDrawStage == CDDS_PREPAINT)
                {
                    base.WndProc(ref m);
                    m.Result = (IntPtr)(m.Result.ToInt64() | CDRF_NOTIFYPOSTPAINT);
                    return;
                }
                if (listStage && cd.dwDrawStage == CDDS_POSTPAINT)
                {
                    // Cover the column lines the theme paints into the empty space below the rows.
                    int bottom = 0;
                    foreach (ListViewItem it in Items) bottom = Math.Max(bottom, it.Bounds.Bottom);
                    var client = ClientRectangle;
                    if (bottom < client.Bottom)
                        using (var gr = Graphics.FromHdc(cd.hdc))
                        using (var bg = new SolidBrush(BackColor))
                            gr.FillRectangle(bg, 0, Math.Max(bottom, HeaderHeight()), client.Width, client.Bottom - Math.Max(bottom, HeaderHeight()));
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (cd.dwItemType == LVCDI_GROUP && cd.dwDrawStage == CDDS_PREPAINT)
                {
                    string text = "";
                    foreach (ListViewGroup g in Groups)
                        if (GroupId != null && (int)GroupId.GetValue(g, null) == (int)cd.dwItemSpec.ToUInt32()) { text = g.Header; break; }
                    using (var gr = Graphics.FromHdc(cd.hdc))
                    {
                        // rc covers the whole group; rcText is the heading row.
                        int top = cd.rcText.Bottom > cd.rcText.Top ? cd.rcText.Top : cd.rc.Top;
                        int bot = cd.rcText.Bottom > cd.rcText.Top ? cd.rcText.Bottom : cd.rc.Top + Font.Height + Px(10);
                        var r = Rectangle.FromLTRB(cd.rc.Left, top, cd.rc.Right, bot);
                        using (var bg = new SolidBrush(BackColor)) gr.FillRectangle(bg, r);
                        var tr = new Rectangle(r.Left + Px(8), r.Top, r.Width - Px(16), r.Height);
                        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                        using (var f = new Font(Font, FontStyle.Bold))
                        {
                            TextRenderer.DrawText(gr, text.ToUpperInvariant(), f, tr, Theme.AccentText, flags);
                            int w = TextRenderer.MeasureText(gr, text.ToUpperInvariant(), f).Width;
                            int y = r.Top + r.Height / 2;
                            using (var pen = new Pen(Theme.Border)) gr.DrawLine(pen, tr.Left + w + Px(8), y, r.Right - Px(8), y);
                        }
                    }
                    m.Result = (IntPtr)CDRF_SKIPDEFAULT;
                    return;
                }
            }
            base.WndProc(ref m);
        }
    }

    // Top bar: logo, app name and underlined tabs.
    class TabStrip : Control
    {
        public event Action<int> SelectedChanged;
        readonly List<string> titles = new List<string>();
        readonly List<Rectangle> rects = new List<Rectangle>();
        readonly Func<int, int> px;
        readonly Font titleFont, logoFont;
        int selected, hover = -1;

        public TabStrip(Func<int, int> px, Font baseFont)
        {
            this.px = px;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            Height = px(52);
            BackColor = Theme.Bg;
            Font = new Font(baseFont.FontFamily, 10f);
            titleFont = new Font(baseFont.FontFamily, 12f, FontStyle.Bold);
            logoFont = new Font(baseFont.FontFamily, 11f, FontStyle.Bold);
        }

        public void AddTab(string title) { titles.Add(title); Invalidate(); }

        public int SelectedIndex
        {
            get { return selected; }
            set { selected = value; Invalidate(); if (SelectedChanged != null) SelectedChanged(value); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int mid = Height / 2;
            var flagsC = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;

            // Logo: black rounded tile with a cyan outline and "V" (same as the app icon).
            var logo = new Rectangle(px(16), mid - px(14), px(28), px(28));
            int rad = px(5);
            using (var path = new System.Drawing.Drawing2D.GraphicsPath())
            {
                path.AddArc(logo.Left, logo.Top, rad * 2, rad * 2, 180, 90);
                path.AddArc(logo.Right - rad * 2, logo.Top, rad * 2, rad * 2, 270, 90);
                path.AddArc(logo.Right - rad * 2, logo.Bottom - rad * 2, rad * 2, rad * 2, 0, 90);
                path.AddArc(logo.Left, logo.Bottom - rad * 2, rad * 2, rad * 2, 90, 90);
                path.CloseFigure();
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillPath(Brushes.Black, path);
                using (var pen = new Pen(Theme.Accent, Math.Max(1.5f, px(2)))) g.DrawPath(pen, path);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.Default;
            }
            TextRenderer.DrawText(g, "V", logoFont, logo, Theme.Accent, flagsC);

            int x = logo.Right + px(10);
            var ts = TextRenderer.MeasureText(g, "Vibe Cleaner", titleFont);
            TextRenderer.DrawText(g, "Vibe Cleaner", titleFont, new Rectangle(x, 0, ts.Width, Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            x += ts.Width + px(28);

            rects.Clear();
            for (int i = 0; i < titles.Count; i++)
            {
                var size = TextRenderer.MeasureText(g, titles[i], Font);
                var r = new Rectangle(x, 0, size.Width + px(24), Height);
                rects.Add(r);
                Color c = i == selected || i == hover ? Theme.Text : Theme.Muted;
                TextRenderer.DrawText(g, titles[i], Font, r, c, flagsC);
                if (i == selected)
                    using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, r.Left + px(8), Height - px(3), r.Width - px(16), px(3));
                x = r.Right;
            }
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }

        int HitTest(Point p)
        {
            for (int i = 0; i < rects.Count; i++) if (rects[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h >= 0 && h != selected) SelectedIndex = h;
        }
    }
}

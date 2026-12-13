// Vibe Cleaner - dark confirmation dialog, a drop-in replacement for the Windows message box.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Windows.Forms;

namespace VibeCleaner
{
    static class DarkMessageBox
    {
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            using (var d = new DarkDialog(text, caption, buttons, icon)) return d.ShowDialog(owner);
        }
    }

    class DarkDialog : Form
    {
        readonly float scale;
        int Px(int v) { return (int)Math.Round(v * scale); }

        public DarkDialog(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            Font = SystemFonts.MessageBoxFont;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            Text = caption;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Bg; ForeColor = Theme.Text;
            Theme.TitleBar(this);

            // Icon: coloured circle with a glyph (cyan question/info, amber warning, red error).
            Color tone; string glyph;
            switch (icon)
            {
                case MessageBoxIcon.Warning: tone = Theme.Warning; glyph = "!"; break;
                case MessageBoxIcon.Error: tone = Theme.Danger; glyph = "×"; break;
                case MessageBoxIcon.Question: tone = Theme.Accent; glyph = "?"; break;
                default: tone = Theme.Accent; glyph = "i"; break;
            }
            var badge = new Panel { Location = new Point(Px(24), Px(24)), Size = new Size(Px(32), Px(32)) };
            badge.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(tone)) e.Graphics.FillEllipse(b, 0, 0, badge.Width - 1, badge.Height - 1);
                using (var f = new Font(Font.FontFamily, 13f, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, glyph, f, badge.ClientRectangle, icon == MessageBoxIcon.Warning ? Theme.Bg : Theme.Text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            };

            var maxText = Px(500);
            var lbl = new Label { Font = Font, AutoSize = true, MaximumSize = new Size(maxText, 0), Text = text, ForeColor = Theme.Text, Location = new Point(Px(72), Px(28)) };
            var textSize = lbl.GetPreferredSize(new Size(maxText, 0));

            // Buttons, primary (cyan) first in the list, laid out right to left.
            var defs = new List<KeyValuePair<string, DialogResult>>();
            switch (buttons)
            {
                case MessageBoxButtons.YesNo: defs.Add(Pair("Yes", DialogResult.Yes)); defs.Add(Pair("No", DialogResult.No)); break;
                case MessageBoxButtons.YesNoCancel: defs.Add(Pair("Yes", DialogResult.Yes)); defs.Add(Pair("No", DialogResult.No)); defs.Add(Pair("Cancel", DialogResult.Cancel)); break;
                case MessageBoxButtons.OKCancel: defs.Add(Pair("OK", DialogResult.OK)); defs.Add(Pair("Cancel", DialogResult.Cancel)); break;
                default: defs.Add(Pair("OK", DialogResult.OK)); break;
            }

            int footerH = Px(60);
            int contentH = Math.Max(Px(24) + badge.Height, lbl.Top + textSize.Height) + Px(24);
            int width = Math.Max(Px(400), lbl.Left + textSize.Width + Px(32));
            ClientSize = new Size(width, contentH + footerH);

            var footer = new Panel { Dock = DockStyle.Bottom, Height = footerH, BackColor = Theme.Panel };
            footer.Paint += (s, e) => { using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0); };

            int x = width - Px(16);
            Button primary = null, cancel = null;
            for (int i = defs.Count - 1; i >= 0; i--)
            {
                var b = new Button
                {
                    Text = defs[i].Key, DialogResult = defs[i].Value, AutoSize = false,
                    Size = new Size(Px(92), Px(32)), Top = (footerH - Px(32)) / 2
                };
                x -= b.Width;
                b.Left = x;
                x -= Px(8);
                footer.Controls.Add(b);
                if (i == 0) { primary = b; Theme.MarkPrimary(b); }
                if (defs[i].Value == DialogResult.No || defs[i].Value == DialogResult.Cancel) cancel = b;
            }
            AcceptButton = primary;
            CancelButton = cancel ?? primary;   // Esc closes a plain OK box

            Controls.Add(badge);
            Controls.Add(lbl);
            Controls.Add(footer);
            Theme.Apply(this);

            Shown += (s, e) =>
            {
                primary.Focus();
                if (icon == MessageBoxIcon.Error) SystemSounds.Hand.Play();
                else if (icon == MessageBoxIcon.Warning) SystemSounds.Exclamation.Play();
                else if (icon == MessageBoxIcon.Information) SystemSounds.Asterisk.Play();
            };
        }

        static KeyValuePair<string, DialogResult> Pair(string t, DialogResult r) { return new KeyValuePair<string, DialogResult>(t, r); }
    }
}

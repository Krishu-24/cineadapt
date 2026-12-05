using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    internal static class Theme {
        internal static readonly Color Canvas = Color.FromArgb(12, 14, 18), Panel = Color.FromArgb(21, 24, 30), Tile = Color.FromArgb(30, 34, 42), Ink = Color.FromArgb(233, 233, 237), Muted = Color.FromArgb(158, 168, 184), Accent = Color.FromArgb(239, 209, 160);
        internal static void Form(Form f) {
            f.BackColor = Canvas;
            f.ForeColor = Ink;
            f.Font = new Font("Segoe UI", 10);
            f.StartPosition = FormStartPosition.CenterScreen;
            f.AutoScaleMode = AutoScaleMode.Dpi;
        }
        internal static Button Button(string text, EventHandler click) {
            var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(85, 36), FlatStyle = FlatStyle.Flat, BackColor = Tile, ForeColor = Ink, Margin = new Padding(4), Padding = new Padding(9, 3, 9, 3) };
            b.FlatAppearance.BorderColor = Color.FromArgb(53, 59, 71);
            b.Click += click;
            return b;
        }
        internal static Label Label(string text, int size, Color color) {
            return new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI", size), ForeColor = color, Margin = new Padding(0, 0, 0, 10) };
        }
        internal static ComboBox Choice(string[] items) {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, BackColor = Tile, ForeColor = Ink, FlatStyle = FlatStyle.Flat, Margin = new Padding(5) };
            box.Items.AddRange(items);
            box.SelectedIndex = 0;
            return box;
        }
        internal static TextBox Readout() {
            return new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Panel, ForeColor = Ink, Font = new Font("Segoe UI", 10), Dock = DockStyle.Fill, TabStop = false };
        }
        internal static string Clock(double seconds) {
            return Timecode.Clock(seconds);
        }
    }
    internal sealed class TrackChoice {
        // Keys: "|" separated badge keys shown before the label (audio tracks). Tip: full detail for the tooltip.
        public object Id { get; set; } public string Label { get; set; } public string Keys { get; set; } public string Tip { get; set; }
        public override string ToString() {
            return Label;
        }
    }
}

using System.Drawing;
using System.Windows.Forms;

namespace NetworkCentral.Plugin.Admin
{
    /// <summary>
    /// The building blocks of the Management Client pages: standard controls in a two-column form (labels 180 px
    /// wide), so the common page and every manufacturer's connection panel line up and look like XProtect's own.
    /// </summary>
    internal static class AdminLayout
    {
        public const int LabelWidth = 180;

        public static GroupBox Group(string title) => new GroupBox
        {
            Text = title,
            AutoSize = true,
            Dock = DockStyle.Top,
            Padding = new Padding(10, 8, 10, 10),
            Margin = new Padding(0, 0, 0, 12),
            MinimumSize = new Size(900, 0),
        };

        /// <summary>A two-column form: label, then the field with its notes.</summary>
        public static TableLayoutPanel Form()
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelWidth));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return t;
        }

        public static void Row(TableLayoutPanel t, string label, Control field, Label? note = null)
        {
            var l = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, 7, 8, 3) };
            if (field is TextBox || field is ComboBox) field.Width = 360;
            var stack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 3, 0, 3) };
            stack.Controls.Add(field);
            if (note != null) stack.Controls.Add(note);
            t.Controls.Add(l);
            t.Controls.Add(stack);
        }

        public static Control WithUnit(NumericUpDown n, string unit)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            n.Width = 60;
            f.Controls.Add(n);
            f.Controls.Add(new Label { Text = unit, AutoSize = true, Margin = new Padding(6, 6, 0, 0), ForeColor = SystemColors.GrayText });
            return f;
        }

        public static Label Note(string text) =>
            new Label { Text = text, AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 2, 0, 4) };

        public static NumericUpDown Number(int min, int max) => new NumericUpDown { Minimum = min, Maximum = max, Width = 60 };

        public static Color Good => Color.FromArgb(0, 110, 40);

        public static Color Bad => Color.FromArgb(170, 30, 30);
    }
}

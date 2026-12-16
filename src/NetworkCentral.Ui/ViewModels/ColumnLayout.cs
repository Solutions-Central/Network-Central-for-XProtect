using System;
using System.Collections.Generic;
using System.Windows;
using NetworkCentral.Core.Layout;

namespace NetworkCentral.Ui.ViewModels
{
    /// <summary>
    /// One table's column widths for the view. The header and every row bind to the same instance
    /// (<c>{Binding Columns[Link]}</c>), so a drag in the header moves the whole column at once.
    /// Rows hold it themselves rather than looking it up through the page, which would resolve late and
    /// lay every row out at the wrong width for a moment on each refresh.
    /// </summary>
    public sealed class ColumnLayout : ObservableObject
    {
        private readonly ColumnWidths _widths;

        public ColumnLayout(string table, double fillMin, IEnumerable<ColumnSpec> leftOfFill, IEnumerable<ColumnSpec> rightOfFill)
        {
            _widths = new ColumnWidths(table, fillMin, leftOfFill, rightOfFill);
            Load();
        }

        /// <summary>
        /// Where the widths are remembered for this Windows user. The Smart Client sets it before the Network
        /// tab is built; when it is null (the preview tool) nothing is read or written.
        /// </summary>
        public static string? FilePath { get; set; }

        public GridLength this[string name] => new GridLength(_widths[name]);

        public string Table => _widths.Table;

        /// <summary>Columns left of the fill column are dragged by their right edge, the others by their left edge.</summary>
        public bool IsLeftOfFill(string name) => _widths.IsLeftOfFill(name);

        public double Width(string name) => _widths[name];

        public void Resize(string name, double change, double tableWidth)
        {
            if (_widths.Resize(name, change, tableWidth)) Raise("Item[]");
        }

        public void Reset(string name)
        {
            if (_widths.Reset(name))
            {
                Raise("Item[]");
                Save();
            }
        }

        /// <summary>Remembers the widths. Never fails the screen: a file that cannot be written is left alone.</summary>
        public void Save()
        {
            string? path = FilePath;
            if (path == null) return;
            try
            {
                LayoutFile.Write(path, _widths.Table, _widths.ToText());
            }
            catch (Exception)
            {
                // Widths still apply until the Smart Client closes.
            }
        }

        private void Load()
        {
            string? path = FilePath;
            if (path == null) return;
            try
            {
                if (LayoutFile.Read(path).TryGetValue(_widths.Table, out string? text)) _widths.Apply(text);
            }
            catch (Exception)
            {
                // A damaged file means the starting widths.
            }
        }
    }
}

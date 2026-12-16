using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace NetworkCentral.Core.Layout
{
    /// <summary>A column people can resize: its starting width and how narrow or wide it may get.</summary>
    public sealed class ColumnSpec
    {
        public ColumnSpec(string name, double width, double min, double max)
        {
            Name = name;
            Width = width;
            Min = min;
            Max = max;
        }

        public string Name { get; }

        public double Width { get; }

        public double Min { get; }

        public double Max { get; }
    }

    /// <summary>
    /// The column widths of one table. One column fills whatever is left; every other column has a width that
    /// people drag. Columns left of the fill column are resized by their right edge, the ones right of it by
    /// their left edge, so every divider in the header can be dragged.
    /// </summary>
    public sealed class ColumnWidths
    {
        private readonly Dictionary<string, ColumnSpec> _specs = new Dictionary<string, ColumnSpec>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _widths = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _leftOfFill = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _order = new List<string>();

        public ColumnWidths(string table, double fillMin, IEnumerable<ColumnSpec> leftOfFill, IEnumerable<ColumnSpec> rightOfFill)
        {
            Table = table;
            FillMin = fillMin;
            foreach (ColumnSpec c in leftOfFill)
            {
                Add(c);
                _leftOfFill.Add(c.Name);
            }

            foreach (ColumnSpec c in rightOfFill) Add(c);
        }

        /// <summary>The table's name in the layout file.</summary>
        public string Table { get; }

        /// <summary>The fill column never gets narrower than this through a drag.</summary>
        public double FillMin { get; }

        public IReadOnlyList<string> Columns => _order;

        public double this[string name] => _widths[name];

        /// <summary>True when the column sits left of the fill column, so its right edge is the one dragged.</summary>
        public bool IsLeftOfFill(string name) => _leftOfFill.Contains(name);

        /// <summary>
        /// Makes a column wider (positive) or narrower (negative), within its limits. When the table's width is
        /// known, a column only grows while the fill column keeps <see cref="FillMin"/>. Returns false when
        /// nothing changed.
        /// </summary>
        public bool Resize(string name, double change, double tableWidth)
        {
            if (!_specs.TryGetValue(name, out ColumnSpec? spec) || double.IsNaN(change)) return false;
            double old = _widths[name];
            double wanted = Clamp(old + change, spec.Min, spec.Max);
            if (wanted > old && tableWidth > 0)
            {
                double others = _widths.Where(w => !string.Equals(w.Key, name, StringComparison.OrdinalIgnoreCase)).Sum(w => w.Value);
                double room = tableWidth - FillMin - others;
                wanted = Math.Min(wanted, Math.Max(old, room));
            }

            wanted = Math.Round(wanted);
            if (wanted == old) return false;
            _widths[name] = wanted;
            return true;
        }

        /// <summary>Puts one column back to its starting width. Returns false when it already was.</summary>
        public bool Reset(string name)
        {
            if (!_specs.TryGetValue(name, out ColumnSpec? spec) || _widths[name] == spec.Width) return false;
            _widths[name] = spec.Width;
            return true;
        }

        /// <summary>The widths as one line, for example "When=160; What=260; By=130".</summary>
        public string ToText() =>
            string.Join("; ", _order.Select(n => n + "=" + _widths[n].ToString("0", CultureInfo.InvariantCulture)));

        /// <summary>Takes widths saved by <see cref="ToText"/>. Unknown columns and bad numbers are ignored; widths are kept within limits.</summary>
        public void Apply(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (string part in text!.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string name = part.Substring(0, eq).Trim();
                if (!_specs.TryGetValue(name, out ColumnSpec? spec)) continue;
                if (!double.TryParse(part.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double w) || double.IsNaN(w) || double.IsInfinity(w)) continue;
                _widths[spec.Name] = Math.Round(Clamp(w, spec.Min, spec.Max));
            }
        }

        private void Add(ColumnSpec c)
        {
            _specs[c.Name] = c;
            _widths[c.Name] = c.Width;
            _order.Add(c.Name);
        }

        private static double Clamp(double v, double min, double max) => v < min ? min : v > max ? max : v;
    }

    /// <summary>
    /// The file that remembers column widths for one Windows user: one line per table, such as
    /// "Activity: When=160; What=260; By=130".
    /// </summary>
    public static class LayoutFile
    {
        public static IDictionary<string, string> Read(string path)
        {
            var tables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return tables;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                tables[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
            }

            return tables;
        }

        /// <summary>Replaces one table's line and keeps the others.</summary>
        public static void Write(string path, string table, string widths)
        {
            IDictionary<string, string> tables = Read(path);
            tables[table] = widths;
            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            string temp = path + ".tmp";
            File.WriteAllLines(temp, tables.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase).Select(t => t.Key + ": " + t.Value), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }
}

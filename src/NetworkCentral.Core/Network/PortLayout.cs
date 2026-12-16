using System;
using System.Collections.Generic;
using System.Linq;

namespace NetworkCentral.Core.Network
{
    /// <summary>
    /// One block of ports on the front of a device, as a grid. <see cref="Cells"/> runs row by row; a null cell
    /// is empty space.
    /// </summary>
    public sealed record PortBlock(int Rows, int Columns, IReadOnlyList<int?> Cells)
    {
        /// <summary>SFP and SFP+ cages, drawn a little apart from the RJ45 ports.</summary>
        public bool IsSfp { get; init; }
    }

    /// <summary>
    /// Arranges a device's ports the way they sit on the hardware. Measured from Ubiquiti's front-panel
    /// pictures:
    /// <list type="bullet">
    /// <item>Pro, standard and Enterprise rack switches: blocks of 6 columns in two rows, odd ports on top; SFP+ cages stacked in pairs.</item>
    /// <item>Pro Max: blocks of 8 columns; up to 24 ports in one row with the SFP+ cages side by side, more in two rows.</item>
    /// <item>Dream Machine gateways: LAN ports in two rows, the WAN port on its own, SFP+ cages stacked.</item>
    /// <item>Lite and Ultra desktop switches: blocks of 4 columns, two rows above 8 ports.</item>
    /// <item>Flex and other small switches: one row.</item>
    /// </list>
    /// A model it does not know gets the closest of these by size.
    /// </summary>
    public static class PortLayout
    {
        public static IReadOnlyList<PortBlock> For(string? model, IEnumerable<(int Index, bool IsSfp)> ports)
        {
            string m = model ?? string.Empty;
            bool Has(string s) => m.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
            var all = ports.OrderBy(p => p.Index).ToList();
            var rj = all.Where(p => !p.IsSfp).Select(p => p.Index).ToList();
            var sfp = all.Where(p => p.IsSfp).Select(p => p.Index).ToList();
            var blocks = new List<PortBlock>();

            if ((Has("UDM") || Has("Dream Machine") || Has("UXG")) && rj.Count >= 9)
            {
                // LAN ports in two rows, then the WAN port by itself, low, as on the Dream Machine Pro.
                blocks.AddRange(Blocks(rj.Take(rj.Count - 1).ToList(), rows: 2, blockColumns: 8));
                blocks.Add(new PortBlock(2, 1, new int?[] { null, rj[rj.Count - 1] }));
                if (sfp.Count > 0) blocks.Add(Sfp(sfp, stacked: true));
                return blocks;
            }

            if (Has("Flex") || (rj.Count <= 8 && !Has("Lite") && !Has("Ultra")))
            {
                blocks.AddRange(Blocks(rj, rows: 1, blockColumns: Math.Max(1, rj.Count)));
                if (sfp.Count > 0) blocks.Add(Sfp(sfp, stacked: false));
                return blocks;
            }

            if (Has("Lite") || Has("Ultra"))
            {
                int rows = rj.Count > 8 ? 2 : 1;
                blocks.AddRange(Blocks(rj, rows, blockColumns: 4));
                if (sfp.Count > 0) blocks.Add(Sfp(sfp, stacked: rows == 2));
                return blocks;
            }

            if (Has("Pro Max"))
            {
                int rows = rj.Count > 24 ? 2 : 1;
                blocks.AddRange(Blocks(rj, rows, blockColumns: 8));
                if (sfp.Count > 0) blocks.Add(Sfp(sfp, stacked: rows == 2));
                return blocks;
            }

            blocks.AddRange(Blocks(rj, rows: 2, blockColumns: 6));
            if (sfp.Count > 0) blocks.Add(Sfp(sfp, stacked: true));
            return blocks;
        }

        /// <summary>Columns across every block, for sizing the drawing.</summary>
        public static int TotalColumns(IReadOnlyList<PortBlock> blocks) => blocks.Sum(b => b.Columns);

        private static IEnumerable<PortBlock> Blocks(List<int> ports, int rows, int blockColumns)
        {
            int perBlock = rows * blockColumns;
            for (int start = 0; start < ports.Count; start += perBlock)
            {
                var chunk = ports.Skip(start).Take(perBlock).ToList();
                int cols = (chunk.Count + rows - 1) / rows;
                var cells = new int?[rows * cols];
                for (int i = 0; i < chunk.Count; i++)
                {
                    // Two rows: odd ports on top, even below, column by column.
                    int row = rows == 2 ? i % 2 : 0;
                    int col = rows == 2 ? i / 2 : i;
                    cells[row * cols + col] = chunk[i];
                }

                yield return new PortBlock(rows, cols, cells);
            }
        }

        private static PortBlock Sfp(List<int> ports, bool stacked)
        {
            if (!stacked || ports.Count == 1) return new PortBlock(1, ports.Count, ports.Select(p => (int?)p).ToList()) { IsSfp = true };
            PortBlock b = Blocks(ports, rows: 2, blockColumns: ports.Count).First();
            return b with { IsSfp = true };
        }
    }
}

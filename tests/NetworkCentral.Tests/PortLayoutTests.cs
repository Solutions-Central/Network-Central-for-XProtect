using NetworkCentral.Core.Network;

namespace NetworkCentral.Tests;

public class PortLayoutTests
{
    private static IEnumerable<(int, bool)> Ports(int rj45, int sfp) =>
        Enumerable.Range(1, rj45 + sfp).Select(i => (i, i > rj45));

    private static string Row(PortBlock b, int row) =>
        string.Join(" ", Enumerable.Range(0, b.Columns).Select(c => b.Cells[row * b.Columns + c]?.ToString() ?? "-"));

    [Fact]
    public void Pro_24_has_two_blocks_of_six_columns_and_stacked_sfp()
    {
        var blocks = PortLayout.For("USW Pro 24 PoE", Ports(24, 2));

        Assert.Equal(3, blocks.Count);
        Assert.Equal("1 3 5 7 9 11", Row(blocks[0], 0));
        Assert.Equal("2 4 6 8 10 12", Row(blocks[0], 1));
        Assert.Equal("13 15 17 19 21 23", Row(blocks[1], 0));
        Assert.True(blocks[2].IsSfp);
        Assert.Equal((2, 1), (blocks[2].Rows, blocks[2].Columns));
        Assert.Equal("25", Row(blocks[2], 0));
        Assert.Equal("26", Row(blocks[2], 1));
    }

    [Fact]
    public void Pro_Max_24_is_one_row_in_blocks_of_eight_with_sfp_side_by_side()
    {
        var blocks = PortLayout.For("USW Pro Max 24 PoE", Ports(24, 2));

        Assert.Equal(4, blocks.Count);
        Assert.All(blocks.Take(3), b => Assert.Equal((1, 8), (b.Rows, b.Columns)));
        Assert.Equal("1 2 3 4 5 6 7 8", Row(blocks[0], 0));
        Assert.Equal("17 18 19 20 21 22 23 24", Row(blocks[2], 0));
        Assert.Equal("25 26", Row(blocks[3], 0));
        Assert.Equal(1, blocks[3].Rows);
    }

    [Fact]
    public void Pro_Max_48_is_two_rows_in_blocks_of_eight_with_sfp_in_pairs()
    {
        var blocks = PortLayout.For("USW Pro Max 48 PoE", Ports(48, 4));

        Assert.Equal(4, blocks.Count);
        Assert.Equal("1 3 5 7 9 11 13 15", Row(blocks[0], 0));
        Assert.Equal("34 36 38 40 42 44 46 48", Row(blocks[2], 1));
        Assert.Equal("49 51", Row(blocks[3], 0));
        Assert.Equal("50 52", Row(blocks[3], 1));
    }

    [Fact]
    public void Dream_Machine_Pro_has_lan_block_wan_alone_and_stacked_sfp()
    {
        var blocks = PortLayout.For("UDM Pro", Ports(9, 2));

        Assert.Equal(3, blocks.Count);
        Assert.Equal("1 3 5 7", Row(blocks[0], 0));
        Assert.Equal("2 4 6 8", Row(blocks[0], 1));
        Assert.Equal("-", Row(blocks[1], 0));
        Assert.Equal("9", Row(blocks[1], 1));
        Assert.Equal("10", Row(blocks[2], 0));
        Assert.Equal("11", Row(blocks[2], 1));
    }

    [Fact]
    public void Lite_switches_use_blocks_of_four()
    {
        var lite16 = PortLayout.For("USW Lite 16 PoE", Ports(16, 0));
        Assert.Equal(2, lite16.Count);
        Assert.Equal("1 3 5 7", Row(lite16[0], 0));
        Assert.Equal("10 12 14 16", Row(lite16[1], 1));

        var lite8 = PortLayout.For("USW Lite 8 PoE", Ports(8, 0));
        Assert.Equal(2, lite8.Count);
        Assert.Equal("1 2 3 4", Row(lite8[0], 0));
        Assert.Equal("5 6 7 8", Row(lite8[1], 0));
    }

    [Fact]
    public void Flex_and_small_unknown_devices_are_one_row()
    {
        var flex = PortLayout.For("USW Flex", Ports(5, 0));
        Assert.Equal("1 2 3 4 5", Row(Assert.Single(flex), 0));
        Assert.Single(PortLayout.For("Something New", Ports(6, 0)));
    }

    [Fact]
    public void Unknown_rack_switches_get_the_standard_rack_layout()
    {
        var blocks = PortLayout.For("USW Enterprise 48 PoE", Ports(48, 4));
        Assert.Equal(5, blocks.Count);
        Assert.Equal(6, blocks[0].Columns);
        Assert.Equal(26, PortLayout.TotalColumns(blocks));
    }

    [Fact]
    public void Every_port_appears_exactly_once()
    {
        foreach (var (model, rj, sfp) in new[] { ("USW Pro 24 PoE", 24, 2), ("USW Pro Max 48 PoE", 48, 4), ("UDM Pro", 9, 2), ("USW Lite 16 PoE", 16, 0), ("USW 16 PoE", 15, 1) })
        {
            var cells = PortLayout.For(model, Ports(rj, sfp)).SelectMany(b => b.Cells).Where(c => c != null).Select(c => c!.Value).OrderBy(c => c).ToList();
            Assert.Equal(Enumerable.Range(1, rj + sfp), cells);
        }
    }
}

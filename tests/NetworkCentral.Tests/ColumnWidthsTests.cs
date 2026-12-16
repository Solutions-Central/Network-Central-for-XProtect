using System;
using System.IO;
using NetworkCentral.Core.Layout;
using Xunit;

namespace NetworkCentral.Tests
{
    public class ColumnWidthsTests
    {
        private static ColumnWidths Ports() => new ColumnWidths("Ports", 80,
            new[] { new ColumnSpec("Port", 64, 44, 160) },
            new[] { new ColumnSpec("Link", 110, 60, 300), new ColumnSpec("PoE", 90, 50, 250), new ColumnSpec("Status", 160, 100, 300) });

        [Fact]
        public void Starts_at_the_starting_widths()
        {
            ColumnWidths w = Ports();
            Assert.Equal(64, w["Port"]);
            Assert.Equal(160, w["Status"]);
            Assert.True(w.IsLeftOfFill("Port"));
            Assert.False(w.IsLeftOfFill("Link"));
        }

        [Fact]
        public void Resizing_stays_within_the_column_limits()
        {
            ColumnWidths w = Ports();
            Assert.True(w.Resize("Port", -500, 0));
            Assert.Equal(44, w["Port"]);
            Assert.True(w.Resize("Port", 500, 0));
            Assert.Equal(160, w["Port"]);
            Assert.False(w.Resize("Port", 10, 0));
        }

        [Fact]
        public void A_column_only_grows_while_the_fill_column_keeps_its_minimum()
        {
            ColumnWidths w = Ports();
            // 64 + 110 + 90 + 160 = 424 of 600: the fill column has 176, so Link may grow by 96 at most.
            Assert.True(w.Resize("Link", 150, 600));
            Assert.Equal(206, w["Link"]);
            Assert.False(w.Resize("Link", 10, 600));
            Assert.True(w.Resize("Link", -20, 600));
            Assert.Equal(186, w["Link"]);
        }

        [Fact]
        public void Shrinking_is_allowed_even_when_the_table_is_already_too_narrow()
        {
            ColumnWidths w = Ports();
            Assert.False(w.Resize("Status", 30, 300));
            Assert.True(w.Resize("Status", -30, 300));
            Assert.Equal(130, w["Status"]);
        }

        [Fact]
        public void Reset_puts_a_column_back()
        {
            ColumnWidths w = Ports();
            w.Resize("PoE", 40, 0);
            Assert.True(w.Reset("PoE"));
            Assert.Equal(90, w["PoE"]);
            Assert.False(w.Reset("PoE"));
        }

        [Fact]
        public void Widths_round_trip_as_text_and_bad_parts_are_ignored()
        {
            ColumnWidths w = Ports();
            w.Resize("Link", 20, 0);
            string text = w.ToText();
            Assert.Equal("Port=64; Link=130; PoE=90; Status=160", text);

            ColumnWidths back = Ports();
            back.Apply("Port=100; Link=x; Nope=5; Status=9999; ;=;PoE");
            Assert.Equal(100, back["Port"]);
            Assert.Equal(110, back["Link"]);
            Assert.Equal(300, back["Status"]);
            Assert.Equal(90, back["PoE"]);
        }

        [Fact]
        public void The_layout_file_keeps_one_line_per_table()
        {
            string folder = Path.Combine(Path.GetTempPath(), "xpunifi-layout-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(folder, "layout.txt");
            try
            {
                LayoutFile.Write(file, "Ports", "Port=70");
                LayoutFile.Write(file, "Activity", "When=150");
                LayoutFile.Write(file, "Ports", "Port=80");
                var tables = LayoutFile.Read(file);
                Assert.Equal(2, tables.Count);
                Assert.Equal("Port=80", tables["Ports"]);
                Assert.Equal("When=150", tables["Activity"]);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
    }
}

using MDBNavigator.Providers.Abstractions.Activity;
using Table = MDBNavigator.Providers.Oracle.OracleTableSizes.Table;
using Part = MDBNavigator.Providers.Oracle.OracleTableSizes.Part;
using Index = MDBNavigator.Providers.Oracle.OracleTableSizes.Index;
using Lob = MDBNavigator.Providers.Oracle.OracleTableSizes.Lob;
using Segment = MDBNavigator.Providers.Oracle.OracleTableSizes.Segment;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleTableSizesTests
    {
        private static Table Of(string name, long? rows = null, long? blocks = null, string? space = null) => new() { Name = name, Rows = rows, Blocks = blocks, Tablespace = space, Listed = 1, TakesSpace = 1 };

        private static Segment Seg(string name, long bytes, string kind = "TABLE", string owner = "APP") => new() { Owner = owner, Name = name, Kind = kind, Bytes = bytes };

        private static Index Ix(string name, string table, string type = "NORMAL", string owner = "APP", long? blocks = null) => new() { Owner = owner, Name = name, Table = table, Type = type, Blocks = blocks };

        private static string[] Texts(TableSizes sizes) => sizes.Tables.Select(t => $"{t.Name} {t.EstimatedRows} {t.TableBytes}+{t.IndexBytes}={t.TotalBytes}").ToArray();

        [Fact]
        public void A_table_has_everything_that_is_stored_for_it()
        {
            Table[] tables =
            [
                Of("T", rows: 5), Of("IOT"), new() { Name = "SYS_IOT_OVER_1", IotType = "IOT_OVERFLOW", IotName = "IOT" }, Of("NEST"),
                new() { Name = "INNER_STORE" }, new() { Name = "OUTER_STORE" }, Of("EMPTY"), Of("MV_STORE", rows: 3)
            ];

            var sizes = OracleTableSizes.Measure("APP", tables, [new Part { Name = "MV_STORE", Table = "MV" }],
                // A nested table in a nested table, the inner one first.
                [new Part { Name = "INNER_STORE", Table = "OUTER_STORE" }, new Part { Name = "OUTER_STORE", Table = "NEST" }],
                [Ix("T", "T"), Ix("THEIRS", "T", owner: "OTHER"), Ix("SYS_IOT_TOP_1", "IOT", "IOT - TOP"), Ix("IX_INNER", "INNER_STORE")],
                [new Lob { Table = "T", Name = "SYS_LOB1", IndexName = "SYS_IL1" }],
                [
                    Seg("T", 1000), Seg("T", 10, "INDEX"), Seg("THEIRS", 5, "INDEX", "OTHER"), Seg("SYS_LOB1", 200, "LOB"), Seg("SYS_IL1", 30, "INDEX"),
                    Seg("SYS_IOT_TOP_1", 400, "INDEX"), Seg("SYS_IOT_OVER_1", 50), Seg("NEST", 20), Seg("OUTER_STORE", 7), Seg("INNER_STORE", 3), Seg("IX_INNER", 2, "INDEX"),
                    Seg("MV_STORE", 60), Seg("BIN$x==$0", 9999), Seg("T", 9999, owner: "OTHER"), Seg("T", 9999, "LOB")
                ]);

            Assert.Equal(["T 5 1230+15=1245", "IOT  450+0=450", "MV 3 60+0=60", "NEST  30+2=32", "EMPTY  0+0=0"], Texts(sizes));
            Assert.All(sizes.Tables, table => Assert.Equal("APP", table.Schema));
            Assert.False(sizes.IsEstimate);
            Assert.Equal(0, sizes.UnknownTables);
            Assert.Equal(0, sizes.LockedTables);
        }

        [Fact]
        public void An_estimate_counts_blocks_and_leaves_out_what_has_no_statistics()
        {
            Table[] tables = [Of("T", rows: 5, blocks: 10), Of("BIG_BLOCKS", rows: 1, blocks: 1, space: "WIDE"), Of("NEW"), Of("IOT", rows: 9), Of("NEW_IOT"), new() { Name = "TEMP", Listed = 1 }];

            var sizes = OracleTableSizes.Estimate("APP", tables, [], [], [Ix("IX", "T", blocks: 2), Ix("NEW_IX", "NEW", blocks: 7), Ix("TOP", "IOT", "IOT - TOP", blocks: 3), Ix("TEMP_IX", "TEMP", blocks: 5)],
                [new() { Name = "WIDE", BlockSize = 32768 }]);

            Assert.Equal(["T 5 81920+16384=98304", "BIG_BLOCKS 1 32768+0=32768", "IOT 9 24576+0=24576", "TEMP  0+0=0"], Texts(sizes));
            Assert.True(sizes.IsEstimate);
            Assert.Equal(2, sizes.UnknownTables);
        }

        [Fact]
        public void The_list_has_the_200_largest()
        {
            var tables = Enumerable.Range(1, 250).Select(n => Of($"T{n}")).ToList();

            var sizes = OracleTableSizes.Measure("APP", tables, [], [], [], [], tables.Select((table, n) => Seg(table.Name, n)).ToList());

            Assert.Equal(200, sizes.Tables.Count);
            Assert.Equal("T250", sizes.Tables[0].Name);
        }
    }
}

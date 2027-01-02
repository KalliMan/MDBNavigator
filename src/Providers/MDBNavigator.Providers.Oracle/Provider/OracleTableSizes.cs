using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.Oracle
{
    // Adds up what is stored for each table and materialized view of a schema. Oracle stores a table's large values, its nested tables and the
    // rest of an index-organized table's rows as segments of their own, mostly under names it made up; the catalog says whose they are.
    internal static class OracleTableSizes
    {
        // The app's limit, as the other servers'.
        private const int MaxTables = 200;
        // Oracle's default, for a tablespace that the user can't look up, and for a partitioned table, whose partitions can be in several. Most
        // databases have no other.
        private const int UsualBlockSize = 8192;

        // ALL_TABLES. Blocks and Rows are of the last statistics, null without any. Listed: it is in the tree, not another one's storage.
        internal sealed class Table
        {
            public string Name { get; set; } = "";
            public long? Rows { get; set; }
            public long? Blocks { get; set; }
            public string? IotType { get; set; }
            // The table whose rows go on in this one (IOT_OVERFLOW).
            public string? IotName { get; set; }
            public string? Tablespace { get; set; }
            public int Listed { get; set; }
            // 0: a temporary or an external table, which has nothing in the schema's storage.
            public int TakesSpace { get; set; }
        }

        // Name is the storage of Table: a nested table's, or a materialized view's own table, which has mostly the same name.
        internal sealed class Part
        {
            public string Name { get; set; } = "";
            public string Table { get; set; } = "";
        }

        internal sealed class Index
        {
            public string Owner { get; set; } = "";
            public string Name { get; set; } = "";
            public string Table { get; set; } = "";
            public string Type { get; set; } = "";
            public long? Blocks { get; set; }
            public string? Tablespace { get; set; }
            // An index-organized table is stored in its primary key, and a large value's index belongs to the value.
            internal bool IsStorage => Type is "IOT - TOP" or "LOB";
        }

        internal sealed class Lob
        {
            public string Table { get; set; } = "";
            public string Name { get; set; } = "";
            public string? IndexName { get; set; }
        }

        // Kind: TABLE, INDEX or LOB. A table and an index can have the same name.
        internal sealed class Segment
        {
            public string Owner { get; set; } = "";
            public string Name { get; set; } = "";
            public string Kind { get; set; } = "";
            public long Bytes { get; set; }
        }

        internal sealed class Tablespace
        {
            public string Name { get; set; } = "";
            public long BlockSize { get; set; }
        }

        private sealed class Sum
        {
            public required string Name { get; init; }
            public long? Rows { get; init; }
            public long TableBytes { get; set; }
            public long IndexBytes { get; set; }
            public bool IsUnknown { get; set; }
        }

        // From the segments. A table without one, such as a new or a temporary one, takes no space.
        internal static TableSizes Measure(string schema, IReadOnlyList<Table> tables, IReadOnlyList<Part> views, IReadOnlyList<Part> nested,
            IReadOnlyList<Index> indexes, IReadOnlyList<Lob> lobs, IReadOnlyList<Segment> segments)
        {
            var sums = Sums(tables, views, nested);
            var lobTables = lobs.GroupBy(lob => lob.Name, StringComparer.Ordinal).ToDictionary(lob => lob.Key, lob => lob.First().Table, StringComparer.Ordinal);
            var indexTables = new Dictionary<(string, string), (string Table, bool IsStorage)>();
            foreach (var index in indexes)
            {
                indexTables[(index.Owner, index.Name)] = (index.Table, index.IsStorage);
            }
            foreach (var lob in lobs.Where(lob => lob.IndexName is not null))
            {
                indexTables[(schema, lob.IndexName!)] = (lob.Table, true);
            }

            foreach (var segment in segments)
            {
                if (segment.Kind == "INDEX")
                {
                    if (indexTables.TryGetValue((segment.Owner, segment.Name), out var index) && sums.TryGetValue(index.Table, out var sum))
                    {
                        Add(sum, segment.Bytes, index.IsStorage);
                    }
                }
                else if (segment.Owner == schema && sums.TryGetValue(segment.Kind == "LOB" ? lobTables.GetValueOrDefault(segment.Name) ?? "" : segment.Name, out var sum))
                {
                    Add(sum, segment.Bytes, isStorage: true);
                }
            }
            return Result(schema, sums, isEstimate: false);
        }

        // From the last statistics, for a user who may not see another one's segments. They have no number for large values that are stored apart
        // from their rows, so those are missing. A table without statistics is counted and not listed: 0 would be wrong, except for one that takes no space.
        internal static TableSizes Estimate(string schema, IReadOnlyList<Table> tables, IReadOnlyList<Part> views, IReadOnlyList<Part> nested,
            IReadOnlyList<Index> indexes, IReadOnlyList<Tablespace> tablespaces)
        {
            var sums = Sums(tables, views, nested);
            var blockSizes = tablespaces.ToDictionary(space => space.Name, space => space.BlockSize, StringComparer.Ordinal);
            long BytesOf(long blocks, string? tablespace) => blocks * blockSizes.GetValueOrDefault(tablespace ?? "", UsualBlockSize);

            foreach (var table in tables)
            {
                if (!sums.TryGetValue(table.Name, out var sum))
                {
                    continue;
                }
                if (table.TakesSpace == 0)
                {
                    continue;
                }
                if (table.Blocks is { } blocks)
                {
                    Add(sum, BytesOf(blocks, table.Tablespace), isStorage: true);
                }
                else if (table.Listed == 1 && table.Rows is null)
                {
                    sum.IsUnknown = true;
                }
            }
            // A temporary table's index has statistics too, and is no more stored than the table.
            var withoutSpace = tables.Where(table => table.TakesSpace == 0).Select(table => table.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var index in indexes)
            {
                if (index.Blocks is { } blocks && !withoutSpace.Contains(index.Table) && sums.TryGetValue(index.Table, out var sum))
                {
                    Add(sum, BytesOf(blocks, index.Tablespace), index.IsStorage);
                }
            }
            return Result(schema, sums, isEstimate: true);
        }

        // Each name under which something of a listed table is stored, its own among them, with the table's sum.
        private static Dictionary<string, Sum> Sums(IReadOnlyList<Table> tables, IReadOnlyList<Part> views, IReadOnlyList<Part> nested)
        {
            var viewNames = views.GroupBy(view => view.Name, StringComparer.Ordinal).ToDictionary(view => view.Key, view => view.First().Table, StringComparer.Ordinal);
            var sums = tables.Where(table => table.Listed == 1)
                .ToDictionary(table => table.Name, table => new Sum { Name = viewNames.GetValueOrDefault(table.Name) ?? table.Name, Rows = table.Rows }, StringComparer.Ordinal);
            // A nested table can hold another one, so its parent may come later in the list.
            var parents = nested.Select(part => (part.Name, part.Table))
                .Concat(tables.Where(table => table.IotName is not null).Select(table => (table.Name, Table: table.IotName!)))
                .Where(part => !sums.ContainsKey(part.Name)).ToList();
            while (parents.RemoveAll(part => sums.TryGetValue(part.Table, out var sum) && sums.TryAdd(part.Name, sum)) > 0)
            {
            }
            return sums;
        }

        private static void Add(Sum sum, long bytes, bool isStorage)
        {
            if (isStorage)
            {
                sum.TableBytes += bytes;
            }
            else
            {
                sum.IndexBytes += bytes;
            }
        }

        private static TableSizes Result(string schema, Dictionary<string, Sum> sums, bool isEstimate)
        {
            var all = sums.Values.Distinct().ToList();
            return new TableSizes
            {
                Tables = all.Where(sum => !sum.IsUnknown)
                    .OrderByDescending(sum => sum.TableBytes + sum.IndexBytes).ThenBy(sum => sum.Name, StringComparer.Ordinal)
                    .Take(MaxTables)
                    .Select(sum => new TableSize
                    {
                        Schema = schema,
                        Name = sum.Name,
                        EstimatedRows = sum.Rows,
                        TableBytes = sum.TableBytes,
                        IndexBytes = sum.IndexBytes,
                        TotalBytes = sum.TableBytes + sum.IndexBytes
                    }).ToList(),
                LockedTables = 0,
                IsEstimate = isEstimate,
                UnknownTables = all.Count(sum => sum.IsUnknown)
            };
        }
    }
}

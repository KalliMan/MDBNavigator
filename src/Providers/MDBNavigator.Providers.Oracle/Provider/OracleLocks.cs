using MDBNavigator.Providers.Abstractions.Activity;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // Makes the list of locks from the rows of V$LOCK, the client sessions and the names of the locked tables.
    internal static class OracleLocks
    {
        // The app's limit, as the other servers'. Also the most values that an IN list of Oracle 19c takes.
        internal const int MaxLocks = 1000;

        // Held and Wanted are V$LOCK's numbers for a mode, 0 for none. Both are set for a lock that is held and waits to become a stronger one.
        internal sealed class Row
        {
            public int Pid { get; set; }
            public string Type { get; set; } = "";
            public long Id { get; set; }
            public int Held { get; set; }
            public int Wanted { get; set; }
            public long Count { get; set; }
        }

        internal sealed class Client
        {
            public int Pid { get; set; }
            public string? UserName { get; set; }
            public long? RowObject { get; set; }
            public int IsHere { get; set; }
            public string? Query { get; set; }
        }

        internal sealed class NamedObject
        {
            public long Id { get; set; }
            public string Owner { get; set; } = "";
            public string Name { get; set; } = "";
        }

        // ObjectId: of the locked table, or of the one whose row is waited for.
        internal sealed record Found(Client Client, string Type, int Mode, bool Granted, long? ObjectId, long Count);

        // One per session, kind, mode and table, with how many. Those waited for first, so the limit cuts others.
        internal static List<Found> Find(IEnumerable<Row> rows, IEnumerable<Client> clients)
        {
            var clientOf = clients.ToDictionary(client => client.Pid);
            return rows.Where(row => clientOf.ContainsKey(row.Pid))
                .SelectMany(row => new[] { (Row: row, Mode: row.Held, Granted: true), (Row: row, Mode: row.Wanted, Granted: false) })
                .Where(one => one.Mode > 0)
                .GroupBy(one => (one.Row.Pid, one.Row.Type, one.Mode, one.Granted, ObjectId: ObjectOf(one.Row, clientOf[one.Row.Pid], one.Granted)))
                .OrderBy(group => group.Key.Granted).ThenBy(group => group.Key.Pid).ThenBy(group => group.Key.Type, StringComparer.Ordinal)
                .ThenBy(group => group.Key.ObjectId).ThenBy(group => group.Key.Mode)
                .Take(MaxLocks)
                .Select(group => new Found(clientOf[group.Key.Pid], group.Key.Type, group.Key.Mode, group.Key.Granted, group.Key.ObjectId, group.Sum(one => one.Row.Count)))
                .ToList();
        }

        private static long? ObjectOf(Row row, Client client, bool granted) => row.Type switch
        {
            _ when client.IsHere == 0 => null,
            // A table's lock, and that of a change to its definition.
            "TM" or "OD" => row.Id,
            // A wait for a row is a wait for the transaction that holds it, and V$LOCK has no table for that.
            "TX" when !granted && client.RowObject > 0 => client.RowObject,
            _ => null
        };

        internal static List<ServerLock> Build(IReadOnlyList<Found> found, IReadOnlyList<NamedObject> objects)
        {
            var nameOf = objects.DistinctBy(one => one.Id).ToDictionary(one => one.Id);
            // A partition has a lock and a number of its own, and its table's name.
            return found.Select(one => (Lock: one, Name: one.ObjectId is { } id ? nameOf.GetValueOrDefault(id) : null))
                .GroupBy(one => (one.Lock.Client.Pid, one.Lock.Type, one.Lock.Mode, one.Lock.Granted, one.Name?.Owner, one.Name?.Name, Unnamed: one.Name is null ? one.Lock.ObjectId : null))
                .Select(group =>
                {
                    var (one, name) = group.First();
                    return new ServerLock
                    {
                        Pid = one.Client.Pid,
                        UserName = one.Client.UserName,
                        Database = name?.Owner,
                        LockType = LockTypeText(one.Type, group.Sum(same => same.Lock.Count)),
                        Mode = ModeText(one.Mode),
                        Granted = one.Granted,
                        Relation = name?.Name,
                        Query = OracleActivityReader.Text(one.Client.Query, null, 500)
                    };
                }).ToList();
        }

        // Oracle's codes, the usual ones with a word. TM (table) (3): so many locks of this kind.
        internal static string LockTypeText(string type, long locks)
        {
            var text = type switch
            {
                "TM" => "TM (table)",
                "TX" => "TX (transaction)",
                "UL" => "UL (user lock)",
                _ => type
            };
            return locks > 1 ? string.Create(CultureInfo.InvariantCulture, $"{text} ({locks})") : text;
        }

        // V$LOCK's numbers, in the words of LOCK TABLE.
        internal static string ModeText(int mode) => mode switch
        {
            1 => "null",
            2 => "row share",
            3 => "row exclusive",
            4 => "share",
            5 => "share row exclusive",
            6 => "exclusive",
            _ => mode.ToString(CultureInfo.InvariantCulture)
        };
    }
}

using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // In which order several tables of a copy are filled, so that a table that others refer to is filled before them; emptied they are
    // the other way round. And what speaks against emptying them (ReplaceRefusal). Pure.
    public sealed record TableCopyOrder(
        // Places in the request's list, the tables that others refer to first.
        IReadOnlyList<int> Places,
        // Tables that refer to each other, as the request spells them; each circle in the request's order.
        IReadOnlyList<IReadOnlyList<string>> Circles,
        // Keys of tables that aren't picked, to picked ones.
        IReadOnlyList<TableSetKey> FromOutside)
    {
        public static TableCopyOrder Of(string schema, IReadOnlyList<string> tables, TableSetKeys keys)
        {
            var comparer = keys.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var placeOf = new Dictionary<string, int>(comparer);
            for (var i = 0; i < tables.Count; i++)
            {
                // Two picked names that are one there: the first counts.
                placeOf.TryAdd(tables[i], i);
            }
            int? Picked(string keySchema, string table) => comparer.Equals(keySchema, schema) && placeOf.TryGetValue(table, out var place) ? place : null;

            // For each place, the places of the tables that it refers to. A key from a table to itself says nothing about the order.
            var refersTo = tables.Select(_ => new HashSet<int>()).ToArray();
            var fromOutside = new List<TableSetKey>();
            foreach (var key in keys.Keys)
            {
                if (Picked(key.ToSchema, key.ToTable) is not { } to)
                {
                    continue;
                }
                if (Picked(key.FromSchema, key.FromTable) is not { } from)
                {
                    fromOutside.Add(key);
                }
                else if (from != to)
                {
                    refersTo[from].Add(to);
                }
            }

            var order = new List<int>();
            var circles = new List<IReadOnlyList<string>>();
            var isPlaced = new bool[tables.Count];
            var waiting = Enumerable.Range(0, tables.Count).ToList();

            // All that can be reached from a table over the keys, without what is placed.
            HashSet<int> Reachable(int start)
            {
                var found = new HashSet<int>();
                var open = new Stack<int>([start]);
                while (open.Count > 0)
                {
                    foreach (var next in refersTo[open.Pop()].Where(next => !isPlaced[next]))
                    {
                        if (found.Add(next))
                        {
                            open.Push(next);
                        }
                    }
                }
                return found;
            }

            void Place(int place)
            {
                order.Add(place);
                isPlaced[place] = true;
                waiting.Remove(place);
            }

            while (waiting.Count > 0)
            {
                var ready = waiting.FindIndex(place => refersTo[place].All(to => isPlaced[to]));
                if (ready >= 0)
                {
                    Place(waiting[ready]);
                    continue;
                }

                // Every table waits for another one, so there is a circle. The first table that can be reached back from all that it leads
                // to is in one that waits for nothing outside itself.
                foreach (var place in waiting)
                {
                    var reached = Reachable(place);
                    if (!reached.All(next => Reachable(next).Contains(place)))
                    {
                        continue;
                    }
                    var circle = reached.Append(place).Distinct().Order().ToList();
                    circles.Add(circle.Select(i => tables[i]).ToList());
                    circle.ForEach(Place);
                    break;
                }
            }

            return new TableCopyOrder(order, circles, fromOutside);
        }
    }
}

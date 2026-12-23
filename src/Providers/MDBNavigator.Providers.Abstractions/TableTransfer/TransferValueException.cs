using System.Globalization;

namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // A value that the shared type can't say or that the target's column can't hold: the copy stops, and nothing is written.
    // Thrown by both halves. The message is for the user and the log: the column, the row's number and the problem. The value and the
    // primary key are the user's data and never go into the log, so only MessageWithValue has them.
    public sealed class TransferValueException : InvalidScriptException
    {
        // Characters of a value that are shown; the key's values too.
        public const int MaxShownChars = 100;

        // columns: as given to ReadRows, and row: its values, in the same order. In place of a value that has no shared form the row
        // has the source's own text. A key column that isn't among them, or is still null, leaves the row to its number. row: null
        // when it is gone (the server refused it later).
        // rowNumber: from 1, in the order the rows are read.
        // problem: a clause without the value ("it isn't a UUID"). Only with inner may it repeat what the server said, which can
        // have the value in it: such a message isn't logged (LoggedError).
        public TransferValueException(SharedTable table, IReadOnlyList<SharedColumn> columns, IReadOnlyList<string?>? row, long rowNumber,
            int column, string problem, Exception? inner = null)
            : base(Say(NumberedRow(rowNumber), columns[column].Name, problem), inner)
        {
            Column = columns[column].Name;
            Row = rowNumber;
            var value = row?[column];
            MessageWithValue = Say(KeyedRow(table, columns, row) ?? NumberedRow(rowNumber), Column, problem)
                + (value is null ? "" : $" The value is \"{Cut(value)}\".");
        }

        public string Column { get; }
        public long Row { get; }
        public string MessageWithValue { get; }

        private static string Say(string row, string column, string problem) => $"{row}, column {column}: {problem.TrimEnd('.')}.";

        private static string NumberedRow(long rowNumber) => "Row " + rowNumber.ToString(CultureInfo.InvariantCulture);

        // "The row with id = 42, line = 3", or null when the key can't name the row.
        private static string? KeyedRow(SharedTable table, IReadOnlyList<SharedColumn> columns, IReadOnlyList<string?>? row)
        {
            var key = table.Key;
            if (row is null || key.Count == 0)
            {
                return null;
            }

            var parts = new List<string>();
            foreach (var keyColumn in key)
            {
                var index = 0;
                while (index < columns.Count && !string.Equals(columns[index].Name, keyColumn.Name, StringComparison.Ordinal))
                {
                    index++;
                }
                if (index == columns.Count || row[index] is not { } value)
                {
                    return null;
                }
                parts.Add($"{keyColumn.Name} = {Cut(value)}");
            }
            return "The row with " + string.Join(", ", parts);
        }

        private static string Cut(string value)
        {
            if (value.Length <= MaxShownChars)
            {
                return value;
            }
            // Not between the two halves of a character.
            var length = char.IsHighSurrogate(value[MaxShownChars - 1]) ? MaxShownChars - 1 : MaxShownChars;
            return value[..length] + "…";
        }
    }
}

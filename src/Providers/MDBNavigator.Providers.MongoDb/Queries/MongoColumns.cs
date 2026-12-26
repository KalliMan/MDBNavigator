using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // Documents as the rows of a table: each top-level field is a column, in the order the fields first appear. The columns grow while the
    // documents are read, for no two documents need to have the same fields, and nobody knows them before the last one.
    // A row is as long as the list of columns was when it was made. A field that a document doesn't have is null in it.
    internal sealed class MongoColumns
    {
        // A collection that uses values as field names (one per customer, say) would have a column for every document. What comes after this
        // many goes into one last column, as one document, so nothing is left out without a word.
        internal const int MaxColumns = 1000;
        internal const string MoreFields = "(more fields)";

        // A longer name isn't one that anybody reads: it goes there too.
        internal const int MaxNameLength = 1000;

        // Bytes that aren't UTF-8 become U+FFFD. A server keeps such texts without a word, and one of them must not hide a whole collection.
        private static readonly BsonBinaryReaderSettings Lenient = new() { Encoding = new UTF8Encoding(false, throwOnInvalidBytes: false) };

        private sealed class Column(string name)
        {
            public string Name { get; } = name;
            // Null while all its values were null.
            public BsonType? Type { get; set; }
            public DbTypeCategory Category { get; set; }
            public bool IsMixed { get; set; }

            public ColumnInfo Info => new(Name, Type is null ? DbTypeCategory.Other : Category,
                IsMixed ? MongoFields.Mixed : MongoCellValue.TypeName(Type ?? BsonType.Null));
        }

        private readonly List<Column> _columns = [];
        private readonly Dictionary<string, int> _places = new(StringComparer.Ordinal);
        // Also at the start: a result without documents has a list too, an empty one.
        private bool _isChanged = true;

        // The whole list when anything about it is new since the last call, else null (QueryBatch.Columns).
        internal IReadOnlyList<ColumnInfo>? TakeChanged()
        {
            if (!_isChanged)
            {
                return null;
            }
            _isChanged = false;
            return [.. _columns.Select(column => column.Info)];
        }

        // Throws what the driver throws for bytes that aren't a document, and FormatException.
        internal (object?[] Row, long Bytes) Read(IByteBuffer document, long maxRowBytes)
        {
            using var stream = new ByteBufferStream(document, ownsBuffer: false);
            using var reader = new BsonBinaryReader(stream, Lenient);
            var row = new List<object?>(_columns.Count + 1);
            for (var i = 0; i < _columns.Count; i++)
            {
                row.Add(null);
            }
            long bytes = 0;
            StringBuilder? more = null;
            reader.ReadStartDocument();
            while (reader.ReadBsonType() is var type && type != BsonType.EndOfDocument)
            {
                var name = reader.ReadName();
                if (PlaceOf(name) is not { } place)
                {
                    more = more is null ? new StringBuilder("{") : more.Append(", ");
                    MongoJson.WriteText(name, more);
                    more.Append(": ");
                    MongoJson.Write(reader, type, more);
                    continue;
                }
                var cell = MongoCellValue.Read(reader, type, maxRowBytes - bytes);
                Set(row, place, cell.Value);
                Learn(_columns[place], cell.Type, cell.Category);
                bytes += cell.Bytes;
            }
            if (more is not null)
            {
                more.Append('}');
                var fits = more.Length <= MongoCellValue.SmallValueBytes || more.Length <= maxRowBytes - bytes;
                var text = fits ? more.ToString() : CutCellText.For(null, more.Length);
                // Not PlaceOf: a field of this name is another column.
                var place = _moreFields ??= Add(MoreFields);
                Set(row, place, text);
                Learn(_columns[place], BsonType.Document, DbTypeCategory.Json);
                bytes += text.Length;
            }
            return ([.. row], bytes);
        }

        private int? _moreFields;

        private int? PlaceOf(string name)
        {
            if (_places.TryGetValue(name, out var known))
            {
                return known;
            }
            if (_places.Count >= MaxColumns || name.Length > MaxNameLength)
            {
                return null;
            }
            var place = Add(name);
            _places.Add(name, place);
            return place;
        }

        private int Add(string name)
        {
            _columns.Add(new Column(name));
            _isChanged = true;
            return _columns.Count - 1;
        }

        // A field that is there twice: the last one counts, as in JavaScript.
        private static void Set(List<object?> row, int place, object? value)
        {
            while (row.Count <= place)
            {
                row.Add(null);
            }
            row[place] = value;
        }

        // An int and a double are "mixed" and still numbers, which the grid sorts as such. A number and a text have no category in common.
        private void Learn(Column column, BsonType type, DbTypeCategory? category)
        {
            if (category is not { } known)
            {
                return;
            }
            if (column.Type is null)
            {
                (column.Type, column.Category) = (type, known);
                _isChanged = true;
                return;
            }
            if (column.Type != type && !column.IsMixed)
            {
                column.IsMixed = true;
                _isChanged = true;
            }
            if (column.Category != known && column.Category != DbTypeCategory.Other)
            {
                column.Category = DbTypeCategory.Other;
                _isChanged = true;
            }
        }
    }
}

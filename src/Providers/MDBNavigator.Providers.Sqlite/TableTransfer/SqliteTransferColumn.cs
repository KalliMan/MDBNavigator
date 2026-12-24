using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;

namespace MDBNavigator.Providers.Sqlite
{
    // What a column of a SQLite table is for, by its declared type.
    internal enum SqliteTransferKind
    {
        // No type, or a word that says nothing.
        Anything,
        Number,
        Boolean,
        Text,
        Blob,
        // A date, a time, a UUID or JSON: SQLite has no type for it, and it is a text in there.
        Written
    }

    // A column on its way from another database type into a column of a SQLite table, new or existing. Pure.
    // SQLite takes any value in any column and turns some into others without a word, so what is stored is decided here, and bound with its type. The numbers follow
    // Edit Data's and the import's rules.
    internal sealed class SqliteTransferColumn
    {
        private readonly SharedTypeKind _from;
        // For a number: without a type SQLite would keep 5 as it is given, and it is given as a whole number where it is one.
        private readonly SqliteEditColumn _asNumber;

        internal SqliteTransferColumn(SharedColumn source, SqliteEditColumn target, bool isStrict)
        {
            Source = source;
            Target = target;
            _from = source.Type.Kind;
            TakesWholeOnly = isStrict && target.Affinity == SqliteAffinity.Integer;
            _asNumber = target.Affinity == SqliteAffinity.None ? target with { Affinity = SqliteAffinity.Integer } : target;
            Means = SqliteSourceColumn.TypeOf(target.DeclaredType, isStrict);
            // Whatever else the type's name says, SQLite keeps texts in such a column.
            Kind = target.Affinity == SqliteAffinity.Text ? SqliteTransferKind.Text : Means?.Kind switch
            {
                null => SqliteTransferKind.Anything,
                SharedTypeKind.Int64 or SharedTypeKind.Float64 or SharedTypeKind.Decimal => SqliteTransferKind.Number,
                SharedTypeKind.Boolean => SqliteTransferKind.Boolean,
                SharedTypeKind.Text => SqliteTransferKind.Text,
                SharedTypeKind.Binary => SqliteTransferKind.Blob,
                _ => SqliteTransferKind.Written
            };
        }

        internal SharedColumn Source { get; }
        internal SqliteEditColumn Target { get; }
        internal SqliteTransferKind Kind { get; }
        // The shared type that the target's declared type stands for. Null: none.
        internal SharedType? Means { get; }

        // In most keys SQLite would keep a NULL, in any number of rows, and in the row's number it is the next number.
        internal bool TakesNull => Target.IsNullable && Target.KeyPosition is null;

        // SQLite makes numbers of the texts in it.
        internal bool IsForNumbers => Target.Affinity is SqliteAffinity.Integer or SqliteAffinity.Real;

        // What is bound for the shared text, or a clause that says why the target can't have the value. Both null: NULL.
        internal (SqliteValue? Value, string? Problem) Read(string? text)
        {
            if (text is null)
            {
                return (null, TakesNull ? null : "the target's column takes no NULL");
            }
            return _from == SharedTypeKind.Binary ? (new(SqliteValueKind.Blob, Bytes: Convert.FromHexString(text)), null) : Kind switch
            {
                SqliteTransferKind.Text => Text(text),
                SqliteTransferKind.Number => ReadNumber(text),
                SqliteTransferKind.Boolean => ReadBoolean(text),
                SqliteTransferKind.Anything when _from == SharedTypeKind.Boolean || SqliteTransferSql.IsNumber(Source.Type) => ReadNumber(text),
                _ => IsForNumbers ? SqliteImportColumn.ReadUnclear(Target, text) : Text(text)
            };
        }

        // INT and INTEGER of a STRICT table: SQLite refuses every other number, where another table keeps it.
        internal bool TakesWholeOnly { get; }

        private static (SqliteValue?, string?) Text(string text) => (new(SqliteValueKind.Text, Text: text), null);

        private (SqliteValue?, string?) ReadBoolean(string text) => text switch
        {
            "true" or "1" => (new(SqliteValueKind.Integer, Integer: 1), null),
            "false" or "0" => (new(SqliteValueKind.Integer, Integer: 0), null),
            _ => (null, $"the target's column of the type {Target.TypeName} takes true or false, 1 or 0")
        };

        private (SqliteValue?, string?) ReadNumber(string text)
        {
            var (value, problem) = ReadAnyNumber(text);
            return TakesWholeOnly && value is { Kind: SqliteValueKind.Real } && !(value.Real == Math.Floor(value.Real) && Math.Abs(value.Real) < 9223372036854775808.0)
                ? (null, $"it isn't a whole number of 64 bits, and the target's column of the type {Target.TypeName} is in a STRICT table, which takes nothing else") : (value, problem);
        }

        private (SqliteValue?, string?) ReadAnyNumber(string text)
        {
            switch (_from)
            {
                case SharedTypeKind.Boolean:
                    return ReadBoolean(text);
                case SharedTypeKind.Float32 or SharedTypeKind.Float64:
                    var number = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                    // SQLite would store NULL. It keeps no minus in front of 0 in most columns, so in none here.
                    return double.IsNaN(number) ? (null, "it is NaN, and SQLite has no such number") : (new(SqliteValueKind.Real, Real: number == 0 ? 0 : number), null);
                case SharedTypeKind.Text:
                    return new[] { SharedType.Decimal(), SharedType.Float64 }.Any(type => SharedValue.Read(type, text).Text == text) && text is not ("NaN" or "Infinity" or "-Infinity")
                        ? SqliteEditValue.ReadAnyNumber(_asNumber, text) : (null, $"the text isn't written exactly as a number is, and the target's column has the type {Target.TypeName}");
                default:
                    return SqliteEditValue.ReadAnyNumber(_asNumber, text);
            }
        }
    }
}

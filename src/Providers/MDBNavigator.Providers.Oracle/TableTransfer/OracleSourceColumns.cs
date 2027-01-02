using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle
{
    // How a column's values arrive (OracleSourceColumn.Select) and become shared texts (OracleSourceValues).
    internal enum OracleSourceForm
    {
        // NUMBER and FLOAT.
        Number,
        BinaryFloat,
        BinaryDouble,
        Boolean,
        // The server's text for a date or a time, in the order of the shared forms, with a blank or a minus sign in front.
        Moment,
        // A text of the server's own for a value: an interval.
        Plain,
        // Texts that the app compares with the server's hash of them, when there is one.
        Text,
        // The same of a CHAR, which is filled up with blanks.
        FixedText,
        Long,
        // A CLOB, also one that the server makes of an XMLTYPE, a VECTOR or a JSON.
        LargeText,
        Bytes,
        LargeBytes
    }

    // A column, and how its values are asked for.
    internal sealed record OracleSourceColumn(SharedColumn Shared, OracleCopyColumn Source, OracleSourceForm Form, string Select);

    // Oracle's types as shared types, and what of a table is lost on the way. Pure, so it has unit tests.
    internal static partial class OracleSourceColumns
    {
        // What a NUMBER(*,s) holds for sure. It can have a digit or two more.
        private const int UsualPrecision = 38;

        internal const string MomentFormat = "'SYYYY-MM-DD HH24:MI:SS'";
        internal const string FractionFormat = "'SYYYY-MM-DD HH24:MI:SS.FF9'";
        internal const string ZonedFormat = "'SYYYY-MM-DD HH24:MI:SS.FF9TZH:TZM'";
        // In the format and not added behind it: to Oracle NULL || '+00:00' isn't NULL.
        internal const string UtcFormat = "'SYYYY-MM-DD HH24:MI:SS.FF9\"+00:00\"'";

        // Oracle stores what a client sends without a look at it, also in AL32UTF8.
        private const string BadBytes = "a text has bytes that are no character of its character set";
        private const string HalfACharacter = "a text has half of a character (a surrogate without its pair)";
        private const string BadDate = "a date is before the year 1, or a 29 February that only Oracle's calendar has (before 1582)";
        private const string BadMoment = "a moment is outside the years 1 to 9999, or its offset is more than 14 hours";

        // keyPosition: in the enabled primary key, from 1. Null: its values aren't copied (LeftOut).
        internal static OracleSourceColumn? Column(OracleCopyColumn column, int? keyPosition)
        {
            var name = column.Written;
            var remarks = new List<TransferRemark>();
            var digits = column.Edit.Scale ?? 0;
            if (Read(column, name, digits) is not var (type, form, select, stopsIf, isAsText))
            {
                return null;
            }
            switch (column.Form)
            {
                case OracleCopyForm.Text when column.Edit.IsFixedLength:
                    remarks.Add(Fact("The blanks that fill up a char are left out."));
                    break;
                case OracleCopyForm.Timestamp or OracleCopyForm.TimestampTz or OracleCopyForm.TimestampLtz when digits > SharedType.MaxFractionDigits:
                    remarks.Add(Loss($"{SharedType.MaxFractionDigits} digits of a second are copied; an eighth and a ninth are cut."));
                    break;
                case OracleCopyForm.Json:
                    remarks.Add(Loss("JSON of Oracle can hold dates, binary data and floating-point numbers, which are plain texts and numbers in the copy."));
                    break;
            }
            if (column.Form == OracleCopyForm.TimestampTz)
            {
                remarks.Add(Loss("A time zone that is stored as a region's name, such as Europe/Berlin, becomes its offset at that moment."));
            }
            if (IsXml(column))
            {
                remarks.Add(Loss("XML is copied as the server writes it: the blanks and line breaks between its elements can be others than it was stored with."));
            }
            if (column.IsInvisible)
            {
                remarks.Add(Fact("The column is invisible in the source: SELECT * doesn't show it."));
            }
            return new OracleSourceColumn(new SharedColumn
            {
                Name = column.Name,
                Type = type,
                SourceType = column.Edit.TypeText,
                IsNullable = column.IsNullable,
                KeyPosition = keyPosition,
                IsNumbered = IsNumbered(column, type, remarks),
                IsAsText = isAsText,
                StopsIf = stopsIf,
                Remarks = remarks
            }, column, form, select);
        }

        internal static LeftOutColumn LeftOut(OracleCopyColumn column, bool isInKey) => new(column.Name, column.Edit.TypeText, "the app can't read its type", isInKey);

        private static (SharedType Type, OracleSourceForm Form, string Select, string? StopsIf, bool IsAsText)? Read(OracleCopyColumn column, string name, int digits)
        {
            var kept = Math.Min(digits, SharedType.MaxFractionDigits);
            switch (column.Form)
            {
                case OracleCopyForm.Number:
                    return (NumberOf(column), OracleSourceForm.Number, name,
                        column.Edit is { IsFloat: false, Precision: null, Scale: not null } ? string.Create(CultureInfo.InvariantCulture, $"a number has more than {UsualPrecision} digits") : null, false);
                case OracleCopyForm.BinaryFloat:
                    return (SharedType.Float32, OracleSourceForm.BinaryFloat, name, null, false);
                case OracleCopyForm.BinaryDouble:
                    return (SharedType.Float64, OracleSourceForm.BinaryDouble, name, null, false);
                case OracleCopyForm.Boolean:
                    return (SharedType.Boolean, OracleSourceForm.Boolean, name, null, false);
                case OracleCopyForm.Date:
                    return (SharedType.DateTime(0), OracleSourceForm.Moment, $"TO_CHAR({name}, {MomentFormat})", BadDate, false);
                case OracleCopyForm.Timestamp:
                    return (SharedType.DateTime(kept), OracleSourceForm.Moment, $"TO_CHAR({name}, {FractionFormat})", BadDate, false);
                // By its own clock and the offset at that moment, as the server has them: the driver is an hour off in the hour that comes twice
                // (docs/plans/2.21k-copy-import.md).
                case OracleCopyForm.TimestampTz:
                    return (SharedType.Instant(kept), OracleSourceForm.Moment, $"TO_CHAR({name}, {ZonedFormat})", BadMoment, false);
                case OracleCopyForm.TimestampLtz:
                    return (SharedType.Instant(kept), OracleSourceForm.Moment, $"TO_CHAR(SYS_EXTRACT_UTC({name}), {UtcFormat})", BadMoment, false);
                // +01-06, +05 04:03:02.500000: a sign, at least two digits of the years or days, and the rest.
                case OracleCopyForm.YearInterval:
                    return (SharedType.Text(Math.Max(column.Edit.Precision ?? 2, 2) + 4), OracleSourceForm.Plain, $"TO_CHAR({name})", null, true);
                case OracleCopyForm.DayInterval:
                    return (SharedType.Text(Math.Max(column.Edit.Precision ?? 2, 2) + 10 + (digits > 0 ? digits + 1 : 0)), OracleSourceForm.Plain, $"TO_CHAR({name})", null, true);
                case OracleCopyForm.Text:
                    // A character of Unicode has one byte at least.
                    return (SharedType.Text(column.CharLength), column.Edit.IsFixedLength ? OracleSourceForm.FixedText : OracleSourceForm.Text, name,
                        column.Edit.IsNational ? HalfACharacter : BadBytes, false);
                case OracleCopyForm.LargeText:
                    return (SharedType.Text(), OracleSourceForm.LargeText, name, null, false);
                case OracleCopyForm.Long:
                    return (SharedType.Text(), OracleSourceForm.Long, name, null, false);
                case OracleCopyForm.Json:
                    return (SharedType.Json, OracleSourceForm.LargeText, OracleEditValue.JsonText(column.Edit), null, false);
                case OracleCopyForm.Raw:
                    return (SharedType.Binary(OracleTransferSql.RawLength(column)), OracleSourceForm.Bytes, name, null, false);
                case OracleCopyForm.LongRaw:
                    return (SharedType.Binary(), OracleSourceForm.Bytes, name, null, false);
                case OracleCopyForm.LargeBinary:
                    return (SharedType.Binary(), OracleSourceForm.LargeBytes, name, null, false);
            }
            return column.DataType switch
            {
                // NO INDENT: 23 puts no line breaks of its own into it then. 21 does all the same.
                _ when IsXml(column) => (SharedType.Text(), OracleSourceForm.LargeText, $"XMLSERIALIZE(CONTENT {name} AS CLOB NO INDENT)", null, true),
                "ROWID" when !column.HasTypeOwner => (SharedType.Text(18), OracleSourceForm.Plain, $"ROWIDTOCHAR({name})", null, true),
                // By the driver: in SQL a long one is cut at 4,000 characters without an error.
                "UROWID" when !column.HasTypeOwner => (SharedType.Text(), OracleSourceForm.Plain, name, null, true),
                // With every digit: a FLOAT32 as the double nearest to it.
                "VECTOR" when !column.HasTypeOwner => (SharedType.Text(), OracleSourceForm.LargeText, $"VECTOR_SERIALIZE({name} RETURNING CLOB)", null, true),
                _ => null
            };
        }

        // Its owner is PUBLIC or SYS, by the server's version.
        private static bool IsXml(OracleCopyColumn column) => column is { DataType: "XMLTYPE", HasTypeOwner: true, Edit.TypeText: "XMLTYPE" };

        private static SharedType NumberOf(OracleCopyColumn column)
        {
            if (column.Edit.IsFloat || column.Edit is { Precision: null, Scale: null })
            {
                return SharedType.Decimal();
            }
            var precision = column.Edit.Precision ?? UsualPrecision;
            var scale = column.Edit.Scale ?? 0;
            // NUMBER(5,-2) has whole hundreds of up to seven digits.
            if (scale <= 0)
            {
                return (precision - scale) switch
                {
                    <= 4 => SharedType.Int16,
                    <= 9 => SharedType.Int32,
                    <= 18 => SharedType.Int64,
                    var digits => SharedType.Decimal(digits, 0)
                };
            }
            // NUMBER(2,5) has zeros behind the point first: 0.00099.
            return SharedType.Decimal(Math.Max(precision, scale), scale);
        }

        // By an identity or the next number of a sequence. A trigger that does it isn't recognised.
        private static bool IsNumbered(OracleCopyColumn column, SharedType type, List<TransferRemark> remarks)
        {
            var isIdentity = column.Identity is not null;
            if (!isIdentity && !(column.Definition is { } value && NextValue().IsMatch(value)))
            {
                return false;
            }
            if (type is not { Kind: SharedTypeKind.Int16 or SharedTypeKind.Int32 or SharedTypeKind.Int64 } and not { Kind: SharedTypeKind.Decimal, Scale: 0 })
            {
                remarks.Add(Loss($"The source numbers this column, which isn't copied for {column.Edit.TypeText}: it can hold other numbers than whole ones."));
                return false;
            }
            if (!isIdentity)
            {
                remarks.Add(Loss("The source numbers this column with a sequence. Its steps and limits aren't copied."));
            }
            else if (OracleTableCopySql.StepOf(column) is { } step && step != "1")
            {
                remarks.Add(Loss($"The source numbers this column in steps of {step}, which isn't copied."));
            }
            return true;
        }

        // About the whole table. canRead: false when the server refuses the user's SELECT.
        internal static IEnumerable<TransferRemark> TableRemarks(OracleCopyTable table, bool canRead, bool hasPolicy)
        {
            if (table.Info.Temporary == "Y")
            {
                yield return new TransferRemark(TransferRemarkWeight.Blocks, "This is a temporary table: each session sees only its own rows in it, so there is nothing to copy.");
            }
            else if (!canRead)
            {
                yield return new TransferRemark(TransferRemarkWeight.Blocks, "You aren't allowed to read this table.");
            }
            if (table.Info.External == "YES")
            {
                yield return Loss("The rows are in a file outside the database. Rows that are changed there during the copy may be missing, doubled or half old.");
            }
            if (hasPolicy)
            {
                yield return Loss("The table has a security policy, which can hide rows or values. Only what you are allowed to see is copied.");
            }
        }

        private static TransferRemark Fact(string text) => new(TransferRemarkWeight.Fact, text);

        private static TransferRemark Loss(string text) => new(TransferRemarkWeight.Loss, text);

        // Exactly the next number of a sequence. Oracle keeps a default as it was typed, mostly with the names in quotes.
        [GeneratedRegex(@"^(?:(?:""[^""]+""|[\w$#]+)\s*\.\s*){1,2}""?NEXTVAL""?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        internal static partial Regex NextValue();
    }
}

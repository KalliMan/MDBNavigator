using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle
{
    // One column of a copy. MaxScale: the target keeps only so many decimal places, so a value with more isn't copied. RefusesNull: the target would take its
    // default for a NULL.
    internal sealed record OracleCopyWrite(OracleCopyColumn Source, OracleWrite Target, int? MaxScale = null, bool RefusesNull = false);

    // Identity: the target's, when its next number has to move behind the rows.
    internal sealed record OracleCopyPlan(IReadOnlyList<OracleCopyWrite> Writes, IReadOnlyList<string> Skipped, IReadOnlyList<string> Notes, OracleIdentity? Identity = null,
        Func<string, string>? CreateTable = null);

    // A column that the server numbers. Place: among the plan's writes. Step: from one number to the next. Last: the one after which there are no more; null when
    // that isn't known. IsScaled: the server puts a number of its own before each (only a source's matters, see WrittenIdentity).
    internal sealed record OracleIdentity(string Written, string Generation, int Place, OracleDecimal Step, OracleDecimal? Last, bool IsScaled = false)
    {
        internal bool CountsDown => Step < 0;

        internal bool IsPastEnd(OracleDecimal number) => Last is { } end && (CountsDown ? number < end : number > end);
    }

    // What a copy makes, reads and writes, worked out from the two catalogs. Pure, so it has unit tests.
    // A value arrives as it was, or the copy is refused or fails (docs/plans/2.21k-copy-import.md).
    internal static partial class OracleTableCopySql
    {
        // A row of more bytes than this isn't copied: the driver holds a whole row in memory, several times over while it is sent, and two copies can run at once.
        internal const long MaxRowBytes = 32L * 1024 * 1024;

        // What a VARCHAR2 and an NVARCHAR2 hold on a server that doesn't have MAX_STRING_SIZE = EXTENDED.
        internal const int UsualTextBytes = 4000;

        // A name that no JSON has (Select).
        private const string NoSuchKey = "mdbnavigator 5b0e7c62-3f0d-4c0a-9f3e-6a1d2c9b8e47";

        // ---- A new table ----

        internal static OracleCopyPlan Create(OracleCopyTable source, string targetSchema, OracleSession target, OracleServerInfo targetServer)
        {
            if (ReadProblem(source) is { } unreadable)
            {
                throw Refused(unreadable);
            }
            // Elsewhere the sequence of a default is missing, or belongs to someone else.
            var isSameSchema = source.Session.IsSameDatabase(target) && source.Schema == targetSchema;
            var isSameSet = source.Session.Charset == target.Charset && target.Charset.Length > 0;
            var (lines, writes, noSequence) = (new List<string>(), new List<OracleCopyWrite>(), new List<string>());
            OracleCopyColumn? identity = null;

            foreach (var column in source.Columns)
            {
                if (TypeProblem(column, targetServer) is { } problem)
                {
                    throw Refused(problem);
                }
                var isNational = IsNational(column, isSameSet, target);
                // Without a type the server works out the one of a virtual column: with wider columns below it the old one can be too short.
                var line = new StringBuilder(column.Written);
                if (!column.IsVirtual || isSameSet || column.Edit.Kind != OracleEditKind.Text)
                {
                    line.Append(' ').Append(TypeText(column, isSameSet, isNational));
                }
                if (column.Collation is { } collation)
                {
                    line.Append(" COLLATE ").Append(collation);
                }
                if (column.IsInvisible)
                {
                    line.Append(" INVISIBLE");
                }
                if (column.IsVirtual)
                {
                    line.Append(CultureInfo.InvariantCulture, $" GENERATED ALWAYS AS ({Closed(column.Definition)}) VIRTUAL");
                }
                else if (column.Identity is not null)
                {
                    identity = column;
                    // Not ALWAYS before the rows are there: such a column takes no value.
                    line.Append(CultureInfo.InvariantCulture, $" GENERATED {Generation(column, isFilled: false)} AS IDENTITY{IdentityText(column.IdentityOptions)}");
                }
                else if (column.Definition is { } value)
                {
                    if (!isSameSchema && Sequence().IsMatch(Texts().Replace(value, "")))
                    {
                        noSequence.Add(column.Written);
                    }
                    else
                    {
                        line.Append(column.IsDefaultOnNull ? " DEFAULT ON NULL " : " DEFAULT ").Append(Closed(value));
                    }
                }
                if (!column.IsNullable && column.Identity is null)
                {
                    line.Append(" NOT NULL");
                }
                lines.Add(line.ToString());
                if (!column.IsVirtual)
                {
                    writes.Add(new OracleCopyWrite(column, Write(column.Form!.Value, column.Name, isNational, target)));
                }
            }
            if (source.Key.Count > 0)
            {
                lines.Add($"PRIMARY KEY ({string.Join(", ", source.Key.Select(OracleIdentifier.Write))})");
            }

            var notes = new List<string>();
            if (NotMade(source) is { Length: > 0 } notMade)
            {
                notes.Add($"The new table doesn't have these of the source's: {notMade}.");
            }
            AddNote(notes, noSequence, "The defaults of these columns come from a sequence, which isn't copied, so they have none in the new table: {0}.");
            AddNote(notes, source.Extras.Where(extra => extra.Kind == "E").Select(extra => OracleIdentifier.Write(extra.Name)).ToList(), "Columns that are encrypted in the source, and not in the new table: {0}.");

            writes = InOrder(writes);
            var text = string.Join(",\n  ", lines);
            return new OracleCopyPlan(writes, [], notes, identity is null ? null : Identity(identity, Generation(identity, isFilled: true), writes.FindIndex(write => write.Source == identity)),
                name => $"CREATE TABLE {OracleIdentifier.Write(targetSchema)}.{OracleIdentifier.Write(name)} (\n  {text}\n)");
        }

        // Oracle keeps a comment that ends a definition, and one that begins with -- goes to the end of its line: what follows it would be part of it, such as the
        // column's NOT NULL (tried: it was left out without an error).
        private static string? Closed(string? definition) => definition?.Contains("--", StringComparison.Ordinal) == true ? definition + "\n" : definition;

        // What doesn't fit into the server's own set goes into the national one, which has every character.
        private static bool IsNational(OracleCopyColumn column, bool isSameSet, OracleSession target)
            => column.Edit.IsNational || (!isSameSet && !target.IsUnicode && column.Edit.Kind is OracleEditKind.Text or OracleEditKind.LargeText);

        // In another character set a text can need more bytes, so its length counts characters there.
        private static string TypeText(OracleCopyColumn column, bool isSameSet, bool isNational)
        {
            if (isSameSet || column.Edit.IsNational || column.Edit.Kind is not (OracleEditKind.Text or OracleEditKind.LargeText))
            {
                return column.Edit.TypeText;
            }
            if (column.Edit.Kind == OracleEditKind.LargeText)
            {
                return isNational ? "NCLOB" : column.DataType;
            }
            // Two bytes for a character of the national set.
            var most = column.Edit.IsFixedLength ? 1000 : column.CharLength > UsualTextBytes ? 16383 : UsualTextBytes / 2;
            return isNational ? string.Create(CultureInfo.InvariantCulture, $"N{column.DataType}({Math.Min(column.CharLength, most)})")
                : string.Create(CultureInfo.InvariantCulture, $"{column.DataType}({column.CharLength} CHAR)");
        }

        // Columns that a server with VARCHAR2 up to 4,000 bytes would refuse, for the explanation of its error, which names none.
        internal static IReadOnlyList<string> LongTexts(OracleCopyTable source)
            => source.Columns.Where(column => column.Edit.Kind == OracleEditKind.Text && column.CharLength * (column.Edit.IsNational ? 2 : 1) > UsualTextBytes
                || column.Form == OracleCopyForm.Raw && column.Edit.TypeText is var type && int.Parse(type[4..^1], CultureInfo.InvariantCulture) > 2000).Select(column => column.Written).ToList();

        // What a server says of a default or a virtual column that needs something it doesn't have: a column, a table, a function or a sequence of that name, and the
        // errors about virtual columns (60535: another schema's function, on 23). Their words don't always name the column.
        internal static bool IsAboutAnExpression(int errorNumber) => errorNumber is 904 or 942 or 2289 or 4044 or 6553 or 30553 or 60535 or (>= 54000 and < 54060);

        internal static IReadOnlyList<string> WithExpressions(OracleCopyTable source)
            => source.Columns.Where(column => column.Definition is not null && column.Identity is null).Select(column => column.Written).ToList();

        private static string? ReadProblem(OracleCopyTable source)
            => source.Info.Temporary == "Y" ? $"{source.Name} is a temporary table: each session sees only its own rows in it, so there is nothing to copy." : null;

        private static string? TypeProblem(OracleCopyColumn column, OracleServerInfo target)
            => column.Form is null && !column.IsVirtual ? $"The column {column.Written} has the type {column.Edit.TypeText}, which the app can't copy yet."
                : column.Form == OracleCopyForm.Boolean && target.Major < 23 || column.Form == OracleCopyForm.Json && target.Major < 21
                    ? $"The column {column.Written} has the type {column.DataType}, which {target.ProductName} doesn't have."
                : null;

        private static string NotMade(OracleCopyTable source)
        {
            var parts = new List<string>();
            foreach (var (kind, what) in new[] { ("P", "disabled primary key"), ("U", "unique constraints"), ("R", "foreign keys"), ("C", "check constraints"), ("I", "indexes"), ("T", "triggers") })
            {
                var names = source.Extras.Where(extra => extra.Kind == kind).Select(extra => OracleIdentifier.Write(extra.Name)).ToList();
                if (names.Count > 0)
                {
                    parts.Add($"{what} {string.Join(", ", names)}");
                }
            }
            if (source.Extras.Any(extra => extra.Kind == "M"))
            {
                parts.Add("comments");
            }
            if (source.Info.Partitioned == "YES")
            {
                parts.Add("partitions");
            }
            return string.Join("; ", parts);
        }

        // ---- The next number of an identity column ----

        private static string Generation(OracleCopyColumn column, bool isFilled)
            => isFilled && column.Identity == "ALWAYS" ? "ALWAYS" : column.IsDefaultOnNull ? "BY DEFAULT ON NULL" : "BY DEFAULT";

        private static Dictionary<string, string> Options(string? options)
            => (options ?? "").Split(',', StringSplitOptions.TrimEntries).Select(option => option.Split(':', 2, StringSplitOptions.TrimEntries)).Where(option => option.Length == 2)
                .ToDictionary(option => option[0], option => option[1], StringComparer.Ordinal);

        // The catalog's list as the words of a CREATE TABLE. What it has besides these (SCALE, KEEP, ...) is for sequences of a cluster.
        internal static string IdentityText(string? options)
        {
            var values = Options(options);
            var words = new List<string>();
            foreach (var (name, word) in new[] { ("START WITH", "START WITH"), ("INCREMENT BY", "INCREMENT BY"), ("MIN_VALUE", "MINVALUE"), ("MAX_VALUE", "MAXVALUE"), ("CACHE_SIZE", "CACHE") })
            {
                if (values.TryGetValue(name, out var value) && WholeNumber().IsMatch(value))
                {
                    words.Add(word == "CACHE" && value is "0" or "1" ? "NOCACHE" : $"{word} {value}");
                }
            }
            if (values.GetValueOrDefault("CYCLE_FLAG") == "Y")
            {
                words.Add("CYCLE");
            }
            if (values.GetValueOrDefault("ORDER_FLAG") == "Y")
            {
                words.Add("ORDER");
            }
            return words.Count == 0 ? "" : $" ({string.Join(" ", words)})";
        }

        // Of the new table: what the source says of it, and the number after the furthest one that was copied. Without rows, or when there is no number after it, the
        // column begins where the source's did. This is a statement that saves what is open, and so is the next one.
        internal static string IdentityAfter(string table, OracleIdentity identity, OracleDecimal? furthest)
            => $"ALTER TABLE {table} MODIFY ({identity.Written} GENERATED {identity.Generation} AS IDENTITY{(Next(identity, furthest) is { } next ? $" (START WITH {next})" : "")})";

        internal static OracleDecimal? Next(OracleIdentity identity, OracleDecimal? furthest)
        {
            if (furthest is not { } last)
            {
                return null;
            }
            var next = (identity.CountsDown ? OracleDecimal.Ceiling(last) : OracleDecimal.Floor(last)) + identity.Step;
            return identity.IsPastEnd(next) ? null : next;
        }

        // Of an existing table, whose other rows can have higher numbers. next: where the numbers go on; null: Oracle looks for the highest one in the table itself.
        internal static string IdentityBehind(string table, OracleIdentity identity, OracleDecimal? next = null)
            => $"ALTER TABLE {table} MODIFY ({identity.Written} GENERATED {identity.Generation} AS IDENTITY (START WITH {next?.ToString() ?? "LIMIT VALUE"}))";

        private static OracleIdentity Identity(OracleCopyColumn column, string generation, int place)
        {
            var options = Options(column.IdentityOptions);
            OracleDecimal? Number(string name) => options.TryGetValue(name, out var value) && WholeNumber().IsMatch(value) ? OracleDecimal.Parse(value) : null;
            var step = Number("INCREMENT BY") ?? 1;
            return new(column.Written, generation, place, step, Number(step < 0 ? "MIN_VALUE" : "MAX_VALUE"), IsScaled(column));
        }

        // SCALE: the server puts a number of its own before each one, for the instance and the session. Such a sequence can't be told where to go on: it would put that
        // before the new numbers a second time, and every later insert would fail (tried).
        private static bool IsScaled(OracleCopyColumn column) => Options(column.IdentityOptions).GetValueOrDefault("SCALE_FLAG") == "Y";

        // Its numbers come from a sequence of its own, or are put together by the server (IsScaled): then a copy leaves the next one where it is.
        internal static bool CantMoveItsNumber(OracleCopyColumn column) => column.Identity is not null ? IsScaled(column) : column.Definition is { } value && Sequence().IsMatch(Texts().Replace(value, ""));

        // "10", or null when the catalog doesn't say.
        internal static string? StepOf(OracleCopyColumn identity) => Options(identity.IdentityOptions).GetValueOrDefault("INCREMENT BY");

        // Of an existing table, when its identity column is written and its next number can be moved.
        internal static OracleIdentity? WrittenIdentity(OracleCopyTable target, IReadOnlyList<string> written)
            => target.Columns.FirstOrDefault(column => column.Identity is not null && !IsScaled(column) && written.Contains(column.Written)) is { } column
                ? Identity(column, Generation(column, isFilled: true), written.ToList().IndexOf(column.Written)) : null;

        // ---- An existing table ----

        internal static OracleCopyPlan Append(OracleCopyTable source, OracleCopyTable target)
        {
            if (ReadProblem(source) is { } unreadable)
            {
                throw Refused(unreadable);
            }
            if (source.IsSameTable(target))
            {
                throw Refused("A table can't be copied into itself.");
            }
            if (target.WriteProblem is { } problem)
            {
                throw Refused($"{target.Name} {problem}, so no rows can be added to it.");
            }

            var (writes, skipped, misfits, numbered) = (new List<OracleCopyWrite>(), new List<string>(), new List<string>(), new List<string>());
            foreach (var column in source.Columns)
            {
                var match = Match(column.Name, source, target);
                if (match is null || match.IsVirtual)
                {
                    skipped.Add(column.Name);
                }
                else if (match.Identity == "ALWAYS")
                {
                    // Not among the skipped ones, which the UI says the target doesn't have.
                    numbered.Add(match.Written);
                    // The rows of another table would belong to other rows then, without an error.
                    if (target.Referenced.Contains(match.Name))
                    {
                        throw Refused($"{target.Name} numbers {match.Written} itself (GENERATED ALWAYS), so the new rows would have other numbers than in the source, and foreign keys point to them. "
                            + "Change the column to GENERATED BY DEFAULT first.");
                    }
                }
                else if (column.Form is not { } form || !Fits(column, match))
                {
                    misfits.Add($"{column.Written} {column.Edit.TypeText} into {match.Edit.TypeText}");
                }
                else
                {
                    writes.Add(new OracleCopyWrite(column, WriteInto(form, match, target.Session), MaxScale: LosesDecimals(column, match) ? match.Edit.Scale : null,
                        RefusesNull: match.IsDefaultOnNull && (column.IsNullable || column.IsVirtual)));
                }
            }
            if (misfits.Count > 0)
            {
                throw Refused($"Some values could change on the way: {string.Join(", ", misfits)}. Change the target's columns, or copy into a new table.");
            }
            if (writes.Count == 0)
            {
                throw Refused("The two tables have no column names in common, so there is nothing to copy.");
            }

            var notes = new List<string>();
            AddNote(notes, numbered, "The target numbers {0} itself (GENERATED ALWAYS), so the new rows have other numbers there than in the source.");
            AddNote(notes, writes.Select(write => write.Target.Written).Where(written => target.Columns.Any(column => column.Written == written && column.Identity is not null && IsScaled(column))).ToList(),
                "The next number of {0} wasn't moved: the server puts one of its own before each (SCALE). It can be one that a copied row has.");
            if (target.Triggers.Count > 0)
            {
                notes.Add($"The target's triggers ({string.Join(", ", target.Triggers.Select(trigger => OracleIdentifier.Write(trigger.Name)))}) ran for the new rows, and may have changed them or other tables.");
            }
            writes = InOrder(writes);
            return new OracleCopyPlan(writes, skipped, notes, WrittenIdentity(target, writes.Select(write => write.Target.Written).ToList()));
        }

        // Oracle's names have a case: first the same name, then one that differs only in its case, when there is just one and nothing else goes there.
        private static OracleCopyColumn? Match(string name, OracleCopyTable source, OracleCopyTable target)
        {
            if (target.Columns.FirstOrDefault(column => column.Name == name) is { } same)
            {
                return same;
            }
            bool IsLike(OracleCopyColumn column) => column.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
            return source.Columns.Count(IsLike) == 1 && target.Columns.Where(IsLike).ToList() is [var only] ? only : null;
        }

        // Whether every value of the source column is the same value in the target column, or an error of the server or of the copy itself (MaxScale). Only what
        // gives no error has to be known here; but whatever isn't listed is refused.
        internal static bool Fits(OracleCopyColumn source, OracleCopyColumn target) => (source.Form, target.Form) switch
        {
            // A FLOAT keeps binary digits.
            (OracleCopyForm.Number, OracleCopyForm.Number) => !target.Edit.IsFloat || (source.Edit.IsFloat && target.Edit.Precision >= source.Edit.Precision),
            (OracleCopyForm.BinaryFloat, OracleCopyForm.BinaryFloat or OracleCopyForm.BinaryDouble) or (OracleCopyForm.BinaryDouble, OracleCopyForm.BinaryDouble) => true,
            (OracleCopyForm.Boolean, OracleCopyForm.Boolean) or (OracleCopyForm.Json, OracleCopyForm.Json) or (OracleCopyForm.YearInterval, OracleCopyForm.YearInterval) => true,
            (OracleCopyForm.Date, OracleCopyForm.Date or OracleCopyForm.Timestamp) => true,
            // Not between those with and without a time zone: one is a moment, the other a wall clock's time.
            (OracleCopyForm.Timestamp, OracleCopyForm.Timestamp) or (OracleCopyForm.TimestampTz, OracleCopyForm.TimestampTz) or (OracleCopyForm.TimestampLtz, OracleCopyForm.TimestampLtz)
                or (OracleCopyForm.DayInterval, OracleCopyForm.DayInterval) => target.Edit.Scale >= source.Edit.Scale,
            // A CHAR fills its values up with blanks; a CHAR's own have them already.
            (OracleCopyForm.Text, OracleCopyForm.Text) => !target.Edit.IsFixedLength || source.Edit.IsFixedLength,
            // Not the other way: an empty CLOB would become NULL.
            (OracleCopyForm.Text or OracleCopyForm.LargeText or OracleCopyForm.Long, OracleCopyForm.LargeText) or (OracleCopyForm.Text or OracleCopyForm.Long, OracleCopyForm.Long) => true,
            (OracleCopyForm.Raw, OracleCopyForm.Raw) => true,
            (OracleCopyForm.Raw or OracleCopyForm.LargeBinary or OracleCopyForm.LongRaw, OracleCopyForm.LargeBinary) or (OracleCopyForm.LongRaw, OracleCopyForm.LongRaw) => true,
            _ => false
        };

        // NUMBER into NUMBER(10,2): most tables have nothing that would be rounded, so each value is looked at.
        private static bool LosesDecimals(OracleCopyColumn source, OracleCopyColumn target)
            => target.Form == OracleCopyForm.Number && !target.Edit.IsFloat && target.Edit.Scale is { } scale && !(source.Edit.Scale <= scale && !source.Edit.IsFloat);

        // ---- The values ----

        private static List<OracleCopyWrite> InOrder(List<OracleCopyWrite> writes) => OracleWrite.InOrder(writes.Select(write => write.Target).ToList()).Select(i => writes[i]).ToList();

        private static OracleWrite WriteInto(OracleCopyForm source, OracleCopyColumn target, OracleSession session)
        {
            // The value as it is read, and the column as it is: a VARCHAR2 into a CLOB, a BINARY_FLOAT into a BINARY_DOUBLE.
            var write = Write(target.Form!.Value, target.Name, target.Edit.IsNational, session);
            return source switch
            {
                OracleCopyForm.Date => write with { Type = OracleDbType.Date },
                OracleCopyForm.BinaryFloat => write with { Type = OracleDbType.BinaryFloat },
                _ => write
            };
        }

        internal static OracleWrite Write(OracleCopyForm form, string column, bool isNational, OracleSession target)
        {
            var written = OracleIdentifier.Write(column);
            var inServerSet = !isNational && !target.IsUnicode;
            return form switch
            {
                OracleCopyForm.Number => new(column, written, OracleDbType.Decimal),
                OracleCopyForm.BinaryFloat => new(column, written, OracleDbType.BinaryFloat),
                OracleCopyForm.BinaryDouble => new(column, written, OracleDbType.BinaryDouble),
                OracleCopyForm.Boolean => new(column, written, OracleDbType.Boolean),
                OracleCopyForm.Date => new(column, written, OracleDbType.Date),
                OracleCopyForm.Timestamp => new(column, written, OracleDbType.TimeStamp),
                OracleCopyForm.TimestampTz => new(column, written, OracleDbType.TimeStamp, OracleWrite.Zoned),
                OracleCopyForm.TimestampLtz => new(column, written, OracleDbType.TimeStampLTZ),
                OracleCopyForm.DayInterval => new(column, written, OracleDbType.IntervalDS),
                OracleCopyForm.YearInterval => new(column, written, OracleDbType.IntervalYM),
                OracleCopyForm.Text => new(column, written, isNational ? OracleDbType.NVarchar2 : OracleDbType.Varchar2, InServerSet: inServerSet),
                OracleCopyForm.Raw => new(column, written, OracleDbType.Raw),
                // As a LONG and not as a CLOB, for which the driver makes a temporary one in the server for every value (tried: ten times as long).
                OracleCopyForm.LargeText => new(column, written, isNational ? OracleDbType.NVarchar2 : OracleDbType.Long, IsLarge: true, EmptyValue: "EMPTY_CLOB()", InServerSet: inServerSet),
                OracleCopyForm.Long => new(column, written, OracleDbType.Long, IsLarge: true, InServerSet: inServerSet),
                OracleCopyForm.LargeBinary => new(column, written, OracleDbType.LongRaw, IsLarge: true, EmptyValue: "EMPTY_BLOB()"),
                OracleCopyForm.LongRaw => new(column, written, OracleDbType.LongRaw, IsLarge: true),
                OracleCopyForm.Json => new(column, written, OracleDbType.LongRaw, IsLarge: true, IsJson: true),
                _ => throw new ArgumentOutOfRangeException(nameof(form), form, "Unknown form.")
            };
        }

        // The rows of the source. Most columns as they are. A time zone as the moment in UTC and the zone's name: the driver gives the hour that comes twice in autumn
        // an hour later (tried on 21), and can't read some moments at all. JSON in Oracle's own binary form, because its text shows a date or a BINARY_DOUBLE as a
        // plain text or number; JSON_TRANSFORM, which removes what isn't there, is the one function that gives this form on 21 and 23.
        // After them a hash of the bytes of each text that the app can check (IsHashed).
        internal static string Select(OracleCopyPlan plan, OracleCopyTable source)
            => $"SELECT {string.Join(", ", plan.Writes.Select(write => write.Source.Form switch
            {
                OracleCopyForm.TimestampTz => $"SYS_EXTRACT_UTC({write.Source.Written}), TO_CHAR({write.Source.Written}, 'TZR')",
                OracleCopyForm.Json => $"JSON_TRANSFORM({write.Source.Written}, REMOVE '$.\"{NoSuchKey}\"' RETURNING BLOB FORMAT OSON)",
                _ => write.Source.Written
            }))}{string.Concat(plan.Writes.Where(write => IsHashed(write.Source, source.Session)).Select(write => $", STANDARD_HASH({write.Source.Written}, 'SHA256')"))} FROM {source.WithSchema}";

        // A text can have bytes that are no characters of the server's set, from a client that was set up wrongly. The driver makes U+FFFD of them, or nothing, without
        // an error. So the server hashes what it stores, and the app what it was given. Lengths aren't enough: a changed text can be as long as the stored one (tried).
        // In a set without Unicode the app can't make the server's bytes, so only a national text is hashed there. Such a set can't hold a U+FFFD, so every one is a
        // fault (IsAsStored); bytes that are dropped without one aren't noticed there.
        internal static bool IsHashed(OracleCopyColumn column, OracleSession source)
            => column.Form == OracleCopyForm.Text && (column.Edit.IsNational || source.IsUnicode);

        // hash: the server's; null when it gave none, as 23 does for a text that is hidden from the user. text: null for a NULL, whose hash is that of no bytes.
        internal static bool IsAsStored(string? text, byte[]? hash, bool isNational, OracleSession source)
        {
            text ??= "";
            bool IsOf(byte[] bytes) => hash is not null && SHA256.HashData(bytes).AsSpan().SequenceEqual(hash);

            // The national set is one of the two, and a text that was read wrongly has neither one's bytes.
            return isNational ? IsOf(Encoding.BigEndianUnicode.GetBytes(text)) || IsOf(InThreeBytes(text))
                // UTF8 keeps each half of a surrogate pair by itself.
                : source.Charset == "UTF8" ? IsOf(InThreeBytes(text))
                : source.IsUnicode ? IsOf(Encoding.UTF8.GetBytes(text))
                : !text.Contains(Replacement);
        }

        // Oracle's UTF8 (CESU-8): every UTF-16 unit as a character of its own.
        private static byte[] InThreeBytes(string text)
        {
            var bytes = new List<byte>(text.Length);
            foreach (var unit in text)
            {
                if (unit < 0x80)
                {
                    bytes.Add((byte)unit);
                }
                else if (unit < 0x800)
                {
                    bytes.AddRange([(byte)(0xC0 | (unit >> 6)), (byte)(0x80 | (unit & 0x3F))]);
                }
                else
                {
                    bytes.AddRange([(byte)(0xE0 | (unit >> 12)), (byte)(0x80 | ((unit >> 6) & 0x3F)), (byte)(0x80 | (unit & 0x3F))]);
                }
            }
            return bytes.ToArray();
        }

        private const char Replacement = (char)0xFFFD;

        // ---- Helpers ----

        private static InvalidScriptException Refused(string message) => new(message);

        internal static void AddNote(List<string> notes, IReadOnlyCollection<string> names, string text)
        {
            if (names.Count > 0)
            {
                notes.Add(text.Replace("{0}", string.Join(", ", names)));
            }
        }

        // A text of an expression.
        [GeneratedRegex("'(?:[^']|'')*'", RegexOptions.CultureInvariant)]
        private static partial Regex Texts();

        [GeneratedRegex(@"\.\s*""?(NEXTVAL|CURRVAL)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex Sequence();

        [GeneratedRegex(@"^-?[0-9]+\z", RegexOptions.CultureInvariant)]
        private static partial Regex WholeNumber();
    }
}

using Dapper;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Npgsql;

namespace MDBNavigator.Providers.PostgreSQL
{
    // What a copy from another database type has to know about how a column of PostgreSQL takes a text.
    internal enum PostgresTransferKind
    {
        Integer, Numeric, Real, Double, Boolean,
        // text, varchar(n), char(n), name, and types that are read as text is (citext).
        Text, Enum, Binary, Date, Time, Timestamp, TimestampTz, Uuid, Json, Jsonb, Xml,
        // Its input function decides what a text means.
        Other,
        // No text is safe in it.
        Never
    }

    // A column of an existing table, as PostgresTransferTarget's query gives it, or of a table to be made.
    internal sealed class PostgresTransferTargetColumn
    {
        // Built-in types by oid, as in PostgresTransferColumns.
        private const long Bool = 16, Bytea = 17, Char = 18, NameType = 19, Int8 = 20, Int2 = 21, Int4 = 23, TextType = 25, JsonType = 114, XmlType = 142, Float4 = 700, Float8 = 701,
            Money = 790, MoneyArray = 791, CharArray = 1002, Bpchar = 1042, Varchar = 1043, DateType = 1082, TimeType = 1083, TimestampType = 1114, TimestampTzType = 1184,
            NumericType = 1700, UuidType = 2950, JsonbType = 3802;

        public string Name { get; set; } = string.Empty;
        // format_type of the column's own type.
        public string DataType { get; set; } = string.Empty;
        // The type under all domains: its oid, its modifier (-1: none), pg_type.typtype, and whether its input function is text's.
        public long TypeId { get; set; }
        public int TypeModifier { get; set; } = -1;
        public string TypeKind { get; set; } = "b";
        public bool IsReadAsText { get; set; }
        // The column's own NOT NULL, or that of one of its domains.
        public bool IsNotNull { get; set; }
        public bool IsGenerated { get; set; }
        // A default of its own or of its domain, or an identity.
        public bool HasDefault { get; set; }
        // The sequence that numbers the column: an identity's, or the one whose next number is the default. Null: none.
        // CanMoveSequence: whether it counts up, and the user may read the column's highest number and the sequence, and set its next.
        public long? Sequence { get; set; }
        // Its schema and name, quoted.
        public string? SequenceName { get; set; }
        public bool CanMoveSequence { get; set; }
        // Of a table to be made: an identity. Its sequence is known only when the table is there.
        public bool IsNewIdentity { get; set; }

        internal PostgresTransferKind Kind => TypeId switch
        {
            Int2 or Int4 or Int8 => PostgresTransferKind.Integer,
            NumericType => PostgresTransferKind.Numeric,
            Float4 => PostgresTransferKind.Real,
            Float8 => PostgresTransferKind.Double,
            Bool => PostgresTransferKind.Boolean,
            TextType or Varchar or Bpchar or NameType => PostgresTransferKind.Text,
            Bytea => PostgresTransferKind.Binary,
            DateType => PostgresTransferKind.Date,
            TimeType => PostgresTransferKind.Time,
            TimestampType => PostgresTransferKind.Timestamp,
            TimestampTzType => PostgresTransferKind.TimestampTz,
            UuidType => PostgresTransferKind.Uuid,
            JsonType => PostgresTransferKind.Json,
            JsonbType => PostgresTransferKind.Jsonb,
            XmlType => PostgresTransferKind.Xml,
            // money reads 1234.5 as 12345 where the database's lc_monetary has a point between the thousands, and "char" keeps the
            // first letter of any text.
            Money or MoneyArray or Char or CharArray => PostgresTransferKind.Never,
            _ => TypeKind == "e" ? PostgresTransferKind.Enum : IsReadAsText ? PostgresTransferKind.Text : PostgresTransferKind.Other
        };

        // Whether the copy moves the sequence past the copied numbers. Only for whole numbers.
        internal bool MovesSequence => Sequence is not null && CanMoveSequence && Kind == PostgresTransferKind.Integer;

        internal int Bits => TypeId == Int2 ? 16 : TypeId == Int4 ? 32 : 64;

        // Of a numeric with limits; both null without. Since PostgreSQL 15 the scale can be negative or more than the precision
        // (PostgresTransferColumns.Decimal).
        internal int? Precision => TypeModifier < 0 ? null : ((TypeModifier - 4) >> 16) & 0xFFFF;
        internal int? Scale => TypeModifier < 0 ? null : (((TypeModifier - 4) & 0x7FF) ^ 1024) - 1024;

        internal bool HasOddScale => Scale < 0 || Scale > Precision;

        // The digits of a second that a time type keeps.
        internal int FractionDigits => TypeModifier < 0 ? 6 : TypeModifier;

        // The most characters of varchar(n) and char(n); null: no limit. A type's modifier has the 4 bytes of the value's header in it.
        internal int? MaxCharacters => TypeId is Varchar or Bpchar && TypeModifier >= 0 ? TypeModifier - 4 : null;

        // name cuts a longer text without a word.
        internal bool IsName => TypeId == NameType;

        internal bool IsFilledWithBlanks => TypeId == Bpchar && TypeModifier >= 0;

        // For tests and for a new table: a column of a built-in type.
        internal static PostgresTransferTargetColumn Of(string name, string dataType, long typeId, int modifier, bool isNotNull) => new()
        {
            Name = name, DataType = dataType, TypeId = typeId, TypeModifier = modifier, IsNotNull = isNotNull
        };
    }

    // An existing table that rows are added to.
    // CanLock: LOCK TABLE needs a right for the whole table; a COPY is content with one for its columns.
    internal sealed record PostgresTransferTarget(string Schema, string Name, bool HasTriggers, bool HasRules, bool HasRowSecurity, bool CanLock,
        IReadOnlyList<PostgresTransferTargetColumn> Columns)
    {
        // hastriggers: for new rows (4), and enabled; a partitioned table's partitions can have their own.
        // row_security_active: whether policies apply to this user. The owner and superusers are exempt, unless the table says FORCE.
        private const string TableSql = @"
select c.oid::int8 as id,
       exists (select 1 from pg_catalog.pg_trigger g
               where g.tgrelid in (select c.oid union all select p.relid from pg_catalog.pg_partition_tree(c.oid) p where c.relkind = 'p')
                 and not g.tgisinternal and g.tgenabled in ('O', 'A') and g.tgtype & 4 <> 0) as hastriggers,
       exists (select 1 from pg_catalog.pg_rewrite r where r.ev_class = c.oid and r.ev_type = '3' and r.ev_enabled in ('O', 'A')) as hasrules,
       pg_catalog.row_security_active(c.oid) as hasrowsecurity,
       pg_catalog.has_table_privilege(c.oid, 'INSERT') as canlock
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p');";

        // base: each column's type, then, while that is a domain, the type under it, as in PostgresTransferReader. A domain can have a
        // default too. isreadastext: citextin is textin under another name; 12 is the language internal.
        // sequence: an identity's sequence depends on the column; a default depends on the sequence it uses, and only a default that
        // is exactly the next number is numbering. No backslash in the pattern: with standard_conforming_strings off it would be lost.
        // numbered: a partition's identity is that of the whole table, and only there the sequence depends on it. countsup: past the
        // copied numbers there is only one way to move, so a sequence that counts down stays where it is.
        private const string ColumnsSql = @"
with recursive base as (
    select a.attnum, a.atttypid as typid, a.atttypmod as typmod, a.attnotnull as notnull, a.atthasdef or a.attidentity <> '' as hasdefault
    from pg_catalog.pg_attribute a
    where a.attrelid = @id::oid and a.attnum > 0 and not a.attisdropped
    union all
    select b.attnum, t.typbasetype, t.typtypmod, b.notnull or t.typnotnull, b.hasdefault or t.typdefault is not null
    from base b
    join pg_catalog.pg_type t on t.oid = b.typid and t.typtype = 'd'
)
select a.attname as name,
       pg_catalog.format_type(a.atttypid, a.atttypmod) as datatype,
       b.typid::int8 as typeid, b.typmod as typemodifier, t.typtype::text as typekind,
       exists (select 1 from pg_catalog.pg_proc f where f.oid = t.typinput and f.prolang = 12 and f.prosrc = 'textin') as isreadastext,
       b.notnull as isnotnull, a.attgenerated <> '' as isgenerated, b.hasdefault,
       s.seqrelid::int8 as sequence, s.name as sequencename,
       coalesce(s.countsup and pg_catalog.has_schema_privilege(s.relnamespace, 'USAGE') and pg_catalog.has_sequence_privilege(s.seqrelid, 'UPDATE') and pg_catalog.has_sequence_privilege(s.seqrelid, 'SELECT')
                and pg_catalog.has_column_privilege(a.attrelid, a.attnum, 'SELECT'), false) as canmovesequence
from base b
join pg_catalog.pg_type t on t.oid = b.typid and t.typtype <> 'd'
join pg_catalog.pg_attribute a on a.attrelid = @id::oid and a.attnum = b.attnum
left join pg_catalog.pg_attrdef d on d.adrelid = a.attrelid and d.adnum = a.attnum and a.attgenerated = ''
     and pg_catalog.pg_get_expr(d.adbin, d.adrelid) ~ '^nextval[(]''([^'']|'''')+''::regclass[)]$'
left join pg_catalog.pg_attribute numbered on a.attidentity <> '' and numbered.attrelid = coalesce(pg_catalog.pg_partition_root(a.attrelid), a.attrelid) and numbered.attname = a.attname
left join lateral (
    select q.seqrelid, q.seqincrement > 0 as countsup, c.relnamespace, pg_catalog.format('%I.%I', n.nspname, c.relname) as name
    from pg_catalog.pg_depend p
    join pg_catalog.pg_sequence q on q.seqrelid = case when a.attidentity <> '' then p.objid else p.refobjid end
    join pg_catalog.pg_class c on c.oid = q.seqrelid
    join pg_catalog.pg_namespace n on n.oid = c.relnamespace
    where p.refclassid = 'pg_catalog.pg_class'::regclass
      and case when a.attidentity <> ''
               then p.classid = 'pg_catalog.pg_class'::regclass and p.refobjid = numbered.attrelid and p.refobjsubid = numbered.attnum and p.deptype = 'i'
               else p.classid = 'pg_catalog.pg_attrdef'::regclass and p.objid = d.oid end
    limit 1) s on true
order by a.attnum;";

        // Null: there is no ordinary or partitioned table of that name.
        internal static async Task<PostgresTransferTarget?> ReadAsync(NpgsqlConnection connection, string schema, string table, NpgsqlTransaction? transaction, CancellationToken ct)
        {
            if (await connection.QueryFirstOrDefaultAsync<TableRow>(PostgresCommands.Command(TableSql, new { schema, table }, ct, transaction)) is not { } row)
            {
                return null;
            }
            var columns = await connection.QueryAsync<PostgresTransferTargetColumn>(PostgresCommands.Command(ColumnsSql, new { id = row.Id }, ct, transaction));
            return new PostgresTransferTarget(schema, table, row.HasTriggers, row.HasRules, row.HasRowSecurity, row.CanLock, columns.AsList());
        }

        private sealed class TableRow
        {
            public long Id { get; set; }
            public bool HasTriggers { get; set; }
            public bool HasRules { get; set; }
            public bool HasRowSecurity { get; set; }
            public bool CanLock { get; set; }
        }
    }

    // What the database says about a table that a copy wants to make.
    internal sealed record PostgresNewTable(bool HasSchema, bool IsTaken)
    {
        // Any kind of relation blocks the name, and any type: a table has a type of its name. Not the array types, which PostgreSQL
        // names itself and renames when they are in the way.
        private const string Sql = @"
select exists (select 1 from pg_catalog.pg_namespace where nspname = @schema) as hasschema,
       exists (select 1 from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace where n.nspname = @schema and c.relname = @table)
       or exists (select 1 from pg_catalog.pg_type t join pg_catalog.pg_namespace n on n.oid = t.typnamespace
                  where n.nspname = @schema and t.typname = @table and t.typcategory <> 'A') as istaken;";

        internal static async Task<PostgresNewTable> ReadAsync(NpgsqlConnection connection, string schema, string table, CancellationToken ct)
        {
            var (hasSchema, isTaken) = await connection.QuerySingleAsync<(bool, bool)>(PostgresCommands.Command(Sql, new { schema, table }, ct));
            return new PostgresNewTable(hasSchema, isTaken);
        }
    }

    // How the database stores texts, which decides what a text column takes.
    internal sealed record PostgresEncoding(string Name)
    {
        internal static readonly PostgresEncoding Utf8 = new("UTF8");

        // Texts are kept as the bytes that come, and varchar(n) counts bytes.
        internal bool IsNone => Name == "SQL_ASCII";

        // The server turns every text into its encoding, and refuses a character that isn't there.
        internal bool Converts => Name != "UTF8" && !IsNone;

        // The only characters of all encodings that PostgreSQL takes and gives back as another one, or can't give back (tried with
        // every character of the first and the third plane).
        internal bool Changes(char character) => Name switch
        {
            "EUC_JP" => character == (char)0xA6,
            "EUC_JIS_2004" => character is >= (char)0x80 and <= (char)0x9F,
            _ => false
        };

        internal static bool IsText(string name) => !name.Contains((char)0) && SharedValue.Read(SharedType.Text(), name).Text is not null;

        internal static async Task<PostgresEncoding> ReadAsync(NpgsqlConnection connection, CancellationToken ct)
            => new((await connection.ExecuteScalarAsync<string>(PostgresCommands.Command("select pg_catalog.current_setting('server_encoding')", ct: ct)))!);

        // Those of the names that this database can't write. A name with U+0000 or half of a character can't even be sent. Not in a
        // transaction: the server's refusal would end it.
        internal async Task<HashSet<string>> UnwritableAsync(NpgsqlConnection connection, IEnumerable<string> names, CancellationToken ct)
        {
            var unwritable = new HashSet<string>(names.Where(name => !IsText(name)), StringComparer.Ordinal);
            foreach (var name in Converts ? names.Where(name => name.Any(c => c > 0x7F) && IsText(name)) : [])
            {
                try
                {
                    await connection.ExecuteScalarAsync<string>(PostgresCommands.Command("select @name::text", new { name }, ct));
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UntranslatableCharacter)
                {
                    unwritable.Add(name);
                }
            }
            return unwritable;
        }
    }
}

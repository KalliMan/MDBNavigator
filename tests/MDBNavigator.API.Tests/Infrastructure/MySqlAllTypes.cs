namespace MDBNavigator.API.Tests.Infrastructure
{
    // A table with every type of MySQL or MariaDB, for the copies to another database type: the ordinary, the smallest and the largest
    // value, and a row of NULLs. With the type that a new table gets on each target.
    internal static class MySqlAllTypes
    {
        private static readonly (string Name, string Type, string SqlServer, string Postgres, string[] Values)[] BothTypes =
        [
            ("yes", "tinyint(1)", "smallint", "smallint", ["1", "-128", "127"]),
            ("i4u", "int unsigned", "bigint", "bigint", ["7", "0", "4294967295"]),
            ("i8", "bigint", "bigint", "bigint", ["0", "-9223372036854775808", "9223372036854775807"]),
            ("i8u", "bigint unsigned", "decimal(20,0)", "numeric(20,0)", ["7", "0", "18446744073709551615"]),
            ("d10", "decimal(10,2)", "decimal(10,2)", "numeric(10,2)", ["0.1", "-99999999.99", "99999999.99"]),
            ("f4", "float", "real", "real", ["0.1", "-3.4028234e38", "3.4028234e38"]),
            ("f8", "double", "float", "double precision", ["0.1e0 + 0.2e0", "-1.7976931348623157e308", "1.7976931348623157e308"]),
            ("b8", "bit(8)", "smallint", "smallint", ["5", "0", "255"]),
            ("y", "year", "smallint", "smallint", ["2026", "0", "2155"]),
            ("da", "date", "date", "date", ["'2024-02-29'", "'0001-01-01'", "'9999-12-31'"]),
            ("dt", "datetime(6)", "datetime2(6)", "timestamp(6) without time zone", ["'2026-12-23 13:45:07.120'", "'0001-01-01'", "'9999-12-31 23:59:59.999999'"]),
            ("ts", "timestamp(3) NULL", "datetimeoffset(3)", "timestamp(3) with time zone", ["'2026-12-23 13:45:07.125'", "'1970-01-01 00:00:01'", "'2038-01-19 03:14:07.999'"]),
            ("ti", "time(6)", "time(6)", "time(6) without time zone", ["'13:45:07.5'", "'00:00'", "'23:59:59.999999'"]),
            ("c4", "char(4)", "nvarchar(4)", "character varying(4)", ["'ab'", "''", "'😀😀'"]),
            ("v5", "varchar(5)", "nvarchar(5)", "character varying(5)", ["'a  '", "''", "'漢漢漢漢漢'"]),
            ("sj", "varchar(9) CHARACTER SET sjis", "nvarchar(9)", "character varying(9)", ["'漢字'", "''", "'?ｱ'"]),
            ("te", "text", "nvarchar(max)", "text", ["'tab\\there\\nline 😀'", "''", "REPEAT('ü', 5000)"]),
            ("bi", "binary(3)", "varbinary(3)", "bytea", ["X'01'", "X'000000'", "X'FFFFFF'"]),
            ("bl", "blob", "varbinary(max)", "bytea", ["X'00FF0A'", "''", "REPEAT(X'AB', 9000)"]),
            ("en", "enum('small','é')", "nvarchar(5)", "character varying(5)", ["'small'", "'small'", "'é'"]),
            ("se", "set('a','b')", "nvarchar(3)", "character varying(3)", ["'a'", "''", "'a,b'"]),
            ("js", "json", "nvarchar(max)", "jsonb", ["""'{"a": [1.5, null]}'""", "'null'", "'[]'"]),
            ("po", "point", "nvarchar(max)", "text", ["ST_GeomFromText('POINT(1.5 -2)')", "ST_GeomFromText('POINT(0 0)')", "ST_GeomFromText('POINT(1e300 1)')"])
        ];

        private static readonly (string Name, string Type, string SqlServer, string Postgres, string[] Values)[] MariaDbTypes =
        [
            ("uu", "uuid", "uniqueidentifier", "uuid", ["'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "'00000000-0000-0000-0000-000000000000'", "'ffffffff-ffff-ffff-ffff-ffffffffffff'"]),
            ("i6", "inet6", "nvarchar(39)", "character varying(39)", ["'2001:db8::1'", "'::'", "'ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff'"]),
            ("ve", "vector(2)", "nvarchar(max)", "text", ["VEC_FromText('[1.5,0.1]')", "VEC_FromText('[0,0]')", "VEC_FromText('[1e18,-1e18]')"])
        ];

        public static IReadOnlyList<(string Name, string Type, string SqlServer, string Postgres, string[] Values)> Of(bool isMariaDb)
            => isMariaDb ? [.. BothTypes, .. MariaDbTypes] : BothTypes;

        // The table all_types with a key first and a generated column last.
        public static string CreateSql(bool isMariaDb)
        {
            var types = Of(isMariaDb);
            return $"""
                CREATE TABLE all_types (id int unsigned NOT NULL PRIMARY KEY AUTO_INCREMENT, {string.Join(", ", types.Select(type => $"{type.Name} {type.Type}"))}, twice int AS (yes * 2) VIRTUAL);
                {string.Concat(Enumerable.Range(0, 3).Select(row => $"INSERT INTO all_types ({string.Join(", ", types.Select(type => type.Name))}) VALUES ({string.Join(", ", types.Select(type => type.Values[row]))});\n"))}
                INSERT INTO all_types (id) VALUES (4); ANALYZE TABLE all_types;
                """;
        }
    }
}

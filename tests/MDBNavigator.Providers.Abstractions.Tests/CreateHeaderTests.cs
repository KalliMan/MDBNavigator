using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Abstractions.Tests
{
    public class CreateHeaderTests
    {
        private static readonly CreateHeaderSyntax PostgreSql = new("\"", HashComments: false, NestedComments: true, ConditionalComments: false);
        private static readonly CreateHeaderSyntax MySql = new("`\"", HashComments: true, NestedComments: false, ConditionalComments: true);
        private static readonly CreateHeaderSyntax Sqlite = new("\"`[", HashComments: false, NestedComments: false, ConditionalComments: false);

        private static CreateHeaderSyntax Of(string name) => name switch { "pg" => PostgreSql, "mysql" => MySql, _ => Sqlite };

        [Theory]
        [InlineData("pg", "CREATE VIEW v AS SELECT 1", ObjectKind.View, "v")]
        [InlineData("pg", "create or replace function public.f(a int) returns int", ObjectKind.Function, "public.f")]
        [InlineData("pg", "Create Or Replace Procedure \"a\".\"b\"(x int)", ObjectKind.Procedure, "\"a\".\"b\"")]
        [InlineData("pg", "CREATE VIEW db.\"my schema\".\"v.1 \"\"x\"\"\" AS SELECT 1", ObjectKind.View, "db.\"my schema\".\"v.1 \"\"x\"\"\"")]
        [InlineData("pg", "-- a\nCREATE /* b /* nested */ c */ OR -- d\n REPLACE /**/ VIEW /* e */ v AS SELECT 1", ObjectKind.View, "v")]
        [InlineData("pg", "CREATE VIEW if AS SELECT 1", ObjectKind.View, "if")]
        [InlineData("mysql", "# a\nCREATE PROCEDURE `p``x`(IN a int)", ObjectKind.Procedure, "`p``x`")]
        [InlineData("mysql", "-- a\nCREATE FUNCTION \"f\" () RETURNS int", ObjectKind.Function, "\"f\"")]
        [InlineData("mysql", "CREATE /* note */ VIEW `d` . `v` AS SELECT 1", ObjectKind.View, "`d` . `v`")]
        [InlineData("sqlite", "CREATE VIEW [my view] AS SELECT 1", ObjectKind.View, "[my view]")]
        [InlineData("sqlite", "CREATE VIEW main.`v` AS SELECT 1", ObjectKind.View, "main.`v`")]
        public void Reads_the_header_of_one_create(string syntax, string text, ObjectKind kind, string name)
        {
            var header = CreateHeader.Read(text, Of(syntax));

            Assert.NotNull(header);
            Assert.Equal(kind, header.Kind);
            Assert.StartsWith("create", text[header.VerbStart..], StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(name, text[..header.NameEnd]);
        }

        [Theory]
        [InlineData("pg", "")]
        [InlineData("pg", "SELECT 1")]
        [InlineData("pg", "CREATE TABLE t (a int)")]
        [InlineData("pg", "CREATE TRIGGER t")]
        [InlineData("pg", "CREATE VIEW IF NOT EXISTS v AS SELECT 1")]
        [InlineData("pg", "CREATE TEMP VIEW v AS SELECT 1")]
        [InlineData("pg", "CREATE MATERIALIZED VIEW v AS SELECT 1")]
        [InlineData("pg", "CREATE RECURSIVE VIEW v AS SELECT 1")]
        [InlineData("pg", "CREATE OR ALTER VIEW v AS SELECT 1")]
        [InlineData("pg", "ALTER VIEW v AS SELECT 1")]
        [InlineData("pg", "CREATE VIEW")]
        [InlineData("pg", "CREATE VIEW \"cut")]
        [InlineData("pg", "CREATE VIEW a.")]
        [InlineData("pg", "CREATE VIEW a.b.c.d AS SELECT 1")]
        [InlineData("pg", "CREATE VIEW \"\" AS SELECT 1")]
        [InlineData("pg", "/* cut CREATE VIEW v")]
        [InlineData("mysql", "CREATE DEFINER=`a`@`b` PROCEDURE p()")]
        [InlineData("mysql", "CREATE ALGORITHM=UNDEFINED VIEW v AS SELECT 1")]
        [InlineData("mysql", "CREATE SQL SECURITY INVOKER VIEW v AS SELECT 1")]
        [InlineData("mysql", "/*!50001 CREATE VIEW v AS SELECT 1 */")]
        [InlineData("mysql", "CREATE /*!50001 DEFINER=x */ VIEW v AS SELECT 1")]
        [InlineData("mysql", "CREATE /*M!100100 OR REPLACE */ VIEW v AS SELECT 1")]
        [InlineData("mysql", "--not a comment\nCREATE VIEW v AS SELECT 1")]
        [InlineData("sqlite", "CREATE VIEW [cut AS SELECT 1")]
        public void Anything_else_is_not_read(string syntax, string text) => Assert.Null(CreateHeader.Read(text, Of(syntax)));

        [Fact]
        public void The_new_name_takes_the_place_of_the_old_one_and_or_replace_is_gone()
        {
            const string text = "-- keep\ncreate or replace view old.v AS SELECT 'old.v'  \n";

            var named = CreateHeader.Read(text, PostgreSql)!.Named(text, "\"public\".\"new\"");

            Assert.Equal("-- keep\nCREATE VIEW \"public\".\"new\" AS SELECT 'old.v'", named);
        }
    }
}

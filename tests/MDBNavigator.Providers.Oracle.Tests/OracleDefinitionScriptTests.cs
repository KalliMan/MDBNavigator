namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleDefinitionScriptTests
    {
        [Theory]
        [InlineData("DROP TABLE T", "DROP TABLE T;\n")]
        [InlineData("  CREATE TABLE T (X NUMBER)  \n", "CREATE TABLE T (X NUMBER);\n")]
        [InlineData("COMMENT ON TABLE T IS 'a; -- b'", "COMMENT ON TABLE T IS 'a; -- b';\n")]
        // PL/SQL has semicolons of its own.
        [InlineData("CREATE OR REPLACE procedure p is begin null; end;", "CREATE OR REPLACE procedure p is begin null; end;\n/\n")]
        [InlineData("CREATE OR REPLACE procedure p is begin null; end; -- c\n\n", "CREATE OR REPLACE procedure p is begin null; end; -- c\n/\n")]
        [InlineData("CREATE VIEW v AS\nwith function f return number is begin return 1; end; select f from dual",
            "CREATE VIEW v AS\nwith function f return number is begin return 1; end; select f from dual\n/\n")]
        // A comment would swallow the semicolon.
        [InlineData("CREATE VIEW v AS\nselect 1 x from dual -- tail", "CREATE VIEW v AS\nselect 1 x from dual -- tail\n/\n")]
        [InlineData("CREATE VIEW v AS\nselect '-- no tail' x from dual", "CREATE VIEW v AS\nselect '-- no tail' x from dual;\n")]
        public void A_statement_ends_so_that_the_editor_finds_it(string statement, string expected)
            => Assert.Equal(expected, OracleDefinitionScript.Build([statement]));

        [Fact]
        public void The_comments_come_first_each_on_its_own_line()
            => Assert.Equal("-- one\n-- two  DROP TABLE T;\nCREATE TABLE T (X NUMBER);\nCREATE INDEX I ON T (X);\n",
                OracleDefinitionScript.Build(["CREATE TABLE T (X NUMBER)", "CREATE INDEX I ON T (X)"], "one", "two\r\nDROP TABLE T;"));

        [Fact]
        public void A_script_of_one_line_has_no_line_break_at_its_end() => Assert.Equal("DROP TABLE T;", OracleDefinitionScript.One("DROP TABLE T"));

        // Inside a comment, a text or a name it is no end.
        [Theory]
        [InlineData("CREATE OR REPLACE procedure p is begin null; /*\n/\n*/ end;")]
        [InlineData("CREATE OR REPLACE procedure p is x varchar2(9) := 'a\n/\nb'; begin null; end;")]
        public void A_slash_inside_a_comment_or_a_text_does_not_matter(string statement)
            => Assert.Equal($"{statement}\n/\n", OracleDefinitionScript.Build([statement]));

        // A run would send two halves.
        [Theory]
        [InlineData("CREATE OR REPLACE function f return number is begin return 4\n/\n2; end;", "CREATE OR REPLACE function f return number is begin return 4\n-- /\n-- 2; end;\n-- /")]
        [InlineData("CREATE VIEW v AS\nselect 4\n / \n2 x from dual", "CREATE VIEW v AS\n-- select 4\n--  / \n-- 2 x from dual\n-- /")]
        public void A_text_that_the_app_reads_otherwise_becomes_a_comment(string statement, string expected)
            => Assert.Equal($"-- {OracleDefinitionScript.ReadOtherwise}\n-- {expected}\n", OracleDefinitionScript.Build([statement]));

        // A line break that only some programs see must not end the comment.
        [Fact]
        public void No_line_of_such_a_comment_is_left_outside_it()
        {
            var script = OracleDefinitionScript.Build(["CREATE OR REPLACE function f return number is begin return 4\n/\n2; /* a\rb\u2028c\u0085d */ end;"]);

            Assert.All(script.TrimEnd('\n').Split('\n'), line => Assert.StartsWith("-- ", line));
            Assert.DoesNotContain(script, c => c is '\r' or '\u2028' or '\u0085');
        }

        [Theory]
        [InlineData("CREATE TABLE \"PA\".\"T\" (\"X\" NUMBER)", "CREATE TABLE \"T\" (\"X\" NUMBER)")]
        [InlineData("REFERENCES \"PA\".\"T\" (\"ID\"), REFERENCES \"PB\".\"T\" (\"ID\")", "REFERENCES \"T\" (\"ID\"), REFERENCES \"PB\".\"T\" (\"ID\")")]
        [InlineData("DEFAULT \"PA\".\"SQ\".\"NEXTVAL\"", "DEFAULT \"SQ\".\"NEXTVAL\"")]
        // Not in texts, comments and other names.
        [InlineData("DEFAULT '\"PA\".\"T\"' /* \"PA\".\"T\" */ \"PAX\".\"T\" \"pa\".\"T\"", "DEFAULT '\"PA\".\"T\"' /* \"PA\".\"T\" */ \"PAX\".\"T\" \"pa\".\"T\"")]
        // What somebody typed has no quotes; it stays.
        [InlineData("CHECK (pa.x > 0)", "CHECK (pa.x > 0)")]
        public void The_open_schema_is_taken_out(string statement, string expected)
            => Assert.Equal([expected], OracleDefinitionScript.WithoutSchema([statement], "PA"));

        [Fact]
        public void With_something_else_of_that_name_everything_stays()
        {
            string[] statements = ["CREATE TABLE \"PA\".\"T\" (\"PA\" \"PA\".\"POINT\")", "CREATE INDEX \"PA\".\"I\" ON \"PA\".\"T\" (\"PA\".\"X\")"];

            Assert.Equal(statements, OracleDefinitionScript.WithoutSchema(statements, "PA"));
        }

        // Somebody's alias of that name, without quotes. Oracle's own names after it have them: without "PA". this would ask for another ID.
        [Theory]
        [InlineData("CREATE VIEW \"PA\".\"V\" AS select pa.\"ID\" from t pa join u b on b.id = 1")]
        [InlineData("CREATE VIEW \"PA\".\"V\" AS select (select 1 from u where u.x = \"PA\".\"ID\") from t Pa")]
        public void With_an_alias_of_that_name_everything_stays(string statement)
            => Assert.Equal([statement], OracleDefinitionScript.WithoutSchema([statement], "PA"));

        [Theory]
        [InlineData("trigger pa.t instead of insert on pa.v begin pa.p; end;", "trigger t instead of insert on v begin pa.p; end;")]
        [InlineData("trigger \"PA\" . \"T\" instead of insert on\n\"PA\".V follows Pa.x, pb.y when (pa.a > 0) begin null; end;", "trigger \"T\" instead of insert on\nV follows x, pb.y when (pa.a > 0) begin null; end;")]
        [InlineData("trigger pa.t for insert on nested table pa of pa.v compound trigger x pa.y%type;", "trigger t for insert on nested table pa of v compound trigger x pa.y%type;")]
        [InlineData("trigger pa instead of insert on pa.pa call pa.p", "trigger pa instead of insert on pa call pa.p")]
        [InlineData("trigger \"pa\".t /* pa.x */ instead of insert on pb.v begin null; end;", "trigger \"pa\".t /* pa.x */ instead of insert on pb.v begin null; end;")]
        // A trigger may be called CALL or WHEN: after a dot that is its name.
        [InlineData("trigger pa.call instead of insert on pa.v begin null; end;", "trigger call instead of insert on v begin null; end;")]
        [InlineData("trigger \"PA\".when before insert on pa.t begin null; end;", "trigger when before insert on t begin null; end;")]
        public void A_trigger_is_made_in_the_open_schema(string source, string expected)
            => Assert.Equal(expected, OracleDefinitionScript.TriggerWithoutSchema(source, "PA"));

        [Fact]
        public void A_trigger_comes_after_the_one_it_follows()
        {
            Assert.Equal(["B", "Z", "C", "A"], OracleDefinitionScript.InOrder(["A", "B", "C", "Z"], [("A", "C"), ("C", "Z"), ("B", "NOT_HERE"), ("B", "B")]));
            Assert.Equal(["A", "B"], OracleDefinitionScript.InOrder(["A", "B"], [("A", "B"), ("B", "A")]));
        }

        // A table with the schema's name is no reason: a name after a dot is no schema.
        [Fact]
        public void A_table_of_that_name_is_none()
            => Assert.Equal(["CREATE TABLE \"PA\" (\"X\" NUMBER)"], OracleDefinitionScript.WithoutSchema(["CREATE TABLE \"PA\".\"PA\" (\"X\" NUMBER)"], "PA"));
    }
}

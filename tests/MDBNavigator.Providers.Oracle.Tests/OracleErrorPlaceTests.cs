namespace MDBNavigator.Providers.Oracle.Tests
{
    // Where an error is, from what the server counts (plan 2.21c). The numbers in the cases are those that real servers gave.
    public class OracleErrorPlaceTests
    {
        private const string Utf8 = "AL32UTF8";

        private static OracleStatement Statement(string script, int index = 0) => OracleScriptSplitter.Split(script).Statements[index];

        [Theory]
        // Before it: ä, € and an emoji.
        [InlineData("AL32UTF8", 9, 4)]
        [InlineData("UTF8", 11, 4)]
        [InlineData("WE8MSWIN1252", 3, 4)]
        [InlineData("US7ASCII", 3, 4)]
        [InlineData("JA16SJIS", 9, null)]
        [InlineData("", 9, null)]
        // In the middle of the €, and beyond the end.
        [InlineData("AL32UTF8", 3, null)]
        [InlineData("AL32UTF8", 100, null)]
        public void Bytes_become_characters_or_nothing(string charset, int bytes, int? expected)
            => Assert.Equal(expected, OracleErrorPlace.IndexAt("ä€😀x", 0, bytes, charset));

        [Fact]
        public void A_character_set_that_is_not_known_is_enough_for_plain_text()
        {
            Assert.Equal(7, OracleErrorPlace.IndexAt("select x", 0, 7, "JA16SJIS"));
            Assert.Equal(7, OracleErrorPlace.IndexAt("select x", 0, 7, ""));
        }

        [Fact]
        public void The_end_of_the_text_is_a_place() => Assert.Equal(8, OracleErrorPlace.IndexAt("select x", 0, 8, Utf8));

        // "select 1/0 from dual" fails in the first word's place as well, but only ORA-00900 means a 0.
        [Fact]
        public void Without_a_place_there_is_none_but_for_a_statement_that_is_none()
        {
            Assert.Null(OracleErrorPlace.InText(Statement("insert into t values (1)"), 1, 0, "ORA-00001: unique constraint violated", Utf8));
            Assert.Equal(0, OracleErrorPlace.InText(Statement("frm x"), 900, 0, "ORA-00900: invalid SQL statement", Utf8));
        }

        [Theory]
        // The last frame is the user's block when it has no name; those before it are what it ran, or a text that it raised.
        [InlineData("ORA-20001: x\nORA-06512: at line 1\nORA-06512: at line 3", 14)]
        [InlineData("ORA-01403: no data found\nORA-06512: at \"SMOKE.P\", line 7\nORA-06512: at line 2", 8)]
        [InlineData("ORA-01403: no data found\r\nORA-06512: at line 2\r\n", 8)]
        [InlineData("ORA-01403: no data found\nORA-06512: at line 99", null)]
        [InlineData("ORA-01403: no data found\nORA-06512: at \"SMOKE.P\", line 2", null)]
        // A cursor that the block returned, read after its end: the 1 is a line of a block inside the function.
        [InlineData("ORA-06502: x\nORA-06512: at line 1\nORA-06512: at \"SMOKE.F\", line 1", null)]
        public void A_block_that_failed_has_the_line_of_its_own_frame(string message, int? expected)
            => Assert.Equal(expected, OracleErrorPlace.InText(Statement("begin\n  p;\n   raise x;\nend;"), 1403, 0, message, Utf8));

        [Fact]
        public void A_stack_that_the_server_has_cut_says_nothing()
        {
            string Stack(int frames) => "ORA-01403: no data found" + string.Concat(Enumerable.Repeat("\nORA-06512: at line 2", frames));

            Assert.Equal(8, OracleErrorPlace.InText(Statement("begin\n  p;\nend;"), 1403, 0, Stack(30), Utf8));
            Assert.Null(OracleErrorPlace.InText(Statement("begin\n  p;\nend;"), 1403, 0, Stack(31), Utf8));
        }

        [Fact]
        public void A_statement_that_is_no_block_has_no_frame_of_its_own()
            => Assert.Null(OracleErrorPlace.InText(Statement("insert into t values (1)"), 20001, 0, "ORA-20001: x\nORA-06512: at line 1", Utf8));

        // All get the place of the first table after FROM from the server.
        [Theory]
        [InlineData("select * from t where id = :id", 1008, "ORA-01008: not all variables bound")]
        [InlineData("select level from t connect by prior a = a", 1436, "ORA-01436: CONNECT BY loop in user data")]
        [InlineData("select listagg(a) from t", 1489, "ORA-01489: result of string concatenation is too long")]
        [InlineData("select json_value(a, '$.b' error on error) from t", 40441, "ORA-40441: JSON syntax error")]
        [InlineData("with function g return number is begin raise value_error; end; select g from dual", 6502, "ORA-06502: x\nORA-06512: at line 1")]
        public void A_place_that_is_of_something_else_is_none(string script, int number, string message)
            => Assert.Null(OracleErrorPlace.InText(Statement(script), number, 14, message, Utf8));

        [Fact]
        public void An_error_of_a_named_unit_keeps_its_place()
            => Assert.Equal(7, OracleErrorPlace.InText(Statement("select f() from dual"), 6502, 7, "ORA-06502: x\nORA-06512: at \"SMOKE.F\", line 1", Utf8));

        [Fact]
        public void A_block_with_such_an_error_still_has_its_line()
            => Assert.Equal(8, OracleErrorPlace.InText(Statement("begin\n  p;\nend;"), 1489, 0, "ORA-01489: x\nORA-06512: at line 2", Utf8));

        [Fact]
        public void A_block_that_is_over_has_no_line_for_what_its_results_give()
            => Assert.Null(OracleErrorPlace.InText(Statement("begin\n  p;\nend;"), 6502, 0, "ORA-06502: x\nORA-06512: at line 1", Utf8, isReading: true));

        // The app puts "BEGIN " in front of it and "\nEND;" behind it.
        [Theory]
        [InlineData(0, 0)]
        [InlineData(6, 0)]
        [InlineData(8, 2)]
        [InlineData(100, 5)]
        public void A_place_in_an_EXEC_is_in_the_users_words(int index, int expected)
        {
            var statement = Statement("exec p(1);");

            Assert.Equal("BEGIN p(1);\nEND;", statement.Text);
            Assert.Equal(expected, OracleErrorPlace.FromOffset(statement, index));
        }

        [Fact]
        public void An_EXEC_that_failed_is_marked_at_its_first_word()
        {
            var statement = Statement("exec p(1)");

            Assert.Equal(statement.PrefixLength, OracleErrorPlace.InText(statement, 20001, 0, "ORA-20001: x\nORA-06512: at line 1", Utf8));
        }

        [Fact]
        public void Lines_and_columns_count_from_1()
        {
            Assert.Equal((1, 1), OracleErrorPlace.LineAndColumn("ab\r\ncd", 0));
            Assert.Equal((2, 2), OracleErrorPlace.LineAndColumn("ab\r\ncd", 5));
        }
    }
}

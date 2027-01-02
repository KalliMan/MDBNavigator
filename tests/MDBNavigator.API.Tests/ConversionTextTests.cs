using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.Workbench.Application;
using MDBNavigator.Workbench.Application.Assistant;
using MDBNavigator.Workbench.Application.ObjectConversion;

namespace MDBNavigator.API.Tests
{
    // The pure parts of Convert to…: the prompt, the answer's parser, the missing objects and the estimate. No Docker.
    public class ConversionTextTests
    {
        private static ConversionAnswer Parse(string content, bool cutOff = false, bool finished = false)
            => ConversionAnswerParser.Parse(new AssistantCompletion(content, "Primary", cutOff, finished));

        private const string Whole = "```sql\nCREATE VIEW v AS SELECT 1\n```\nCHECKS:\n- One thing.\n- Another.\nEND OF ANSWER";

        [Fact]
        public void A_finished_answer_gives_the_statement_and_the_checks()
        {
            var answer = Parse(Whole, finished: true);

            Assert.True(answer.IsComplete);
            Assert.Equal("CREATE VIEW v AS SELECT 1", answer.Statement);
            Assert.Equal(["One thing.", "Another."], answer.Checks);
        }

        [Fact]
        public void Without_a_finish_reason_the_last_line_says_that_it_is_whole()
        {
            Assert.True(Parse(Whole).IsComplete);
            Assert.True(Parse(Whole + "\n\n").IsComplete);
            Assert.False(Parse(Whole.Replace("END OF ANSWER", "")).IsComplete);
            Assert.False(Parse("```sql\nCREATE VIEW v AS SELECT 1\n```").IsComplete);
        }

        [Fact]
        public void Cut_off_is_never_whole_even_with_the_last_line()
        {
            Assert.False(Parse(Whole, cutOff: true).IsComplete);
            Assert.False(Parse("", cutOff: true).IsComplete);
        }

        [Fact]
        public void No_block_or_an_unclosed_one_gives_no_statement()
        {
            Assert.Null(Parse("I can't do that.\n- A reason", finished: true).Statement);
            Assert.Null(Parse("```sql\nCREATE VIEW v", finished: true).Statement);
            Assert.Equal(["A reason"], Parse("I can't do that.\n- A reason", finished: true).Checks);
        }

        [Fact]
        public void None_and_a_think_span_and_the_special_blanks()
        {
            var blanks = new string([(char)0x202F, (char)0x00A0, (char)0x2007]);

            var answer = Parse($"<think>```sql\nDROP x\n```</think>```sql\nCREATE{blanks}VIEW v AS SELECT 1\n```\nCHECKS:\n- None\nEND OF ANSWER");

            Assert.Equal("CREATE   VIEW v AS SELECT 1", answer.Statement);
            Assert.Empty(answer.Checks);
            Assert.True(answer.IsComplete);
        }

        [Fact]
        public void The_checks_are_cut_to_the_limits()
        {
            var many = string.Join('\n', Enumerable.Range(0, 30).Select(_ => "- " + new string('a', 600)));

            var checks = Parse($"```sql\nx\n```\n{many}", finished: true).Checks;

            Assert.Equal(ConversionLimits.MaxChecks, checks.Count);
            Assert.All(checks, check => Assert.Equal(ConversionLimits.CheckMaxLength, check.Length));
        }

        private static CompletionSchema Schema(string[] tables, string[] functions, bool truncated = false) => new()
        {
            SearchPath = ["public"],
            Schemas = ["public"],
            Relations = [.. tables.Select(name => new CompletionRelation { Schema = "public", Name = name, Kind = "table", Columns = [] })],
            Functions = [.. functions.Select(name => new CompletionFunction { Schema = "public", Name = name, Kind = "function" })],
            Truncated = truncated
        };

        [Fact]
        public void What_both_texts_name_and_the_target_lacks_is_missing()
        {
            var source = Schema(["film", "inventory_log", "unused"], ["helper", "own"]);
            var target = Schema(["FILM"], []);
            const string text = "select helper(x), own(x) from film join inventory_log";

            var missing = ConversionMissing.Of(source, target, text, text, "own");

            Assert.Equal(["The table \"inventory_log\" isn't in the target database.", "The function \"helper\" isn't in the target database."], missing);
            Assert.Empty(ConversionMissing.Of(source, target, text, "select 1", "own"));
            Assert.Empty(ConversionMissing.Of(Schema(["inventory_log"], [], truncated: true), target, text, text, "own"));
        }

        [Fact]
        public void The_prompt_has_the_rules_of_the_target_and_the_parts_in_order()
        {
            var input = new ConversionPromptInput(ObjectKind.View, ServerType.MySQL, "MySQL 8.4", ServerType.PostgreSQL, "PostgreSQL",
                "\"public\".\"v\"", ["A fact."], "the definition", "source schema", "target schema", null);

            var prompt = ConversionPrompts.For(input);

            Assert.Contains("Rewrite the user's view from MySQL 8.4 for PostgreSQL", prompt.System);
            Assert.Contains("\nWrite a CREATE VIEW statement. A list of columns behind", prompt.System);
            Assert.DoesNotContain("procedure", prompt.System);
            Assert.Contains("```sql code block", prompt.System);
            Assert.Equal("Facts:\nA fact.\n\nSource tables:\nsource schema\n\nTarget tables:\ntarget schema\n\nDefinition:\nthe definition", prompt.User);

            var mongo = ConversionPrompts.For(input with { TargetType = ServerType.MongoDB, Rules = "The rules.", Facts = [] });
            Assert.Contains("```js code block", mongo.System);
            Assert.Contains("Joins are $lookup stages.\nThe rules.\n", mongo.System);
            Assert.StartsWith("Source tables:", mongo.User);

            var routine = ConversionPrompts.For(input with { Kind = ObjectKind.Procedure, TargetType = ServerType.MSSQLServer });
            Assert.Contains("SET NOCOUNT ON", routine.System);
        }

        [Fact]
        public void A_long_definition_may_be_cut_off()
        {
            Assert.False(ConversionEstimate.MayBeCutOff(5_000, 10_000));
            Assert.True(ConversionEstimate.MayBeCutOff(20_000, 10_000));
            Assert.False(ConversionEstimate.MayBeCutOff(17_000, 10_000));
            Assert.True(ConversionEstimate.MayBeCutOff(17_002, 10_000));
        }

        [Fact]
        public void A_conversion_has_four_minutes_by_default()
            => Assert.Equal(240, new AssistantOptions().ConvertTimeoutSeconds);

        private const string PgRaise = "A WITH belongs to one statement only: the next statement can't use it. The message of RAISE EXCEPTION is one text in quotes, never CONCAT(...), || or a variable, which is a syntax error: write % where a value goes and %% for a percent sign, as in RAISE EXCEPTION 'No films in %.', p_category;";
        private const string PgStrict = "SELECT INTO raises no error here when it finds no row: it sets the variables to NULL. If the source relies on NO_DATA_FOUND or TOO_MANY_ROWS, write INTO STRICT.";
        private const string OracleRaise = "Raise an error with RAISE_APPLICATION_ERROR(-20001, 'No films in ' || p_category), with a number from -20999 to -20000. Join texts with ||, because CONCAT takes only two here.";
        private const string PgWith = "In a function that RETURNS TABLE, the result's column names are variables, so a bare column name is an error: write every column in every query as alias.column (i.inventory_id, never inventory_id), also in WHERE, in ORDER BY, as an argument and from temporary tables.";
        private const string PgCast = "Cast each value that it returns to the declared type: COUNT(*)::integer, because COUNT and SUM give wider types. Declare and cast a SUM of a decimal column as numeric without a precision, never with the precision of the column, because the sum can be larger. Comparing texts, also with LIKE, is case-sensitive here, but usually not in SQL Server and MySQL: when a parameter from there is compared with a text column, ignore the case here too (ILIKE, or lower() on both sides) and say so in a line.";
        private const string PgColumns = "A list of columns behind the name of a view has names only, never types.";
        private const string SqlServerAgg = "STRING_AGG(DISTINCT x, ',') is a syntax error here: use STRING_AGG(d.x, ',') over a subquery d with SELECT DISTINCT.";
        private const string OracleInto = "A SELECT in the body needs INTO, and raises NO_DATA_FOUND without a row.";
        private const string OracleEmpty = "An empty text is NULL here: x = '' is never true, so write x IS NULL";
        private const string MySqlDeclare = "In every BEGIN block all DECLARE lines come first, before any other statement.";
        private const string MySqlSignal = "SIGNAL takes only a text or a variable as MESSAGE_TEXT, never CONCAT(...) or another expression, which is a syntax error, and at most 128 characters: declare v_message VARCHAR(128), write SET v_message = LEFT(CONCAT(...), 128); and then SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = v_message;";
        private const string SqlServerThrow = "THROW and RAISERROR take only a text or a variable as the message, never CONCAT(...) or another expression, which is a syntax error: write DECLARE @message nvarchar(2048) = CONCAT(...); and then THROW 50000, @message, 1; THROW needs a number of 50000 or more, and a semicolon behind the statement before it. A function can't use THROW or RAISERROR: if the source function raises errors, write a procedure.";
        private const string MySqlUnsigned = "A subtraction with an UNSIGNED column fails when its result is below zero, also inside GREATEST and IF: write x - CAST(t.a AS SIGNED), never x - t.a. DATEDIFF(b, a) counts calendar days, as DATEDIFF(day, a, b) of SQL Server does; TIMESTAMPDIFF(DAY, a, b) counts full days of 24 hours.";

        [Theory]
        [InlineData(ServerType.PostgreSQL, ObjectKind.Function, new[] { PgRaise, PgStrict, PgWith, PgCast, PgColumns })]
        [InlineData(ServerType.PostgreSQL, ObjectKind.Procedure, new[] { PgRaise, PgStrict, PgWith, PgCast, PgColumns })]
        [InlineData(ServerType.PostgreSQL, ObjectKind.View, new[] { PgColumns })]
        [InlineData(ServerType.MSSQLServer, ObjectKind.Procedure, new[] { SqlServerAgg, SqlServerThrow })]
        [InlineData(ServerType.MSSQLServer, ObjectKind.View, new[] { SqlServerAgg })]
        [InlineData(ServerType.MySQL, ObjectKind.Function, new[] { MySqlDeclare, MySqlSignal, MySqlUnsigned })]
        [InlineData(ServerType.MySQL, ObjectKind.View, new[] { MySqlUnsigned })]
        [InlineData(ServerType.SQLite, ObjectKind.View, new string[0])]
        [InlineData(ServerType.Oracle, ObjectKind.Function, new[] { OracleInto, OracleRaise, OracleEmpty })]
        [InlineData(ServerType.Oracle, ObjectKind.View, new[] { OracleEmpty })]
        [InlineData(ServerType.MongoDB, ObjectKind.View, new string[0])]
        public void The_prompt_has_the_warnings_of_its_target_only(ServerType target, ObjectKind kind, string[] expected)
        {
            var system = ConversionPrompts.For(new ConversionPromptInput(kind, ServerType.MySQL, "MySQL 8.4", target, "Target",
                "v", [], "the definition", "source schema", "target schema", null)).System;

            foreach (var sentence in new[] { PgRaise, PgStrict, PgWith, PgCast, PgColumns, SqlServerAgg, SqlServerThrow, OracleInto, OracleRaise, OracleEmpty, MySqlDeclare, MySqlSignal, MySqlUnsigned })
            {
                Assert.Equal(expected.Contains(sentence), system.Contains(sentence));
            }
            Assert.Contains("delete every line that gives the user nothing to do: how something was translated or renamed, how to call the object, and what is not used, not needed, the same or without effect. Most definitions need none to three lines, and never more than 12", system);
        }

        [Fact]
        public void A_comment_of_a_script_is_one_line()
            => Assert.Equal("a  b c", ScriptComment.Of("a\r\nb" + (char)0x2028 + "c"));
    }
}

using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.API.Tests
{
    // The text of the schema that goes into the assistant's prompt: pure, no app and no database.
    public class AssistantSchemaTextTests
    {
        private static CompletionRelation Relation(string schema, string name, string kind = "table", params (string Name, string Type)[] columns)
            => new()
            {
                Schema = schema,
                Name = name,
                Kind = kind,
                Columns = (columns.Length == 0 ? [("id", "integer")] : columns).Select(c => new CompletionColumn { Name = c.Name, DataType = c.Type }).ToList()
            };

        private static CompletionSchema Schema(IReadOnlyList<CompletionRelation> relations, string[]? searchPath = null, bool truncated = false)
            => new()
            {
                SearchPath = searchPath ?? ["public"],
                Schemas = relations.Select(r => r.Schema).Distinct().ToList(),
                Relations = relations,
                Functions = [new CompletionFunction { Schema = "public", Name = "secret_function", Kind = "function" }],
                Truncated = truncated
            };

        private static string[] Lines(SchemaText text) => text.Text.Split('\n');

        [Fact]
        public void A_small_schema_is_written_whole_with_the_search_path_first()
        {
            var schema = Schema([
                Relation("public", "film", "table", ("film_id", "integer"), ("title", "text")),
                Relation("public", "film_list", "view", ("fid", "integer"))],
                searchPath: ["public", "extra"]);

            var text = AssistantSchemaText.Build(schema, "", 5000);

            Assert.Equal(["search_path: public, extra", "table public.film(film_id integer, title text)", "view public.film_list(fid integer)"], Lines(text));
            Assert.False(text.Truncated);
        }

        // PostgreSQL's: the partitioned table has their rows too, so a model that sees both counts every row twice.
        [Fact]
        public void Partitions_are_left_out_unless_the_text_names_them()
        {
            static CompletionRelation Partition(string name) => new()
            {
                Schema = "public",
                Name = name,
                Kind = "table",
                IsPartition = true,
                Columns = [new CompletionColumn { Name = "amount", DataType = "numeric" }]
            };
            var schema = Schema([Relation("public", "payment", "table", ("amount", "numeric")), Partition("payment_p1"), Partition("payment_p2")]);

            var text = AssistantSchemaText.Build(schema, "Top 5 customers by total payment", 5000);
            var named = AssistantSchemaText.Build(schema, "select * from payment_p2", 5000);

            Assert.Equal(["search_path: public", "table public.payment(amount numeric)"], Lines(text));
            Assert.False(text.Truncated);
            Assert.Equal(["search_path: public", "partition public.payment_p2(amount numeric)", "table public.payment(amount numeric)"], Lines(named));
        }

        // SQLite's columns need none.
        [Fact]
        public void A_column_without_a_type_has_only_its_name()
        {
            var text = AssistantSchemaText.Build(Schema([Relation("main", "film", "table", ("film_id", "INTEGER"), ("note", ""))]), "", 5000);

            Assert.Contains("table main.film(film_id INTEGER, note)", text.Text);
        }

        // Of SQLite's views and virtual tables. The names are all there, so the list isn't called cut.
        [Fact]
        public void Columns_that_are_not_known_or_not_sent_are_said_with_their_table()
        {
            CompletionRelation View(string name, bool unknown, params (string Name, bool Hidden)[] columns) => new()
            {
                Schema = "main",
                Name = name,
                Kind = "view",
                ColumnsUnknown = unknown,
                Columns = columns.Select(c => new CompletionColumn { Name = c.Name, DataType = "", NotForAssistant = c.Hidden }).ToList()
            };

            var text = AssistantSchemaText.Build(Schema([
                View("a", true),
                View("b", false, ("id", false), ("coalesce(x, 'bob owes 500')", true), ("total", false)),
                View("c", false, ("'bob'", true))], searchPath: ["main"]), "", 5000);

            Assert.Equal(["search_path: main", "view main.a (columns not known)", "view main.b(id, total; more columns without a plain name)",
                "view main.c(columns without a plain name)"], Lines(text));
            Assert.False(text.Truncated);
        }

        [Fact]
        public void Functions_are_not_sent()
        {
            var text = AssistantSchemaText.Build(Schema([Relation("public", "film")]), "", 5000);

            Assert.DoesNotContain("secret_function", text.Text);
        }

        [Fact]
        public void Relations_the_text_names_come_first_as_whole_words_in_any_case()
        {
            var schema = Schema([
                Relation("public", "actor"),
                Relation("public", "film"),
                Relation("public", "films_archive"),
                Relation("public", "payment")]);

            var text = AssistantSchemaText.Build(schema, "SELECT * FROM FILM join payment", 5000);

            // film and payment are named; films_archive only contains "film" and actor is not named.
            Assert.Equal(["public.film", "public.payment", "public.actor", "public.films_archive"],
                Lines(text).Skip(1).Select(line => line.Split(' ')[1].Split('(')[0]));
        }

        [Fact]
        public void Relations_in_the_search_path_come_before_the_rest_and_each_group_is_sorted()
        {
            var schema = Schema([
                Relation("zeta", "a"),
                Relation("extra", "b"),
                Relation("public", "z"),
                Relation("public", "A"),
                Relation("archive", "c")],
                searchPath: ["public", "extra"]);

            var text = AssistantSchemaText.Build(schema, "", 5000);

            Assert.Equal(["public.A", "public.z", "extra.b", "archive.c", "zeta.a"],
                Lines(text).Skip(1).Select(line => line.Split(' ')[1].Split('(')[0]));
        }

        [Fact]
        public void When_the_lines_do_not_fit_the_rest_is_listed_by_name_and_the_cut_is_said()
        {
            var relations = Enumerable.Range(1, 40).Select(i => Relation("public", $"table_{i:00}", "table", ("id", "integer"), ("name", "text"))).ToList();

            var text = AssistantSchemaText.Build(Schema(relations), "", 400);

            var lines = Lines(text);
            var header = Array.IndexOf(lines, "-- more tables and views, names only:");
            Assert.True(header > 1, "some whole lines come first");
            Assert.StartsWith("public.table_", lines[header + 1]);
            Assert.Equal("-- the list is cut here: the database has more", lines[^1]);
            Assert.True(text.Truncated);
            Assert.True(text.Text.Length <= 400, $"The text is {text.Text.Length} characters.");
        }

        [Fact]
        public void The_names_only_line_holds_what_fits_and_stops_there()
        {
            var relations = Enumerable.Range(1, 200).Select(i => Relation("public", $"payment_p{i:000}")).ToList();

            var text = AssistantSchemaText.Build(Schema(relations), "", 600);

            Assert.True(text.Text.Length <= 600);
            Assert.True(text.Truncated);
            Assert.DoesNotContain("payment_p200", text.Text);
        }

        [Fact]
        public void A_database_that_fits_by_name_only_is_not_called_cut()
        {
            // Too wide for whole lines, small enough for the names.
            var relations = Enumerable.Range(1, 3).Select(i => Relation("public", $"t{i}", "table",
                Enumerable.Range(1, 30).Select(c => ($"column_{c}", "integer")).ToArray())).ToList();

            var text = AssistantSchemaText.Build(Schema(relations), "", 400);

            Assert.Contains("-- more tables and views, names only:", text.Text);
            Assert.Contains("public.t1, public.t2, public.t3", text.Text);
            Assert.False(text.Truncated);
            Assert.DoesNotContain("the list is cut here", text.Text);
        }

        [Fact]
        public void A_cut_the_database_reader_made_is_passed_on()
        {
            var text = AssistantSchemaText.Build(Schema([Relation("public", "film")], truncated: true), "", 5000);

            Assert.True(text.Truncated);
            Assert.Equal("-- the list is cut here: the database has more", Lines(text)[^1]);
            Assert.Contains("table public.film(id integer)", text.Text);
        }

        // Oracle's names can end in $ or #. A \b after one of them would want another letter right behind it.
        [Theory]
        [InlineData("EMP$", "select * from emp$ where id = 1", true)]
        [InlineData("EMP$", "select * from scott.emp$", true)]
        [InlineData("LOG#", "select id from \"LOG#\"", true)]
        [InlineData("EMP$", "select * from emp$x", false)]
        [InlineData("LOG#", "select * from log##", false)]
        [InlineData("EMP$", "select * from temp$", false)]
        [InlineData("#T", "select * from #t", true)]
        [InlineData("#T", "select * from a#t", false)]
        [InlineData("film", "select * from Film", true)]
        [InlineData("film", "films of 2006", false)]
        public void A_name_is_found_as_a_whole_word_whatever_it_ends_in(string name, string text, bool isNamed)
        {
            var lines = Lines(AssistantSchemaText.Build(Schema([Relation("a", "aaa"), Relation("z", name)], searchPath: ["a"]), text, 5000));

            Assert.StartsWith(isNamed ? $"table z.{name}(" : "table a.aaa(", lines[1], StringComparison.Ordinal);
        }

        [Fact]
        public void Names_are_written_as_they_are_without_quoting()
        {
            var schema = Schema([Relation("Smoke \"Quoted\"", "Mixed Case", "table", ("Order Id", "integer"))], searchPath: ["Smoke \"Quoted\""]);

            var text = AssistantSchemaText.Build(schema, "", 5000);

            Assert.Contains("table Smoke \"Quoted\".Mixed Case(Order Id integer)", text.Text);
        }
    }
}

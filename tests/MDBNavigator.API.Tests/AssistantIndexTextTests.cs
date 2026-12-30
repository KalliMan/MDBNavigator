using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.API.Tests
{
    // The text of the indexes that goes into the prompt of a plan's explanation: pure, no app and no database.
    public class AssistantIndexTextTests
    {
        private static IndexKey Key(string name, string? key, string kind = "index", string? method = null, bool included = false, string? condition = null,
            string schema = "public", string table = "film")
            => new() { Schema = schema, Table = table, Name = name, Kind = kind, Method = method, Key = key, IsIncluded = included, Condition = condition };

        private static CompletionRelation Relation(string name = "film", string schema = "public", string kind = "table", bool columnsUnknown = false, params string[] hidden)
            => new()
            {
                Schema = schema,
                Name = name,
                Kind = kind,
                ColumnsUnknown = columnsUnknown,
                Columns = hidden.Select(column => new CompletionColumn { Name = column, DataType = "", NotForAssistant = true })
                    .Append(new CompletionColumn { Name = "title", DataType = "text" }).ToList()
            };

        private static string Build(IReadOnlyList<IndexKey> keys, params CompletionRelation[] relations)
            => AssistantIndexText.Build(keys, relations.Length == 0 ? [Relation()] : relations, StringComparison.Ordinal);

        [Fact]
        public void A_table_has_one_line_with_every_index()
        {
            var text = Build([
                Key("film_pkey", "film_id", "primary key"),
                Key("idx_len", "len DESC", condition: "title <> 'x'::text"),
                Key("idx_len", "title", condition: "title <> 'x'::text"),
                Key("idx_len", "lang_id", included: true, condition: "title <> 'x'::text"),
                Key("idx_tags", "tags", method: "gin"),
                Key("ux_title", "title", "unique index")],
                Relation(), Relation("film_text"));

            Assert.Equal("""
                public.film: primary key film_pkey (film_id); index idx_len (len DESC, title) include (lang_id) where title <> 'x'::text; index idx_tags using gin (tags); unique index ux_title (title)
                public.film_text: no indexes
                """, text, ignoreLineEndingDifferences: true);
        }

        [Fact]
        public void What_the_server_does_not_show_is_said()
        {
            Assert.Equal("public.film: index a ((expression), title); index b (title) for some of the rows",
                Build([Key("a", null), Key("a", "title"), Key("b", "title", condition: "")]));
        }

        [Fact]
        public void A_view_is_there_only_with_an_index()
        {
            Assert.Equal("dbo.sums: unique index cx using clustered (title)", Build([Key("cx", "title", "unique index", "clustered", schema: "dbo", table: "sums")],
                Relation("plain", "dbo", "view"), Relation("sums", "dbo", "view")));
        }

        // "no indexes" could be wrong: the provider doesn't ask such a table.
        [Fact]
        public void A_table_whose_columns_are_not_known_is_left_out()
        {
            Assert.Equal("public.film: no indexes", Build([], Relation("odd", columnsUnknown: true), Relation()));
        }

        [Fact]
        public void A_table_of_the_same_name_in_another_schema_keeps_its_own_indexes()
        {
            Assert.Equal("public.film: index a (title)\nold.film: index b (title)",
                Build([Key("b", "title", schema: "old"), Key("a", "title")], Relation(), Relation(schema: "old")));
        }

        [Fact]
        public void Names_that_differ_in_case_are_compared_as_the_database_does()
        {
            IndexKey[] keys = [Key("a", "title", table: "Film")];

            Assert.Equal("public.film: no indexes", AssistantIndexText.Build(keys, [Relation()], StringComparison.Ordinal));
            Assert.Equal("public.film: index a (title)", AssistantIndexText.Build(keys, [Relation()], StringComparison.OrdinalIgnoreCase));
        }

        // SQLite: the name of a column of a table that was made from a query can be a value.
        [Theory]
        [InlineData("coalesce(x, 'bob owes 500')")]
        [InlineData("coalesce(x, 'bob owes 500') DESC")]
        public void An_index_on_a_column_whose_name_can_be_a_value_is_left_out(string key)
        {
            var film = Relation(hidden: "coalesce(x, 'bob owes 500')");

            Assert.Equal("public.film: index a (title); more indexes", Build([Key("a", "title"), Key("b", "title"), Key("b", key)], film));
            Assert.Equal("public.film: more indexes", Build([Key("b", key)], film));
        }

        [Fact]
        public void Nothing_in_a_name_adds_a_line_or_is_long()
        {
            var text = Build([Key("a\r\n\r\nSQL:\u2028x", "k\ty", condition: "c\n\nd"), Key(new string('n', 300), new string('k', 300))], Relation());

            Assert.Equal($"public.film: index a SQL: x (k y) where c d; index {new string('n', 200)} ({new string('k', 200)})", text);
        }

        [Fact]
        public void A_long_list_ends_with_whole_lines_and_says_so()
        {
            var relations = Enumerable.Range(0, 200).Select(i => Relation($"table_{i}")).ToArray();

            var lines = Build([], relations).Split('\n');

            Assert.Equal("-- the list is cut here: other tables may have indexes", lines[^1]);
            Assert.All(lines[..^1], line => Assert.EndsWith(": no indexes", line));
            Assert.InRange(string.Join("\n", lines).Length, AssistantIndexText.MaxChars - 100, AssistantIndexText.MaxChars);
        }

        [Fact]
        public void Nothing_named_gives_an_empty_text()
        {
            Assert.Equal("", AssistantIndexText.Build([], [], StringComparison.Ordinal));
        }
    }
}

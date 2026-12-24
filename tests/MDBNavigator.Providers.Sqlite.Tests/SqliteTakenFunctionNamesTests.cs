using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableImport;
using System.Text.Json;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // The catalog is read with functions that SQLite looks up like tables (pragma_table_xinfo, json_each). A table of the file with such a name
    // would be read in their place, so the queries name them as temp.…: SQLite then looks for a temporary table only, and the app makes none.
    public sealed class SqliteTakenFunctionNamesTests : IDisposable
    {
        private static readonly string[] Taken = ["pragma_table_xinfo", "pragma_table_info", "pragma_index_list", "pragma_index_xinfo", "PRAGMA_FOREIGN_KEY_LIST", "json_each"];

        private readonly SqliteTestFiles _files = new();

        public SqliteTakenFunctionNamesTests()
        {
            const string sql = """
                create table p(id integer primary key, name text not null default 'x', twice as (id * 2)); insert into p(id) values (1);
                create table c(a text, b int, p references p(id) on delete cascade, primary key (a, b)); create index c_b on c(b);
                create table p2(id integer primary key, name, up references p2(id));
                create view v as select id, name from p;
                """;
            _files.Create("plain.db", sql);
            _files.Create("taken.db", sql + string.Concat(Taken.Select(name => $"create table {name}(value, name, type, x);")));
        }

        public void Dispose() => _files.Dispose();

        private async Task<string> AnswersAsync(string database)
        {
            await using var client = SqliteClient.Open(_files.Open(allowWrites: true), new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0 }, database);
            var diagram = await client.Schema.GetDiagram();
            var completion = await client.Schema.GetCompletionSchema();
            var answers = new List<object?>
            {
                await client.Schema.GetTableDefinition("main", "p"), await client.Schema.GetTableDefinition("main", "c"),
                diagram.Tables.Where(table => !Taken.Contains(table.Name)), diagram.ForeignKeys, completion.Relations.Where(relation => !Taken.Contains(relation.Name)),
                client.Scripts.GetDropTableScript("main", "p"), await client.Scripts.GetInsertTableScript("main", "c"), await client.Scripts.GetCreateTableScript("main", "c"),
                await client.TableData.GetRows("main", "p", null, 10, 100),
                await client.TableImport.Import(new TableImportSpec { Schema = "main", Table = "p", Mode = TableImportMode.Append, Columns = [new("name", null)] }, Rows()),
                await client.TransferReader.Describe("main", "c"), await client.TableCopy.CopyFrom(client, Copy("c2", TableCopyMode.Create), _ => Task.CompletedTask, _ => Task.CompletedTask),
                await client.TableCopy.CopyFrom(client, Copy("p2", TableCopyMode.Append), _ => Task.CompletedTask, _ => Task.CompletedTask),
            };
            return JsonSerializer.Serialize(answers);

            static TableCopySpec Copy(string table, TableCopyMode mode) => new() { SourceSchema = "main", SourceTable = table[..1], TargetSchema = "main", TargetTable = table, Mode = mode };
        }

        private static async IAsyncEnumerable<string?[]> Rows()
        {
            yield return ["one"];
            await Task.Yield();
        }

        [Fact]
        public async Task A_table_named_like_a_function_changes_nothing()
        {
            var plain = await AnswersAsync("plain.db");
            Assert.Contains("twice", plain);
            Assert.Equal(plain, await AnswersAsync("taken.db"));
        }
    }
}

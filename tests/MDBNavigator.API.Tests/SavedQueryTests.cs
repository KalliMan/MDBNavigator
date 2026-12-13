using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    [Collection(ApiCollection.Name)]
    public class SavedQueryTests
    {
        private readonly AppFixture _fixture;

        public SavedQueryTests(AppFixture fixture) => _fixture = fixture;

        private static object Body(string name, string text) => new { name, text };

        private static async Task<Guid> CreateAsync(ApiSession session, string name, string text)
        {
            var created = await session.Client.PostAsJsonAsync("/api/savedQueries", Body(name, text)).ShouldBeAsync(HttpStatusCode.Created);
            return (await created.JsonAsync()).GetProperty("id").GetGuid();
        }

        [Fact]
        public async Task A_saved_query_can_be_created_read_listed_and_deleted()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            const string text = "select 1;\nselect 2;";

            var created = await session.Client.PostAsJsonAsync("/api/savedQueries", Body("Smoke", text)).ShouldBeAsync(HttpStatusCode.Created);
            var id = (await created.JsonAsync()).GetProperty("id").GetGuid();
            Assert.EndsWith($"/api/savedQueries/{id}", created.Headers.Location!.AbsolutePath, StringComparison.OrdinalIgnoreCase);

            var read = await (await session.Client.GetAsync($"/api/savedQueries/{id}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("Smoke", read.GetProperty("name").GetString());
            Assert.Equal(text, read.GetProperty("text").GetString());

            var list = (await (await session.Client.GetAsync("/api/savedQueries").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync()).EnumerateArray().ToArray();
            var item = Assert.Single(list);
            Assert.Equal(id, item.GetProperty("id").GetGuid());
            Assert.Equal("select 1; select 2;", item.GetProperty("preview").GetString());
            Assert.Equal(text.Length, item.GetProperty("length").GetInt32());
            // The list never carries the whole text.
            Assert.False(item.TryGetProperty("text", out _));

            await session.Client.DeleteAsync($"/api/savedQueries/{id}").ShouldBeAsync(HttpStatusCode.NoContent);
            await session.Client.GetAsync($"/api/savedQueries/{id}").ShouldBeAsync(HttpStatusCode.NotFound);
            await session.Client.DeleteAsync($"/api/savedQueries/{id}").ShouldBeAsync(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task The_list_is_ordered_by_name()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            await CreateAsync(session, "banana", "select 1");
            await CreateAsync(session, "Apple", "select 2");
            await CreateAsync(session, "cherry", "select 3");

            var list = (await (await session.Client.GetAsync("/api/savedQueries").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync());

            Assert.Equal(["Apple", "banana", "cherry"], list.Strings("name"));
        }

        [Fact]
        public async Task The_preview_collapses_white_space_and_is_cut_at_200_characters()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var text = "select\r\n\t  a\n\nfrom t where x = '" + new string('z', 400) + "'";
            await CreateAsync(session, "Long", text);

            var list = await (await session.Client.GetAsync("/api/savedQueries").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var item = list.EnumerateArray().Single();
            var preview = item.GetProperty("preview").GetString()!;

            Assert.Equal(200, preview.Length);
            Assert.StartsWith("select a from t where x = 'zzz", preview);
            Assert.Equal(text.Length, item.GetProperty("length").GetInt32());
        }

        [Fact]
        public async Task Names_are_unique_per_user_ignoring_case_and_outer_spaces()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            await CreateAsync(session, "Top films", "select 1");

            var conflict = await session.Client.PostAsJsonAsync("/api/savedQueries", Body(" top FILMS ", "select 2")).ShouldBeAsync(HttpStatusCode.Conflict);
            Assert.Equal("A saved query named 'top FILMS' already exists.", await conflict.ErrorMessageAsync());
        }

        // Requests that pass the name check at the same moment: the unique index lets one in, and the others get the
        // same 409 as above, not a 500. Many at once, so that some really do overlap.
        [Fact]
        public async Task The_same_name_saved_at_the_same_moment_is_kept_once_and_refused_with_409()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var responses = await Task.WhenAll(Enumerable.Range(0, 20)
                .Select(_ => session.Client.PostAsJsonAsync("/api/savedQueries", Body("Raced", "select 1"))));

            Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            foreach (var conflict in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
            {
                Assert.Equal("A saved query named 'Raced' already exists.", await conflict.ErrorMessageAsync());
            }
        }

        [Fact]
        public async Task Two_queries_renamed_to_the_same_name_at_the_same_moment_get_it_once()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var ids = new List<Guid>();
            for (var i = 0; i < 10; i++)
            {
                ids.Add(await CreateAsync(session, $"Query {i}", "select 1"));
            }

            var responses = await Task.WhenAll(ids
                .Select(id => session.Client.PutAsJsonAsync($"/api/savedQueries/{id}", Body("Renamed", "select 1"))));

            Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        }

        [Fact]
        public async Task Another_user_can_use_the_same_name()
        {
            var (userA, _, _) = await _fixture.NewUserAsync();
            var (userB, _, _) = await _fixture.NewUserAsync();
            using var signedInA = userA;
            using var signedInB = userB;

            await CreateAsync(userA, "Shared", "select 1");
            await CreateAsync(userB, "Shared", "select 1");
        }

        [Fact]
        public async Task A_change_keeps_the_creation_time_and_moves_the_change_time()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var id = await CreateAsync(session, "Smoke", "select 1");
            var before = await (await session.Client.GetAsync($"/api/savedQueries/{id}")).JsonAsync();
            await Task.Delay(50);

            // The same name is not a conflict with itself.
            var changed = await (await session.Client.PutAsJsonAsync($"/api/savedQueries/{id}", Body("Smoke", "select 2"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal("select 2", changed.GetProperty("text").GetString());
            Assert.Equal(before.GetProperty("createdAtUtc").GetDateTime(), changed.GetProperty("createdAtUtc").GetDateTime());
            Assert.True(changed.GetProperty("updatedAtUtc").GetDateTime() > before.GetProperty("updatedAtUtc").GetDateTime());

            var read = await (await session.Client.GetAsync($"/api/savedQueries/{id}")).JsonAsync();
            Assert.Equal("select 2", read.GetProperty("text").GetString());
        }

        [Fact]
        public async Task A_query_can_be_renamed_but_not_to_the_name_of_another()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var first = await CreateAsync(session, "First", "select 1");
            await CreateAsync(session, "Second", "select 2");

            await session.Client.PutAsJsonAsync($"/api/savedQueries/{first}", Body("SECOND", "select 1")).ShouldBeAsync(HttpStatusCode.Conflict);

            var renamed = await (await session.Client.PutAsJsonAsync($"/api/savedQueries/{first}", Body("Renamed", "select 1"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("Renamed", renamed.GetProperty("name").GetString());
        }

        [Fact]
        public async Task Input_that_is_empty_or_too_long_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var id = await CreateAsync(session, "Smoke", "select 1");

            foreach (var body in new[]
            {
                Body("", "select 1"),
                Body("   ", "select 1"),
                Body("Name", ""),
                Body("Name", "  \r\n "),
                Body(new string('n', 101), "select 1"),
                Body("Name", new string('s', 100_001))
            })
            {
                await session.Client.PostAsJsonAsync("/api/savedQueries", body).ShouldBeAsync(HttpStatusCode.BadRequest);
                await session.Client.PutAsJsonAsync($"/api/savedQueries/{id}", body).ShouldBeAsync(HttpStatusCode.BadRequest);
            }

            // The limits themselves are allowed.
            await CreateAsync(session, new string('n', 100), new string('s', 100_000));
        }

        [Fact]
        public async Task A_user_can_keep_up_to_200_queries()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            for (var i = 0; i < 200; i++)
            {
                await CreateAsync(session, $"Query {i}", "select 1");
            }

            var refused = await session.Client.PostAsJsonAsync("/api/savedQueries", Body("One too many", "select 1")).ShouldBeAsync(HttpStatusCode.Conflict);
            Assert.Contains("200", await refused.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_saved_query_belongs_to_its_user()
        {
            var (userA, _, _) = await _fixture.NewUserAsync();
            var (userB, _, _) = await _fixture.NewUserAsync();
            using var signedInA = userA;
            using var signedInB = userB;
            var id = await CreateAsync(userA, "Private", "select 'secret'");

            // 404, never 403: the answer must not confirm that the id exists.
            await userB.Client.GetAsync($"/api/savedQueries/{id}").ShouldBeAsync(HttpStatusCode.NotFound);
            await userB.Client.PutAsJsonAsync($"/api/savedQueries/{id}", Body("Taken over", "select 1")).ShouldBeAsync(HttpStatusCode.NotFound);
            await userB.Client.DeleteAsync($"/api/savedQueries/{id}").ShouldBeAsync(HttpStatusCode.NotFound);

            var list = await (await userB.Client.GetAsync("/api/savedQueries").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Empty(list.EnumerateArray());

            // Untouched for its owner.
            var read = await (await userA.Client.GetAsync($"/api/savedQueries/{id}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("Private", read.GetProperty("name").GetString());
        }

        [Fact]
        public async Task Deleting_an_account_removes_its_saved_queries()
        {
            var (session, _, password) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var savedName = $"Deleted with the account {Guid.NewGuid():N}";
            await CreateAsync(session, savedName, "select 1");

            await session.Client.PostAsJsonAsync("/api/auth/account/delete", new { password }).ShouldBeAsync(HttpStatusCode.NoContent);

            // No endpoint can show that the saved query is gone with its owner, so this reads the file (as AccountTests does for saved connections).
            using var sqlite = new SqliteConnection($"Data Source={_fixture.Factory.AppDbPath};Mode=ReadOnly");
            sqlite.Open();
            using var command = sqlite.CreateCommand();
            command.CommandText = "select count(*) from saved_queries where name = @name";
            command.Parameters.AddWithValue("@name", savedName);
            Assert.Equal(0L, command.ExecuteScalar());
        }
    }
}

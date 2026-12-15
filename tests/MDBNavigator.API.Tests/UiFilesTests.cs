using MDBNavigator.API.Tests.Infrastructure;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The built UI, as the Docker image serves it: here a wwwroot with two small files.
    public sealed class UiFilesTests : IDisposable
    {
        private readonly DirectoryInfo _webRoot = Directory.CreateTempSubdirectory("mdbnav-tests-ui-");
        private readonly ApiFactory _factory;

        public UiFilesTests()
        {
            File.WriteAllText(Path.Combine(_webRoot.FullName, "index.html"), "<!doctype html><title>The UI</title>");
            Directory.CreateDirectory(Path.Combine(_webRoot.FullName, "assets"));
            File.WriteAllText(Path.Combine(_webRoot.FullName, "assets", "index-abc123.js"), "export {};");
            _factory = new ApiFactory(new Dictionary<string, string> { ["webroot"] = _webRoot.FullName });
        }

        public void Dispose()
        {
            _factory.Dispose();
            // The pool still holds the file open.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(_factory.AppDbPath);
            _webRoot.Delete(recursive: true);
        }

        [Theory]
        [InlineData("/")]
        [InlineData("/index.html")]
        [InlineData("/demo/start?token=x")]
        public async Task The_page_is_checked_for_a_newer_one_every_time(string url)
        {
            using var client = _factory.CreateClient();

            var response = await client.GetAsync(url).ShouldBeAsync(HttpStatusCode.OK);

            Assert.Contains("The UI", await response.Content.ReadAsStringAsync());
            Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());

            // Nothing new: only the headers are sent again.
            using var again = new HttpRequestMessage(HttpMethod.Get, url);
            again.Headers.IfNoneMatch.Add(response.Headers.ETag!);
            var unchanged = await client.SendAsync(again).ShouldBeAsync(HttpStatusCode.NotModified);
            Assert.Equal("no-cache", unchanged.Headers.CacheControl?.ToString());
        }

        [Fact]
        public async Task Its_scripts_are_not_asked_for_again()
        {
            using var client = _factory.CreateClient();

            var response = await client.GetAsync("/assets/index-abc123.js").ShouldBeAsync(HttpStatusCode.OK);

            Assert.Null(response.Headers.CacheControl);
        }
    }
}

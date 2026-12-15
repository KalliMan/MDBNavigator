using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The demo's visits per day. The other demo tests share the app and count too, so every test looks at the
    // difference it makes.
    [Collection(DemoCollection.Name)]
    public class DemoVisitTests
    {
        private readonly DemoAppFixture _fixture;

        public DemoVisitTests(DemoAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_browser_is_one_visitor_however_often_it_opens_the_page()
        {
            var before = await TodayAsync();

            var browser = NewBrowser();
            await OpenPageAsync(browser);
            await OpenPageAsync(browser);
            await OpenPageAsync(NewBrowser());

            var after = await TodayAsync();
            Assert.Equal(3, after.PageOpens - before.PageOpens);
            Assert.Equal(2, after.Visitors - before.Visitors);
        }

        [Fact]
        public async Task The_next_day_has_its_own_row_and_counts_the_browser_again()
        {
            var browser = NewBrowser();
            await OpenPageAsync(browser);
            var firstDay = await TodayAsync();

            _fixture.Clock.Advance(TimeSpan.FromDays(1));
            await OpenPageAsync(browser);

            var days = await DaysAsync();
            Assert.Equal(firstDay, days[1]);
            Assert.Equal(new Day(firstDay.Date.AddDays(1), 1, 1, 0, 0), days[0]);
        }

        [Fact]
        public async Task Programs_that_say_they_are_bots_are_not_counted()
        {
            var before = await TodayAsync();

            await OpenPageAsync("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)");
            await OpenPageAsync(userAgent: null);

            Assert.Equal(before, await TodayAsync());
        }

        [Fact]
        public async Task Sent_links_and_started_sessions_are_counted()
        {
            var before = await TodayAsync();

            using var guest = await _fixture.NewGuestAsync();

            var after = await TodayAsync();
            Assert.Equal(1, after.LinksSent - before.LinksSent);
            Assert.Equal(1, after.DemoStarts - before.DemoStarts);
        }

        [Fact]
        public async Task The_last_30_days_are_listed_with_the_empty_ones()
        {
            var days = await DaysAsync();

            Assert.Equal(30, days.Count);
            Assert.Equal(Enumerable.Range(0, 30).Select(back => days[0].Date.AddDays(-back)), days.Select(d => d.Date));
        }

        [Fact]
        public async Task Only_an_admin_sees_the_counts()
        {
            using var anonymous = _fixture.CreateAnonymousClient();
            using var guest = await _fixture.NewGuestAsync();

            await anonymous.GetAsync("/api/demo/visits").ShouldBeAsync(HttpStatusCode.Unauthorized);
            await guest.Client.GetAsync("/api/demo/visits").ShouldBeAsync(HttpStatusCode.Forbidden);
        }

        private sealed record Day(DateOnly Date, int PageOpens, int Visitors, int LinksSent, int DemoStarts);

        private static string NewBrowser() => $"Mozilla/5.0 (smoke test {Guid.NewGuid():N})";

        private async Task OpenPageAsync(string? userAgent)
        {
            using var client = _fixture.CreateAnonymousClient();
            if (userAgent is not null)
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
            }
            await client.PostAsync("/api/demo/visit", null).ShouldBeAsync(HttpStatusCode.NoContent);
        }

        private async Task<Day> TodayAsync() => (await DaysAsync())[0];

        private async Task<IReadOnlyList<Day>> DaysAsync()
        {
            using var admin = await _fixture.SignInAsAdminAsync();
            var body = await (await admin.Client.GetAsync("/api/demo/visits").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            return [.. body.GetProperty("days").EnumerateArray().Select(ToDay)];
        }

        private static Day ToDay(JsonElement day) => new(
            DateOnly.Parse(day.GetProperty("day").GetString()!, System.Globalization.CultureInfo.InvariantCulture),
            day.GetProperty("pageOpens").GetInt32(), day.GetProperty("visitors").GetInt32(),
            day.GetProperty("linksSent").GetInt32(), day.GetProperty("demoStarts").GetInt32());
    }
}

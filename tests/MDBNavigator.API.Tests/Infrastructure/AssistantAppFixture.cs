using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class AssistantCollection : ICollectionFixture<AssistantAppFixture>
    {
        public const string Name = "API with the AI assistant on";
    }

    // A second app and PostgreSQL with two AI providers set up, whose network is FakeAssistantHandler: the tests never
    // reach a real AI service. A collection of its own, so the other tests see the assistant off, as a server without
    // Assistant:Providers does.
    public sealed class AssistantAppFixture : AppFixture
    {
        public const int RequestsPerUserPerDay = 5;

        public FakeAssistantHandler Handler { get; } = new();

        // The client's cooldown after a 429 runs on this clock; a test moves it forward instead of waiting.
        public TestClock Clock { get; } = new();

        protected override IReadOnlyDictionary<string, string> AppSettings() => new Dictionary<string, string>
        {
            ["Assistant:Providers:0:Name"] = "Primary",
            ["Assistant:Providers:0:BaseUrl"] = $"https://{FakeAssistantHandler.PrimaryHost}/v1",
            ["Assistant:Providers:0:Model"] = "m1",
            ["Assistant:Providers:0:ApiKey"] = "k1",
            ["Assistant:Providers:1:Name"] = "Secondary",
            ["Assistant:Providers:1:BaseUrl"] = $"https://{FakeAssistantHandler.SecondaryHost}/v1",
            ["Assistant:Providers:1:Model"] = "m2",
            ["Assistant:RequestsPerUserPerDay"] = RequestsPerUserPerDay.ToString(),
            // Every test comes from one address.
            ["RateLimiting:AssistantRequestsPerMinute"] = "10000",
        };

        protected override void ConfigureServices(IServiceCollection services)
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddHttpClient(MDBNavigator.Workbench.Infrastructure.Assistant.OpenAiCompatibleAssistantClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => Handler);
        }
    }
}

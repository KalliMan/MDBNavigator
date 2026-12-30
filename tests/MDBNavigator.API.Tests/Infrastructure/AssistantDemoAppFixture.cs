using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // The public demo with the AI assistant on, whose network is FakeAssistantHandler.
    public sealed class AssistantDemoAppFixture : DemoAppFixture
    {
        public const int GuestRequestsPerDay = 2;

        public FakeAssistantHandler Handler { get; } = new();

        protected override IReadOnlyDictionary<string, string> AppSettings() => new Dictionary<string, string>(base.AppSettings())
        {
            ["Assistant:Providers:0:Name"] = "Primary",
            ["Assistant:Providers:0:BaseUrl"] = $"https://{FakeAssistantHandler.PrimaryHost}/v1",
            ["Assistant:Providers:0:Model"] = "m1",
            ["Assistant:Providers:0:ApiKey"] = "k1",
            ["Assistant:GuestRequestsPerDay"] = GuestRequestsPerDay.ToString(),
        };

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddHttpClient(MDBNavigator.Workbench.Infrastructure.Assistant.OpenAiCompatibleAssistantClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => Handler);
        }
    }
}

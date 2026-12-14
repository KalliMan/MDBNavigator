using MDBNavigator.Connections.Contracts;
using MDBNavigator.SharedKernel.UserData;
using MDBNavigator.Workbench.Application;
using MDBNavigator.Workbench.Application.Assistant;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.SavedQueries;
using MDBNavigator.Workbench.Application.TableCopy;
using MDBNavigator.Workbench.Infrastructure.Assistant;
using MDBNavigator.Workbench.Infrastructure.Persistence;
using MDBNavigator.Workbench.Infrastructure.QueryRuns;
using MDBNavigator.Workbench.Infrastructure.SignalR;
using MDBNavigator.Workbench.Infrastructure.TableCopies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json.Serialization;

namespace MDBNavigator.Workbench.Infrastructure
{
    public static class WorkbenchModule
    {
        // appDbConnectionString: the app's SQLite file, resolved by the API (AppDb).
        public static IServiceCollection AddWorkbenchModule(this IServiceCollection services, IConfiguration configuration,
            string appDbConnectionString)
        {
            services.AddWorkbenchApplication();

            services.AddSingleton(
                configuration.GetSection(QueryExecutionOptions.SectionName).Get<QueryExecutionOptions>() ?? new QueryExecutionOptions());
            services.AddSingleton(
                configuration.GetSection(QueryLimitOptions.SectionName).Get<QueryLimitOptions>() ?? new QueryLimitOptions());

            services.AddSingleton<IQueryRunQueue, QueryRunQueue>();
            services.AddSingleton<ICommandExecutionRegistry, CommandExecutionRegistry>();
            services.AddSingleton<RunningQueriesCleanup>();
            services.AddSingleton<IConnectionClosedListener>(sp => sp.GetRequiredService<RunningQueriesCleanup>());
            services.AddSingleton<IUserDataEraser>(sp => sp.GetRequiredService<RunningQueriesCleanup>());
            services.AddScoped<IBatchNotifier, BatchNotifier>();
            services.AddHostedService<QueryRunHostedService>();
            services.AddSingleton<ITableCopyQueue, TableCopyQueue>();
            services.AddScoped<ITableCopyNotifier, TableCopyNotifier>();
            services.AddHostedService<TableCopyHostedService>();

            services.AddDbContext<WorkbenchDbContext>(options => WorkbenchDbContext.Configure(options, appDbConnectionString));
            // Read by GET /health, next to the other modules' checks: each module reports on its own context.
            services.AddHealthChecks().AddDbContextCheck<WorkbenchDbContext>("workbench-db");
            services.AddScoped<ISavedQueryStore, SavedQueryStore>();
            services.AddScoped<IUserDataEraser, WorkbenchUserData>();

            // The AI assistant: off unless Assistant:Providers has a usable entry. A typo in the settings stops startup.
            var assistant = configuration.GetSection(AssistantOptions.SectionName).Get<AssistantOptions>() ?? new AssistantOptions();
            assistant.Validate();
            services.AddSingleton(assistant);
            // No HttpClient timeout: the client times each attempt itself, so its own timeout and the caller's can be told apart.
            // No logging handlers: they log every request's full address at Information, and Cloudflare's contains the account id.
            services.AddHttpClient(OpenAiCompatibleAssistantClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
                .RemoveAllLoggers();
            services.AddSingleton<IAssistantClient, OpenAiCompatibleAssistantClient>();
            services.AddSingleton<IAssistantQuota, InMemoryAssistantQuota>();
            // For the quota's UTC day and the client's cooldowns; tests replace it with a clock they can move.
            services.TryAddSingleton(TimeProvider.System);

            services.AddSignalR()
                .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

            return services;
        }
    }
}

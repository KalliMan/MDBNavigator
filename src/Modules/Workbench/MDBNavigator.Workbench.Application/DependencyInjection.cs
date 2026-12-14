using MDBNavigator.SharedKernel;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.TableCopy;
using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.Workbench.Application
{
    public static class DependencyInjection
    {
        // Handlers, validators, the query run and the table copy. Called by AddWorkbenchModule.
        public static IServiceCollection AddWorkbenchApplication(this IServiceCollection services)
        {
            services.AddHandlersFromAssembly(typeof(DependencyInjection).Assembly);
            services.AddScoped<QueryExecution>();
            services.AddScoped<TableCopyExecution>();
            return services;
        }
    }
}

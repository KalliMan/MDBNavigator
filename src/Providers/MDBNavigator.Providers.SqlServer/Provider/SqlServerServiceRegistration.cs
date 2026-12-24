using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.Providers.SqlServer
{
    public static class SqlServerServiceRegistration
    {
        public static IServiceCollection AddSqlServerProvider(this IServiceCollection services)
        {
            services.AddScoped<IDatabaseProvider, SqlServerProvider>();
            services.AddSingleton<IProviderErrorDescriber, SqlServerErrorDescriber>();
            return services;
        }
    }
}

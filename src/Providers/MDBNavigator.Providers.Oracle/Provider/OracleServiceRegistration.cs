using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.Providers.Oracle
{
    public static class OracleServiceRegistration
    {
        public static IServiceCollection AddOracleProvider(this IServiceCollection services)
        {
            services.AddScoped<IDatabaseProvider, OracleProvider>();
            services.AddSingleton<IProviderErrorDescriber, OracleErrorDescriber>();
            return services;
        }
    }
}

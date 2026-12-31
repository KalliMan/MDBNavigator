using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.Providers.Oracle
{
    public static class OracleServiceRegistration
    {
        // No error describer yet: a failed connect has its own words (OracleDatabaseException), and the rest comes with 2.21c.
        public static IServiceCollection AddOracleProvider(this IServiceCollection services)
        {
            services.AddScoped<IDatabaseProvider, OracleProvider>();
            return services;
        }
    }
}

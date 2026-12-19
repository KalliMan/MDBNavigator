using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.Providers.MySql
{
    public static class MySqlServiceRegistration
    {
        // No error describer yet: an error nobody describes gets the driver's own message (2.10c adds one).
        public static IServiceCollection AddMySqlProvider(this IServiceCollection services)
        {
            services.AddScoped<IDatabaseProvider, MySqlProvider>();
            return services;
        }
    }
}

using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.Providers.MySql
{
    public static class MySqlServiceRegistration
    {
        public static IServiceCollection AddMySqlProvider(this IServiceCollection services)
        {
            services.AddScoped<IDatabaseProvider, MySqlProvider>();
            services.AddSingleton<IProviderErrorDescriber, MySqlErrorDescriber>();
            return services;
        }
    }
}

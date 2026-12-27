using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace MDBNavigator.Providers.MongoDb
{
    public static class MongoServiceRegistration
    {
        public static IServiceCollection AddMongoProvider(this IServiceCollection services)
        {
            services.AddScoped<IDatabaseProvider, MongoProvider>();
            services.AddSingleton<IProviderErrorDescriber, MongoErrorDescriber>();
            return services;
        }
    }
}

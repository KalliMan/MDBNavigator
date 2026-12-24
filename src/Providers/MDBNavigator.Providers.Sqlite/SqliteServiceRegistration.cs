using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MDBNavigator.Providers.Sqlite
{
    public static class SqliteServiceRegistration
    {
        // Registers nothing without a folder: SQLite is then a server type without a provider. appFolder: what a relative
        // Sqlite:Folder starts from. appTables: tables that only the app's own database has together; a file with all of them is
        // never shown (the provider knows nothing of the modules, so the API names them).
        public static IServiceCollection AddSqliteProvider(this IServiceCollection services, SqliteOptions options, string appFolder, IReadOnlyCollection<string> appTables)
        {
            if (!options.Enabled)
            {
                return services;
            }
            options.Validate();
            services.AddSingleton(new SqliteWorkPlaces(options));
            var path = Path.GetFullPath(options.Folder!.Trim(), appFolder);
            services.AddSingleton(sp => new SqliteFolder(path, appTables, sp.GetRequiredService<ILogger<SqliteFolder>>(), options.AllowWrites));
            services.AddScoped<IDatabaseProvider, SqliteProvider>();
            services.AddSingleton<IProviderErrorDescriber>(new SqliteErrorDescriber(options.AllowWrites));
            return services;
        }
    }
}

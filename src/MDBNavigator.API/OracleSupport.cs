#if ORACLE
using MDBNavigator.Providers.Oracle;
#endif

namespace MDBNavigator.API
{
    // Whether this build has Oracle's driver (MDBNavigator.API.csproj, IncludeOracle).
    internal static class OracleSupport
    {
#if ORACLE
        internal const bool IsIncluded = true;
        internal static IServiceCollection AddOracleSupport(this IServiceCollection services) => services.AddOracleProvider();
#else
        internal const bool IsIncluded = false;
        internal static IServiceCollection AddOracleSupport(this IServiceCollection services) => services;
#endif
    }
}

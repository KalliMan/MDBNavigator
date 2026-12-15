using System.Collections.Frozen;

namespace MDBNavigator.Providers.Abstractions
{
    public static class DatabaseFeatures
    {
        // Every feature, for a provider that has them all (PostgreSQL).
        public static IReadOnlySet<DatabaseFeature> All { get; } = Enum.GetValues<DatabaseFeature>().ToFrozenSet();

        // The names the connect result lists, in the enum's order, so the answer is the same every time.
        public static IReadOnlyList<string> NamesOf(IReadOnlySet<DatabaseFeature> features) =>
            Enum.GetValues<DatabaseFeature>().Where(features.Contains).Select(feature => feature.ToString()).ToArray();
    }
}

namespace MDBNavigator.Providers.Abstractions
{
    public static class DatabaseFeatures
    {
        // The names the connect result lists, in the enum's order, so the answer is the same every time.
        public static IReadOnlyList<string> NamesOf(IReadOnlySet<DatabaseFeature> features) =>
            Enum.GetValues<DatabaseFeature>().Where(features.Contains).Select(feature => feature.ToString()).ToArray();
    }
}

namespace MDBNavigator.Providers.Abstractions
{
    // A client part whose feature the provider doesn't declare (DatabaseFeature) was asked anyway. The UI doesn't offer
    // such actions, so only a hand-made request gets here. A NotSupportedException: the API answers 400 with the message,
    // "Not available for MS SQL Server.".
    public class FeatureNotAvailableException : NotSupportedException
    {
        public FeatureNotAvailableException(ServerType serverType, DatabaseFeature feature)
            : base($"Not available for {ServerTypes.NameOf(serverType)}.")
        {
            ServerType = serverType;
            Feature = feature;
        }

        public ServerType ServerType { get; }
        public DatabaseFeature Feature { get; }
    }
}

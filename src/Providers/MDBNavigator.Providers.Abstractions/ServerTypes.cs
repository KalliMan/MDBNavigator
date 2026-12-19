namespace MDBNavigator.Providers.Abstractions
{
    // Maps the server type names used by the API/UI ("PostgreSQL", "MS SQL Server", "MySQL") to ServerType.
    public static class ServerTypes
    {
        private static readonly IReadOnlyDictionary<string, ServerType> ByName = new Dictionary<string, ServerType>
        {
            { "PostgreSQL", ServerType.PostgreSQL },
            { "MS SQL Server", ServerType.MSSQLServer },
            { "MySQL", ServerType.MySQL }
        };

        public static bool TryParse(string? name, out ServerType serverType)
        {
            if (name is not null && ByName.TryGetValue(name, out serverType))
            {
                return true;
            }
            serverType = ServerType.None;
            return false;
        }

        // The API/UI name of a server type ("PostgreSQL", "MS SQL Server", "MySQL"); the enum name for one without a display name.
        public static string NameOf(ServerType serverType)
            => ByName.FirstOrDefault(pair => pair.Value == serverType).Key ?? serverType.ToString();
    }
}

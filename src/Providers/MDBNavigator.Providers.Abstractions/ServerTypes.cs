namespace MDBNavigator.Providers.Abstractions
{
    // Maps the server type names used by the API/UI ("PostgreSQL", "MS SQL Server", "MySQL", "SQLite", "MongoDB",
    // "Oracle") to ServerType.
    public static class ServerTypes
    {
        private static readonly IReadOnlyDictionary<string, ServerType> ByName = new Dictionary<string, ServerType>
        {
            { "PostgreSQL", ServerType.PostgreSQL },
            { "MS SQL Server", ServerType.MSSQLServer },
            { "MySQL", ServerType.MySQL },
            { "SQLite", ServerType.SQLite },
            { "MongoDB", ServerType.MongoDB },
            { "Oracle", ServerType.Oracle }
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

        // False only for SQLite, whose databases are files on the app's own server: no host, port, user or password, nothing to
        // encrypt, and nothing for the connection guard to look at. None is true, so an unknown type gets every check.
        public static bool UsesNetwork(ServerType serverType) => serverType != ServerType.SQLite;

        // Only MongoDB, which runs without users unless its administrator switched them on: the user may be empty there, and the
        // password is then empty too.
        public static bool SignInIsOptional(ServerType serverType) => serverType == ServerType.MongoDB;

        // Only Oracle: the connection's database is the name of a service, and needed. The databases of the tree are the schemas in it.
        // Keep in sync with databaseIsService in the UI's sqlDialect.ts.
        public static bool DatabaseIsService(ServerType serverType) => serverType == ServerType.Oracle;

        // The API/UI name of a server type ("PostgreSQL", "MS SQL Server", "MySQL", "SQLite", "MongoDB", "Oracle"); the enum name for one without a display name.
        public static string NameOf(ServerType serverType)
            => ByName.FirstOrDefault(pair => pair.Value == serverType).Key ?? serverType.ToString();
    }
}

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // Columns for the tests of Edit Data, as SqlServerTableEditor reads them from the catalog.
    internal static class SqlServerEditColumns
    {
        internal static SqlServerEditColumnRow Row(string name, string type, int maxLength = 0, int precision = 0, int scale = 0,
            string? collation = null, bool padded = true, bool identity = false, bool computed = false, bool encrypted = false,
            bool masked = false, int? key = null, bool memory = false, int triggers = 0, int insteadOfTriggers = 0)
            => new()
            {
                Name = name, TypeName = type, BaseTypeName = type, MaxLength = (short)maxLength, Precision = (byte)precision, Scale = (byte)scale,
                Collation = collation, IsAnsiPadded = padded, IsNullable = key is null, IsIdentity = identity, IsComputed = computed,
                IsEncrypted = encrypted, IsMasked = masked, KeyPosition = key, IsMemoryOptimized = memory,
                Triggers = triggers, InsteadOfTriggers = insteadOfTriggers
            };

        internal static SqlServerEditColumn Column(string type, int maxLength = 0, int precision = 0, int scale = 0, bool padded = true)
            => new(Row("c", type, maxLength, precision, scale, collation: "Cyrillic_General_CI_AS", padded: padded));
    }
}

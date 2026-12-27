using System.Text.Json.Serialization;

namespace MDBNavigator.Providers.Abstractions.Schema
{
    public class DbView : DbObjectBase
    {
        // MongoDB: the collection or view it reads, and each stage of its pipeline as text. Null elsewhere, and when the user may not see them.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ViewOn { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? Pipeline { get; set; }
    }
}

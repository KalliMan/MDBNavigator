using MDBNavigator.Providers.Abstractions.ObjectConversion;
using System.Text.Json.Serialization;

namespace MDBNavigator.API.DTOs
{
    // The object to convert and the name it gets on the target. The definition is read by the server, never sent by the browser.
    public record ObjectConversionRequest
    {
        public required string SourceConnectionId { get; init; }
        public required string SourceDatabase { get; init; }
        public required string SourceSchema { get; init; }
        public required string SourceName { get; init; }

        // "Procedure", "Function" or "View".
        [JsonConverter(typeof(JsonStringEnumConverter<ObjectKind>))]
        public required ObjectKind Kind { get; init; }

        public required string TargetConnectionId { get; init; }
        public required string TargetDatabase { get; init; }
        public required string TargetSchema { get; init; }
        public required string TargetName { get; init; }
    }

    public record ConvertObjectRequest : ObjectConversionRequest
    {
        // The user chose to replace what has the name.
        public bool Replace { get; init; }
    }

    public record CreateObjectRequest : ConvertObjectRequest
    {
        // The statement that convert gave, after the user's review. The server checks it again.
        public required string Statement { get; init; }
    }
}

using MDBNavigator.Providers.Abstractions.TableCopy;
using System.Text.Json.Serialization;

namespace MDBNavigator.API.DTOs
{
    // One table copy: where from, where to, and how. The two connections may be the same.
    public record TableCopyRequest : TableCopyReviewRequest
    {
        // Unique per copy; identifies it for cancel and in the hub messages.
        public required string CopyId { get; init; }
    }

    // The same without an id: what a copy to another database type would do.
    public record TableCopyReviewRequest
    {
        public required string SourceConnectionId { get; init; }
        public required string SourceDatabase { get; init; }
        public required string SourceSchema { get; init; }
        public required string SourceTable { get; init; }
        public required string TargetConnectionId { get; init; }
        public required string TargetDatabase { get; init; }
        public required string TargetSchema { get; init; }
        public required string TargetTable { get; init; }

        // "Create" or "Append"; anything else is refused when the body is read.
        [JsonConverter(typeof(JsonStringEnumConverter<TableCopyMode>))]
        public required TableCopyMode Mode { get; init; }
    }
}

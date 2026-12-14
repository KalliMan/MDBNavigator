using System.Text.Json.Serialization;

namespace MDBNavigator.API.Errors
{
    public class ErrorResponse
    {
        public ErrorResponse(int statusCode, string message, string? details = null)
        {
            StatusCode = statusCode;
            Message = message;
            Details = details;
        }

        public int StatusCode { get; set; }
        public string Message { get; set; }
        public string? Details { get; set; }

        // Only for errors a client can act on (today: NotConnected), so every other answer stays as it was.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Code { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ConnectionId { get; set; }
    }
}

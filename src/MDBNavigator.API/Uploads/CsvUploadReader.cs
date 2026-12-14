using MDBNavigator.Workbench.Application.CsvImport;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using System.Text.Json;

namespace MDBNavigator.API.Uploads
{
    // Reads a CSV upload without buffering it: multipart/form-data with the part "options" (JSON) first and the part
    // "file" second. Returns the options and the file part's body, unread, so the handler streams it. Not IFormFile or
    // Request.Form: those read (and spool to disk) the whole body before any action filter runs, so a guest's upload
    // would be read before [RefuseGuests] refuses it.
    internal static class CsvUploadReader
    {
        // Request size limits for [RequestSizeLimit]: the file or sample, the options part and multipart framing.
        public const long SampleRequestBytes = CsvImportLimits.SampleBytes + CsvImportLimits.MaxOptionsBytes + 64 * 1024;
        public const long ImportRequestBytes = (long)CsvImportLimits.MaxFileBytes + CsvImportLimits.MaxOptionsBytes + 64 * 1024;

        private const string NotMultipart = "The request must be multipart/form-data with an options part and then a file part.";

        // Every problem is an ArgumentException without a parameter name: the exception middleware answers 400 with its message.
        public static async Task<(TOptions Options, Stream File)> ReadAsync<TOptions>(HttpRequest request, CancellationToken ct)
        {
            if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
                || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
                || HeaderUtilities.RemoveQuotes(contentType.Boundary).Value is not { Length: > 0 } boundary)
            {
                throw new ArgumentException(NotMultipart);
            }

            try
            {
                var reader = new MultipartReader(boundary, request.Body);

                var optionsSection = await reader.ReadNextSectionAsync(ct);
                if (optionsSection is null || NameOf(optionsSection) != "options")
                {
                    throw new ArgumentException("The first part must be \"options\".");
                }
                var options = await ReadOptionsAsync<TOptions>(optionsSection.Body, ct);

                var fileSection = await reader.ReadNextSectionAsync(ct);
                if (fileSection is null || NameOf(fileSection) != "file")
                {
                    throw new ArgumentException("The second part must be \"file\".");
                }
                return (options, fileSection.Body);
            }
            catch (InvalidDataException)
            {
                // The multipart reader's own limits (a boundary or a header that is too long) and a broken framing.
                throw new ArgumentException(NotMultipart);
            }
        }

        private static string? NameOf(MultipartSection section)
            => ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                ? HeaderUtilities.RemoveQuotes(disposition.Name).Value
                : null;

        // The options are small, JSON, and held in memory; the limit stops a request that makes them the whole body.
        private static async Task<TOptions> ReadOptionsAsync<TOptions>(Stream body, CancellationToken ct)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > CsvImportLimits.MaxOptionsBytes)
                {
                    throw new ArgumentException("The options part is larger than 512 KB.");
                }
                buffer.Write(chunk, 0, read);
            }

            try
            {
                return JsonSerializer.Deserialize<TOptions>(buffer.ToArray(), new JsonSerializerOptions(JsonSerializerDefaults.Web))
                    ?? throw new ArgumentException("The options part is not valid JSON.");
            }
            catch (JsonException)
            {
                throw new ArgumentException("The options part is not valid JSON.");
            }
        }
    }
}

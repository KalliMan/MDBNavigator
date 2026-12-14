using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Workbench.Application.CsvImport;
using System.Text.Json.Serialization;

namespace MDBNavigator.API.DTOs
{
    // The "options" part of a preview upload.
    public class CsvPreviewRequest
    {
        // Only suggests a table name; never logged.
        public string? FileName { get; set; }
        // null: detect it.
        [JsonConverter(typeof(JsonStringEnumConverter<CsvDelimiter>))]
        public CsvDelimiter? Delimiter { get; set; }
        public bool HasHeader { get; set; } = true;
        public bool SampleIsWholeFile { get; set; }
    }

    // The "options" part of a script or import upload.
    public class CsvImportRequest
    {
        public string Database { get; set; } = string.Empty;
        public string Schema { get; set; } = string.Empty;
        public string Table { get; set; } = string.Empty;
        [JsonConverter(typeof(JsonStringEnumConverter<TableImportMode>))]
        public TableImportMode Mode { get; set; }
        [JsonConverter(typeof(JsonStringEnumConverter<CsvDelimiter>))]
        public CsvDelimiter Delimiter { get; set; }
        public bool HasHeader { get; set; } = true;
        public bool EmptyAsNull { get; set; } = true;
        public List<CsvImportColumnRequest> Columns { get; set; } = [];
        // Script only; import ignores it.
        public bool SampleIsWholeFile { get; set; }

        public CsvImportOptions ToOptions() => new(Schema ?? string.Empty, Table ?? string.Empty, Mode, Delimiter, HasHeader, EmptyAsNull,
            (Columns ?? []).Select(c => new CsvImportColumnInput(c.Source, c.Name ?? string.Empty, c.Type)).ToList());
    }

    public class CsvImportColumnRequest
    {
        // The 0-based file column.
        public int Source { get; set; }
        public string Name { get; set; } = string.Empty;
        // Required in Create, ignored in Append.
        [JsonConverter(typeof(JsonStringEnumConverter<ImportColumnType>))]
        public ImportColumnType? Type { get; set; }
    }
}

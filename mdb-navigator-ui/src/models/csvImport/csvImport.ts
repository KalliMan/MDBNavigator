// What /api/csvImport takes and answers (camelCase JSON of the Workbench DTOs).
export type CsvDelimiter = 'Comma' | 'Semicolon' | 'Tab' | 'Pipe';
export type ImportColumnType = 'Text' | 'Integer' | 'BigInt' | 'Numeric' | 'Boolean' | 'Date' | 'Timestamp' | 'TimestampTz' | 'Uuid' | 'Jsonb';
export type TableImportMode = 'Create' | 'Append';

export interface CsvPreviewRequest { fileName: string; delimiter: CsvDelimiter | null; hasHeader: boolean; sampleIsWholeFile: boolean }
// isSafeNumber: whether a 64-bit whole number or a double keeps all that the values say; null when type isn't one for numbers.
export interface CsvPreviewColumn { header: string | null; name: string; type: ImportColumnType; sample: string | null; isSafeNumber?: boolean | null }
export interface CsvPreview {
  delimiter: CsvDelimiter; hasHeader: boolean; suggestedTableName: string;
  columns: CsvPreviewColumn[]; rows: string[][]; rowCount: number; sampleCut: boolean;
}
export interface CsvImportColumn { source: number; name: string; type: ImportColumnType | null }
export interface CsvImportRequest {
  database: string; schema: string; table: string; mode: TableImportMode;
  delimiter: CsvDelimiter; hasHeader: boolean; emptyAsNull: boolean; columns: CsvImportColumn[];
  sampleIsWholeFile: boolean;
}
export interface CsvImportScript { script: string; rowsInScript: number; moreRows: boolean }
// outcomeUnknown: "nothing was written" can't be said: the connection broke while the rows were being saved, or a trigger's rows
// or an unfinished table stayed (MySQL and MariaDB). error says which.
export interface CsvImportResult { imported: boolean; rowsImported: number; error: string | null; line: number | null; outcomeUnknown: boolean }

export type ImportFileKind = 'csv' | 'excel';
// Where the dialog starts: a table (append) or a database's Tables node (create; schema and table null), and which kind of file it takes.
export interface ImportCsvTarget { connectionId: string; databaseName: string; schema: string | null; table: string | null; fileKind: ImportFileKind }

export interface ImportColumnTypeOption { value: ImportColumnType; text: string }

// The type list: PostgreSQL's own names. Another server type's are in its dialect (sqlDialect.ts).
export const IMPORT_COLUMN_TYPES: ImportColumnTypeOption[] = [
  { value: 'Text', text: 'text' }, { value: 'Integer', text: 'integer' }, { value: 'BigInt', text: 'bigint' },
  { value: 'Numeric', text: 'numeric' }, { value: 'Boolean', text: 'boolean' }, { value: 'Date', text: 'date' },
  { value: 'Timestamp', text: 'timestamp' }, { value: 'TimestampTz', text: 'timestamptz' }, { value: 'Uuid', text: 'uuid' },
  { value: 'Jsonb', text: 'jsonb' },
];

import type {
  CsvDelimiter, CsvImportColumn, CsvImportRequest, CsvPreview, CsvPreviewColumn, ImportColumnType, TableImportMode,
} from '../../models/csvImport/csvImport';
import { IMPORT_COLUMN_TYPES } from '../../models/csvImport/csvImport';
import { sqlDialect, type SqlDialect } from '../../models/connect/sqlDialect';
import { NAME_MAX_LENGTH } from '../../models/csvImport/csvImportLimits';
import type { ExcelSource } from '../excel/excelWorkbook';

// What the Import CSV dialog's form holds. Pure helpers, so the rules have unit tests. The schema and table lists reuse
// targetSchemas, defaultSchema and tablesIn from tableCopyForm.
export interface ImportColumnChoice {
  source: number;            // 0-based file column
  include: boolean;          // Create: imported or not
  name: string;              // Create: the new column's name
  type: ImportColumnType;    // Create
  target: string | null;     // Append: the table column, null = skip
}

export interface ImportForm {
  connectionId: string;
  databaseName: string;
  schema: string;
  mode: TableImportMode;
  // The name typed for a new table (Create) and the table picked (Append): each keeps its value when the mode is
  // switched back and forth, as in the Copy Table form.
  newTable: string;
  existingTable: string;
  delimiter: CsvDelimiter;
  hasHeader: boolean;
  emptyAsNull: boolean;
  // One per file column, from the preview.
  columns: ImportColumnChoice[];
}

// The name the server suggests a table name from: a named table's own name; the workbook's file name (without its
// extension) when the workbook has one sheet; otherwise the sheet's name. Always ends with ".csv".
export function excelCsvFileName(workbookFileName: string, source: ExcelSource, sheetCount: number): string {
  const name = source.kind === 'sheet' && sheetCount === 1 ? workbookFileName.replace(/\.[^.]*$/, '') : source.name;
  return `${name}.csv`;
}

// "Sheet: Orders", "Sheet: Old (hidden)", "Table: Sales (on Orders)".
export function excelSourceLabel(source: ExcelSource): string {
  return source.kind === 'table'
    ? `Table: ${source.name} (on ${source.sheetName})`
    : `Sheet: ${source.name}${source.hidden ? ' (hidden)' : ''}`;
}

// The source the dialog picks first: the first sheet that isn't hidden, else the first source.
export function defaultExcelSource(sources: ExcelSource[]): ExcelSource | undefined {
  return sources.find(s => s.kind === 'sheet' && !s.hidden) ?? sources[0];
}

// How the dialog names a file column: its header, or its place when the file has none (or that cell is empty).
export function columnLabel(column: CsvPreviewColumn, index: number): string {
  return column.header ?? `Column ${index + 1}`;
}

// The table column each file column goes into, or null to skip it. A file column takes the table column whose name
// equals its header (exactly, then ignoring case, then equal to its suggested name). A table column is used once: the
// first file column that matches it wins, and a later one that matches only a used column is skipped.
export function defaultTargets(
  fileColumns: { header: string | null; name: string }[],
  tableColumns: string[],
): (string | null)[] {
  const used = new Set<string>();
  const free = (candidate: (t: string) => boolean) => tableColumns.find(t => !used.has(t) && candidate(t)) ?? null;

  return fileColumns.map(column => {
    const header = column.header;
    const match = (header !== null ? free(t => t === header) : null)
      ?? (header !== null ? free(t => t.toLowerCase() === header.toLowerCase()) : null)
      ?? free(t => t === column.name);
    if (match !== null) {
      used.add(match);
    }
    return match;
  });
}

// The type a new column starts with: the guessed one, or what the server type has in its place. SQLite has one type for whole
// numbers and none for dates.
export function startType(column: CsvPreviewColumn, dialect: SqlDialect): ImportColumnType {
  const offered = (type: ImportColumnType) => (dialect.importColumnTypes ?? IMPORT_COLUMN_TYPES).some(o => o.value === type);
  if (dialect.numbersAreDoubles && column.isSafeNumber === false) {
    return 'Text';
  }
  if (offered(column.type)) {
    return column.type;
  }
  return column.type === 'BigInt' && offered('Integer') ? 'Integer' : 'Text';
}

// From a preview: every column included, with the suggested name and the guessed type; the targets from
// defaultTargets (tableColumns is empty while no table is chosen, and every target is then null).
export function initialColumns(preview: CsvPreview, tableColumns: string[], dialect = sqlDialect(null)): ImportColumnChoice[] {
  const targets = defaultTargets(preview.columns, tableColumns);
  return preview.columns.map((column, index) => ({
    source: index,
    include: true,
    name: column.name,
    type: startType(column, dialect),
    target: targets[index],
  }));
}

// Append: the table picked, or the schema's first one. But never another table than the one whose menu opened the dialog
// when that isn't in the list: then none, and the user picks.
export function existingTableOf(picked: string, tables: string[], openedOn: string | null): string {
  return tables.includes(picked) ? picked : picked === openedOn ? '' : (tables[0] ?? '');
}

// The table name the form will import into, for the mode picked. Edge spaces of a typed name are dropped: they are nearly
// always a slip. A picked table has the name it has.
export function targetTableName(form: ImportForm): string {
  return form.mode === 'Create' ? form.newTable.trim() : form.existingTable;
}

// The columns the request lists, in file order. Create: the included ones, with the name and type chosen. Append: the
// ones with a target, named after it (the table's own type applies, so none is sent).
export function importColumns(form: ImportForm): CsvImportColumn[] {
  if (form.mode === 'Create') {
    return form.columns
      .filter(c => c.include)
      .map(c => ({ source: c.source, name: c.name.trim(), type: c.type }));
  }
  return form.columns.flatMap(c => (c.target !== null ? [{ source: c.source, name: c.target, type: null }] : []));
}

// sampleIsWholeFile: the script check and Open as script send only the sample, and the server needs to know whether it
// is all of the file. Import ignores it.
export function toImportRequest(form: ImportForm, sampleIsWholeFile: boolean): CsvImportRequest {
  return {
    database: form.databaseName,
    schema: form.schema,
    table: targetTableName(form),
    mode: form.mode,
    delimiter: form.delimiter,
    hasHeader: form.hasHeader,
    emptyAsNull: form.emptyAsNull,
    columns: importColumns(form),
    sampleIsWholeFile,
  };
}

// What a stopped import left. Stop works only until the whole file is sent, and the server saves nothing before that. But a table
// that can't undo changes keeps what a trigger wrote to it.
export function stoppedText(mode: TableImportMode, dialect: SqlDialect): string {
  if (!dialect.tablesWithoutTransactions) {
    return 'Stopped. Nothing was written.';
  }
  return mode === 'Create' ? "Stopped. The new table wasn't made."
    : 'Stopped. No rows were added. If the table has triggers, what they wrote to tables without transactions (MyISAM) stays.';
}

// Why Import and Open as script are disabled, or null. existingTables: the tables of the picked schema, null while
// unknown (the server checks again). nameMaxLength: the server type's, for a new table and its columns.
export function cannotImportReason(form: ImportForm, existingTables: string[] | null, nameMaxLength = NAME_MAX_LENGTH): string | null {
  if (!form.schema) {
    return 'Choose a schema.';
  }
  const table = targetTableName(form);
  if (form.mode === 'Create') {
    if (table === '') {
      return 'Type a name for the new table.';
    }
    if (table.length > nameMaxLength) {
      return `The table name can be at most ${nameMaxLength} characters.`;
    }
    if (existingTables?.includes(table)) {
      return 'A table with this name already exists. Choose another name, or import into the existing table.';
    }
  } else if (table === '') {
    return 'Choose the table to import into.';
  }

  const columns = importColumns(form);
  if (columns.length === 0) {
    return 'Choose at least one column to import.';
  }

  const names = columns.map(c => c.name);
  const twice = names.find((n, i) => names.indexOf(n) !== i);
  if (form.mode === 'Create') {
    // One check at a time over every column, in the order of the messages, so the first problem named is the same
    // whichever column it is in.
    if (names.some(n => n === '')) {
      return 'Every imported column needs a name.';
    }
    const tooLong = names.find(n => n.length > nameMaxLength);
    if (tooLong !== undefined) {
      return `Column name "${tooLong}" is longer than ${nameMaxLength} characters.`;
    }
    if (twice !== undefined) {
      return `Column name "${twice}" is used twice.`;
    }
  } else if (twice !== undefined) {
    return `Column "${twice}" is chosen for two file columns.`;
  }
  return null;
}

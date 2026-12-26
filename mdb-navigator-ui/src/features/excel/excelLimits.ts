// Uncompressed sizes, in bytes. A part above its limit is refused before and while it is unpacked: the size in the
// zip's directory can lie.
export const MAX_SMALL_PART_BYTES = 16 * 1024 * 1024;      // workbook.xml, the .rels parts, styles.xml, a table part
export const MAX_SHARED_STRINGS_BYTES = 256 * 1024 * 1024; // sharedStrings.xml: its texts are held in memory
export const MAX_SHEET_BYTES = 2 * 1024 * 1024 * 1024;     // one sheet, which is streamed
export const MAX_TABLES = 200;                             // named tables offered
// Excel's own limits, for the export.
export const EXCEL_MAX_ROWS = 1_048_576;
export const EXCEL_MAX_COLUMNS = 16_384;
export const EXCEL_MAX_CELL_CHARS = 32_767;

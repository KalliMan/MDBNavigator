// A workbook that can't be read. The message is for the user and is shown as it is.
export class ExcelFileError extends Error {}

// The messages that more than one place throws.
export const CANT_READ = "This file can't be read as an Excel workbook (.xlsx).";
export const TOO_LARGE = 'This workbook is too large to read here. Save the sheet as CSV and import that.';

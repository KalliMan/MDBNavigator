import { writeZip } from './zipWriter';

// An .xlsx workbook with one sheet, as little of the format as Excel opens without repair: a bold, frozen header row,
// column widths, and cells that are text, numbers, booleans or dates. Text is written as inline strings, never as a
// formula and never through a shared strings part.

export type XlsxColumnKind = 'text' | 'number' | 'boolean' | 'date' | 'dateTime' | 'dateTimeMs';
export type XlsxCell = string | number | boolean | null;   // number: a number or a serial date; null: no cell

export interface XlsxSheet {
  name: string;                       // the sheet's name
  columns: { name: string; kind: XlsxColumnKind; width: number }[];   // width in characters
  rowCount: number;
  // The cells of one row, one per column, already of the column's kind (a string for 'text').
  row: (index: number) => XlsxCell[];
}

export const XLSX_TYPE = 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet';

const ROWS_PER_CHUNK = 500;

// An underscore that would start a "_xHHHH_" once written, to be read back as a character: before a literal one, and
// before "_xHHHH" that a character escaped below follows, since the escape begins with an underscore too.
// The control characters are the point here.
// eslint-disable-next-line no-control-regex
const LOOKS_ESCAPED = /_(?=x[0-9a-fA-F]{4}(?:_|[\x00-\x08\x0B-\x1F\uFFFE\uFFFF]))/g;
// What XML can't hold, and the carriage return: XML holds it, but a reader turns CR and CR LF into LF.
// eslint-disable-next-line no-control-regex
const ESCAPED = /[&<>\x00-\x08\x0B-\x1F\uFFFE\uFFFF]/g;
// With the u flag a surrogate pair is one character, so this finds only the lone ones.
const LONE_SURROGATE = /[\uD800-\uDFFF]/gu;
const XML_ENTITIES: Record<string, string> = { '&': '&amp;', '<': '&lt;', '>': '&gt;' };

// Text as XML content: & < > escaped, characters XML can't hold as _xHHHH_, a literal "_xHHHH_" protected as
// "_x005F_xHHHH_", lone surrogates as U+FFFD.
export function xmlText(text: string): string {
  return text
    .replace(LONE_SURROGATE, '\uFFFD')
    .replace(LOOKS_ESCAPED, '_x005F_')
    .replace(ESCAPED, char => XML_ENTITIES[char] ?? `_x${char.charCodeAt(0).toString(16).toUpperCase().padStart(4, '0')}_`);
}

const xmlAttribute = (text: string) => xmlText(text).replace(/"/g, '&quot;');

// 0 → "A", 26 → "AA".
function columnLetters(index: number): string {
  let letters = '';
  for (let n = index + 1; n > 0; n = Math.floor((n - 1) / 26)) {
    letters = String.fromCharCode(65 + ((n - 1) % 26)) + letters;
  }
  return letters;
}

const DECLARATION = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>';
const MAIN = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main';
const RELATIONSHIPS = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships';
const PACKAGE = 'http://schemas.openxmlformats.org/package/2006';
const CONTENT = 'application/vnd.openxmlformats-officedocument.spreadsheetml';

const CONTENT_TYPES = `<Types xmlns="${PACKAGE}/content-types">`
  + '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
  + '<Default Extension="xml" ContentType="application/xml"/>'
  + `<Override PartName="/xl/workbook.xml" ContentType="${CONTENT}.sheet.main+xml"/>`
  + `<Override PartName="/xl/worksheets/sheet1.xml" ContentType="${CONTENT}.worksheet+xml"/>`
  + `<Override PartName="/xl/styles.xml" ContentType="${CONTENT}.styles+xml"/>`
  + '</Types>';

const ROOT_RELATIONSHIPS = `<Relationships xmlns="${PACKAGE}/relationships">`
  + `<Relationship Id="rId1" Type="${RELATIONSHIPS}/officeDocument" Target="xl/workbook.xml"/>`
  + '</Relationships>';

const WORKBOOK_RELATIONSHIPS = `<Relationships xmlns="${PACKAGE}/relationships">`
  + `<Relationship Id="rId1" Type="${RELATIONSHIPS}/worksheet" Target="worksheets/sheet1.xml"/>`
  + `<Relationship Id="rId2" Type="${RELATIONSHIPS}/styles" Target="styles.xml"/>`
  + '</Relationships>';

// The cell styles, by their index in cellXfs.
const HEADER_STYLE = 1;
const DATE_STYLES: Partial<Record<XlsxColumnKind, number>> = { date: 2, dateTime: 3, dateTimeMs: 4 };

const font = (bold: boolean) => `<font>${bold ? '<b/>' : ''}<sz val="11"/><name val="Calibri"/></font>`;
const style = (formatId: number, fontId: number) =>
  `<xf numFmtId="${formatId}" fontId="${fontId}" fillId="0" borderId="0" xfId="0"`
  + `${formatId ? ' applyNumberFormat="1"' : ''}${fontId ? ' applyFont="1"' : ''}/>`;

const STYLES = `<styleSheet xmlns="${MAIN}">`
  + '<numFmts count="3"><numFmt numFmtId="164" formatCode="yyyy\\-mm\\-dd"/>'
  + '<numFmt numFmtId="165" formatCode="yyyy\\-mm\\-dd\\ hh:mm:ss"/>'
  + '<numFmt numFmtId="166" formatCode="yyyy\\-mm\\-dd\\ hh:mm:ss.000"/></numFmts>'
  + `<fonts count="2">${font(false)}${font(true)}</fonts>`
  // Excel takes the first two fills to be these, whatever the file says.
  + '<fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>'
  + '<borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>'
  + '<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>'
  + `<cellXfs count="5">${style(0, 0)}${style(0, 1)}${style(164, 0)}${style(165, 0)}${style(166, 0)}</cellXfs>`
  + '<cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>'
  + '</styleSheet>';

function textCell(reference: string, text: string, styleIndex?: number): string {
  const styled = styleIndex === undefined ? '' : ` s="${styleIndex}"`;
  return `<c r="${reference}"${styled} t="inlineStr"><is><t xml:space="preserve">${xmlText(text)}</t></is></c>`;
}

// The sheet as encoded chunks of some hundred rows: one string for all of it could pass the engine's limit.
function sheetChunks(sheet: XlsxSheet): Uint8Array[] {
  const encoder = new TextEncoder();
  const letters = sheet.columns.map((_, i) => columnLetters(i));
  const chunks: Uint8Array[] = [];
  const cols = sheet.columns
    .map((column, i) => `<col min="${i + 1}" max="${i + 1}" width="${column.width}" customWidth="1"/>`).join('');
  const header = sheet.columns.map((column, i) => textCell(`${letters[i]}1`, column.name, HEADER_STYLE)).join('');

  let text = `${DECLARATION}<worksheet xmlns="${MAIN}">`
    + '<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>'
    // An empty <cols> is not allowed.
    + `${cols ? `<cols>${cols}</cols>` : ''}<sheetData><row r="1">${header}</row>`;

  for (let index = 0; index < sheet.rowCount; index++) {
    const cells = sheet.row(index);
    const number = index + 2;
    text += `<row r="${number}">`;
    for (let i = 0; i < sheet.columns.length; i++) {
      const value = cells[i];
      if (value === null || value === undefined) {
        continue;
      }
      const reference = `${letters[i]}${number}`;
      if (typeof value === 'string') {
        text += textCell(reference, value);
      } else if (typeof value === 'boolean') {
        text += `<c r="${reference}" t="b"><v>${value ? 1 : 0}</v></c>`;
      } else {
        const dateStyle = DATE_STYLES[sheet.columns[i].kind];
        text += `<c r="${reference}"${dateStyle === undefined ? '' : ` s="${dateStyle}"`}><v>${value}</v></c>`;
      }
    }
    text += '</row>';
    if ((index + 1) % ROWS_PER_CHUNK === 0) {
      chunks.push(encoder.encode(text));
      text = '';
    }
  }
  chunks.push(encoder.encode(`${text}</sheetData></worksheet>`));
  return chunks;
}

export async function writeXlsx(sheet: XlsxSheet, at: Date): Promise<Blob> {
  const encoder = new TextEncoder();
  const part = (name: string, xml: string) => ({ name, chunks: [encoder.encode(DECLARATION + xml)] });
  const workbook = `<workbook xmlns="${MAIN}" xmlns:r="${RELATIONSHIPS}"><bookViews><workbookView/></bookViews>`
    + `<sheets><sheet name="${xmlAttribute(sheet.name)}" sheetId="1" r:id="rId1"/></sheets></workbook>`;

  const zip = await writeZip([
    part('[Content_Types].xml', CONTENT_TYPES),
    part('_rels/.rels', ROOT_RELATIONSHIPS),
    part('xl/workbook.xml', workbook),
    part('xl/_rels/workbook.xml.rels', WORKBOOK_RELATIONSHIPS),
    part('xl/styles.xml', STYLES),
    { name: 'xl/worksheets/sheet1.xml', chunks: sheetChunks(sheet) },
  ], at);
  return zip.slice(0, zip.size, XLSX_TYPE);
}

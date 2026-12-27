import { dateKindOfFormat, type DateKind } from './excelDates';
import { CANT_READ, ExcelFileError } from './excelFileError';
import { MAX_SHARED_STRINGS_BYTES, MAX_SMALL_PART_BYTES, MAX_TABLES } from './excelLimits';
import { readXml, type XmlToken } from './xmlTokens';
import { entryStream, readZipDirectory, type ZipEntry } from './zipReader';

// What an .xlsx workbook holds: its sheets and named tables, and what is needed to read a sheet's cells
// (excelSheetCsv). The parts are found by their relationships, not by their usual names.

export interface ExcelSource {
  key: string;                 // "sheet:<index>" or "table:<index>", unique in the workbook
  kind: 'sheet' | 'table';
  name: string;                // the sheet's name, or the table's displayName
  sheetName: string;           // the sheet it is on (for a sheet: its own name)
  hidden: boolean;             // the sheet is hidden
  // table only
  range?: { firstRow: number; lastRow: number; firstColumn: number; lastColumn: number }; // 1-based, header included, totals row excluded
  hasHeader: boolean;          // table: headerRowCount isn't 0. sheet: true (a guess; the dialog's checkbox changes it)
}

export interface ExcelWorkbook {
  file: Blob;
  sources: ExcelSource[];      // the sheets in workbook order, then the tables in sheet order
  sheetCount: number;
  /** internal to the feature: what excelSheetCsv needs */
  date1904: boolean;
  sharedStrings: string[];
  dateKinds: (DateKind | null)[];            // by cellXfs index
  partOf(source: ExcelSource): ZipEntry;     // the sheet's part
}

interface Relationship { id: string; type: string; target: string }

type Attributes = Record<string, string>;

// "_x000D_" → "\r": Excel writes characters that XML can't hold this way. "_x005F_" is a literal underscore.
export function unescapeExcelText(text: string): string {
  return text.replace(/_x([0-9a-fA-F]{4})_/g, (_match, code: string) => String.fromCharCode(parseInt(code, 16)));
}

// "A" → 1, "AB" → 28; "B3" → { row: 3, column: 2 }. A part that is missing is 0.
export function cellPosition(reference: string): { row: number; column: number } {
  let column = 0;
  let i = 0;
  for (; i < reference.length; i++) {
    const code = reference.charCodeAt(i) & ~32; // upper case
    if (code < 65 || code > 90) {
      break;
    }
    column = column * 26 + (code - 64);
  }
  return { row: Number(reference.slice(i)), column };
}

// A relationship's target as a part's name: relative to the folder of the part that names it, or from the root.
export function resolveTarget(partName: string, target: string): string {
  const segments = target.startsWith('/') ? [] : partName.split('/').slice(0, -1);
  for (const segment of target.split('/')) {
    if (segment === '..') {
      segments.pop();
    } else if (segment !== '' && segment !== '.') {
      segments.push(segment);
    }
  }
  return segments.join('/');
}

function relationshipsPart(partName: string): string {
  const slash = partName.lastIndexOf('/') + 1;
  return `${partName.slice(0, slash)}_rels/${partName.slice(slash)}.rels`;
}

// Walks an XML part, telling each element's parents (the nearest last).
export async function readElements(
  stream: ReadableStream<Uint8Array>,
  handlers: {
    open?: (name: string, attributes: Attributes, parents: string[]) => void;
    close?: (name: string, parents: string[]) => void;
    text?: (text: string, parents: string[]) => void;
  },
  signal?: AbortSignal,
): Promise<void> {
  const parents: string[] = [];
  await readXml(stream, (token: XmlToken) => {
    if (token.kind === 'open') {
      handlers.open?.(token.name, token.attributes, parents);
      if (token.selfClosing) {
        handlers.close?.(token.name, parents);
      } else {
        parents.push(token.name);
      }
    } else if (token.kind === 'close') {
      parents.pop();
      handlers.close?.(token.name, parents);
    } else {
      handlers.text?.(token.text, parents);
    }
  }, signal);
}

// The .xlsb workbook keeps its parts in a binary form.
function refuseBinary(partName: string): string {
  if (partName.toLowerCase().endsWith('.bin')) {
    throw new ExcelFileError('This is a binary workbook (.xlsb). Save it as .xlsx and try again.');
  }
  return partName;
}

export async function openWorkbook(file: Blob, signal?: AbortSignal): Promise<ExcelWorkbook> {
  signal?.throwIfAborted();
  // An old .xls and an encrypted .xlsx are both a "compound file", not a zip.
  const start = new Uint8Array(await file.slice(0, 8).arrayBuffer());
  if (start[0] === 0xd0 && start[1] === 0xcf && start[2] === 0x11 && start[3] === 0xe0) {
    throw new ExcelFileError('This is an old .xls workbook, or one protected with a password. Save it as .xlsx without a password and try again.');
  }
  const directory = await readZipDirectory(file);

  const find = (partName: string) => directory.get(partName.toLowerCase());
  const part = (partName: string) => {
    const entry = find(partName);
    if (!entry) {
      throw new ExcelFileError(CANT_READ);
    }
    return entry;
  };
  const read = (entry: ZipEntry, handlers: Parameters<typeof readElements>[1], maxBytes = MAX_SMALL_PART_BYTES) =>
    readElements(entryStream(file, entry, maxBytes), handlers, signal);

  async function relationships(entry: ZipEntry): Promise<Relationship[]> {
    const list: Relationship[] = [];
    await read(entry, {
      open: (name, a) => {
        if (name === 'Relationship' && a.TargetMode !== 'External') {
          list.push({ id: a.Id ?? '', type: a.Type ?? '', target: a.Target ?? '' });
        }
      },
    });
    return list;
  }

  // Matched by their ending, so that the Strict form's types (purl.oclc.org) work too.
  const ofType = (list: Relationship[], ending: string) => list.filter(r => r.type.endsWith(ending));

  const officeDocument = ofType(await relationships(part('_rels/.rels')), '/officeDocument')[0];
  if (!officeDocument) {
    throw new ExcelFileError(CANT_READ);
  }
  const workbookPart = refuseBinary(resolveTarget('', officeDocument.target));

  let date1904 = false;
  const declared: { name: string; hidden: boolean; relationshipId: string }[] = [];
  await read(part(workbookPart), {
    open: (name, a, parents) => {
      // Only the workbook's own: Excel's extLst holds an x15:workbookPr too.
      if (name === 'workbookPr' && parents.join('/') === 'workbook') {
        date1904 = a.date1904 === '1' || a.date1904 === 'true';
      } else if (name === 'sheet' && parents.join('/') === 'workbook/sheets') {
        declared.push({ name: a.name ?? '', hidden: a.state === 'hidden' || a.state === 'veryHidden', relationshipId: a['r:id'] ?? '' });
      }
    },
  });

  const workbookRelationships = await relationships(part(relationshipsPart(workbookPart)));
  const targetOf = (relationship: Relationship) => refuseBinary(resolveTarget(workbookPart, relationship.target));

  const sheets: { name: string; hidden: boolean; partName: string; entry: ZipEntry }[] = [];
  for (const sheet of declared) {
    const relationship = workbookRelationships.find(r => r.id === sheet.relationshipId);
    if (!relationship) {
      throw new ExcelFileError(CANT_READ);
    }
    // A chart sheet or a macro sheet has no cells to import.
    if (relationship.type.endsWith('/worksheet')) {
      const partName = targetOf(relationship);
      sheets.push({ name: sheet.name, hidden: sheet.hidden, partName, entry: part(partName) });
    }
  }
  if (sheets.length === 0) {
    throw new ExcelFileError('This workbook has no sheets.');
  }

  const dateKinds: (DateKind | null)[] = [];
  const styles = ofType(workbookRelationships, '/styles')[0];
  if (styles) {
    const codes = new Map<number, string>();
    const formatIds: number[] = [];
    await read(part(targetOf(styles)), {
      open: (name, a, parents) => {
        // Both elements also occur elsewhere (dxfs, cellStyleXfs), where they mean other things.
        const parent = parents[parents.length - 1];
        if (name === 'numFmt' && parent === 'numFmts') {
          codes.set(Number(a.numFmtId), a.formatCode ?? '');
        } else if (name === 'xf' && parent === 'cellXfs') {
          formatIds.push(Number(a.numFmtId ?? 0));
        }
      },
    });
    dateKinds.push(...formatIds.map(id => dateKindOfFormat(id, codes.get(id) ?? null)));
  }

  const sharedStrings: string[] = [];
  const strings = ofType(workbookRelationships, '/sharedStrings')[0];
  if (strings) {
    let value = '';
    await read(part(targetOf(strings)), {
      open: name => {
        if (name === 'si') {
          value = '';
        }
      },
      close: name => {
        if (name === 'si') {
          sharedStrings.push(unescapeExcelText(value));
        }
      },
      text: (text, parents) => {
        // rPh is how a word is read (Japanese), not part of the value.
        if (parents[parents.length - 1] === 't' && !parents.includes('rPh')) {
          value += text;
        }
      },
    }, MAX_SHARED_STRINGS_BYTES);
  }

  const sources: ExcelSource[] = sheets.map((sheet, i) => (
    { key: `sheet:${i}`, kind: 'sheet', name: sheet.name, sheetName: sheet.name, hidden: sheet.hidden, hasHeader: true }
  ));
  const parts = new Map<string, ZipEntry>(sheets.map((sheet, i) => [`sheet:${i}`, sheet.entry]));

  let tables = 0;
  for (const sheet of sheets) {
    const sheetRelationships = find(relationshipsPart(sheet.partName));
    if (!sheetRelationships) {
      continue;
    }
    for (const relationship of ofType(await relationships(sheetRelationships), '/table')) {
      if (tables >= MAX_TABLES) {
        break;
      }
      let attributes: Attributes | undefined;
      await read(part(refuseBinary(resolveTarget(sheet.partName, relationship.target))), {
        open: (name, a, parents) => {
          if (name === 'table' && parents.length === 0) {
            attributes = a;
          }
        },
      });
      const [from, to = from] = (attributes?.ref ?? '').split(':');
      const first = cellPosition(from);
      const last = cellPosition(to);
      if (!attributes || !(first.row > 0 && first.column > 0 && last.row >= first.row && last.column >= first.column)) {
        throw new ExcelFileError(CANT_READ);
      }
      const key = `table:${tables++}`;
      sources.push({
        key,
        kind: 'table',
        name: attributes.displayName ?? attributes.name ?? '',
        sheetName: sheet.name,
        hidden: sheet.hidden,
        range: {
          firstRow: first.row,
          lastRow: last.row - Number(attributes.totalsRowCount ?? 0),
          firstColumn: first.column,
          lastColumn: last.column,
        },
        hasHeader: attributes.headerRowCount !== '0',
      });
      parts.set(key, sheet.entry);
    }
  }

  return {
    file,
    sources,
    sheetCount: sheets.length,
    date1904,
    sharedStrings,
    dateKinds,
    partOf: source => parts.get(source.key)!,
  };
}

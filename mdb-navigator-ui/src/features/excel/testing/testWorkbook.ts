import { testZip } from './testZip';

// A workbook written by hand, with only the parts the reader looks at.

export const TRANSITIONAL = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships';
export const STRICT = 'http://purl.oclc.org/ooxml/officeDocument/relationships';

export interface TestSheet {
  name: string;
  data?: string;            // what sheetData holds; without it the sheet has no sheetData
  state?: 'hidden' | 'veryHidden';
  chart?: boolean;          // a chart sheet
  tables?: string[];        // each the attributes of a <table>
}

export interface TestWorkbook {
  sheets: TestSheet[];
  sharedStrings?: string[]; // each what a <si> holds
  cellXfs?: number[];       // the format id of each cell style
  numFmts?: Record<number, string>;
  date1904?: boolean;
  relationships?: string;   // TRANSITIONAL or STRICT
  absoluteTargets?: boolean;
  extra?: Record<string, string>;
}

function relationships(list: { id: string; type: string; target: string }[]): string {
  return `<?xml version="1.0" encoding="UTF-8"?><Relationships>${list
    .map(r => `<Relationship Id="${r.id}" Type="${r.type}" Target="${r.target}"/>`).join('')}</Relationships>`;
}

export function testWorkbook(book: TestWorkbook): Blob {
  const base = book.relationships ?? TRANSITIONAL;
  const path = (name: string) => (book.absoluteTargets ? `/xl/${name}` : name);
  const parts: Record<string, string> = {
    '_rels/.rels': relationships([{ id: 'r1', type: `${base}/officeDocument`, target: 'xl/workbook.xml' }]),
  };
  const workbookRelationships = [
    { id: 'styles', type: `${base}/styles`, target: path('styles.xml') },
    { id: 'strings', type: `${base}/sharedStrings`, target: path('sharedStrings.xml') },
  ];
  let sheetElements = '';
  let tables = 0;

  book.sheets.forEach((sheet, i) => {
    const file = sheet.chart ? `chartsheets/sheet${i + 1}.xml` : `worksheets/sheet${i + 1}.xml`;
    workbookRelationships.push({ id: `rId${i + 1}`, type: `${base}/${sheet.chart ? 'chartsheet' : 'worksheet'}`, target: path(file) });
    sheetElements += `<sheet name="${sheet.name}" sheetId="${i + 1}" ${sheet.state ? `state="${sheet.state}" ` : ''}r:id="rId${i + 1}"/>`;
    const data = sheet.data === undefined ? '' : `<sheetData>${sheet.data}</sheetData>`;
    parts[`xl/${file}`] = `<?xml version="1.0"?><worksheet><dimension ref="A1"/>${data}</worksheet>`;
    if (sheet.tables) {
      parts[`xl/worksheets/_rels/sheet${i + 1}.xml.rels`] = relationships(sheet.tables.map((attributes, t) => {
        tables++;
        parts[`xl/tables/table${tables}.xml`] = `<table ${attributes}><tableColumns/></table>`;
        return { id: `t${t}`, type: `${base}/table`, target: `../tables/table${tables}.xml` };
      }));
    }
  });

  parts['xl/workbook.xml'] = `<?xml version="1.0"?><x:workbook><x:workbookPr${book.date1904 ? ' date1904="1"' : ''}/>`
    + `<x:sheets>${sheetElements}</x:sheets><x:extLst><x:ext><x15:workbookPr/></x:ext></x:extLst></x:workbook>`;
  parts['xl/_rels/workbook.xml.rels'] = relationships(workbookRelationships);
  const numFmts = Object.entries(book.numFmts ?? {}).map(([id, code]) => `<numFmt numFmtId="${id}" formatCode="${code}"/>`).join('');
  parts['xl/styles.xml'] = `<styleSheet><numFmts>${numFmts}</numFmts><cellStyleXfs><xf numFmtId="14"/></cellStyleXfs>`
    + `<cellXfs>${(book.cellXfs ?? [0]).map(id => `<xf numFmtId="${id}"/>`).join('')}</cellXfs>`
    + '<dxfs><dxf><numFmt numFmtId="0" formatCode="yyyy"/></dxf></dxfs></styleSheet>';
  parts['xl/sharedStrings.xml'] = `<sst>${(book.sharedStrings ?? []).map(s => `<si>${s}</si>`).join('')}</sst>`;

  return testZip({ ...parts, ...book.extra });
}

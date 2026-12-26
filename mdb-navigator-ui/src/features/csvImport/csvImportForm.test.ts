import { describe, expect, it } from 'vitest';
import type { CsvPreview, CsvPreviewColumn } from '../../models/csvImport/csvImport';
import { sqlDialect } from '../../models/connect/sqlDialect';
import { ServerType } from '../../types/serverTypeOptions';
import type { ExcelSource } from '../excel/excelWorkbook';
import {
  cannotImportReason, columnLabel, defaultExcelSource, defaultTargets, excelCsvFileName, excelSourceLabel, existingTableOf, importColumns, initialColumns,
  startType, stoppedText, targetTableName, toImportRequest,
  type ImportColumnChoice, type ImportForm,
} from './csvImportForm';

const choice = (overrides: Partial<ImportColumnChoice> = {}): ImportColumnChoice =>
  ({ source: 0, include: true, name: 'id', type: 'Integer', target: null, ...overrides });

const form = (overrides: Partial<ImportForm> = {}): ImportForm => ({
  connectionId: 'c1', databaseName: 'pagila', schema: 'public', mode: 'Create',
  newTable: 'sales', existingTable: 'orders', delimiter: 'Comma', hasHeader: true, emptyAsNull: true,
  columns: [choice(), choice({ source: 1, name: 'name', type: 'Text' })], ...overrides,
});

const column = (header: string | null, name: string): CsvPreviewColumn => ({ header, name, type: 'Text', sample: null });

describe('columnLabel', () => {
  it('is the header, or the place without one', () => {
    expect(columnLabel(column('Order ID', 'order_id'), 0)).toBe('Order ID');
    expect(columnLabel(column(null, 'column_3'), 2)).toBe('Column 3');
  });
});

const source = (overrides: Partial<ExcelSource> = {}): ExcelSource =>
  ({ key: 'sheet:0', kind: 'sheet', name: 'Orders', sheetName: 'Orders', hidden: false, hasHeader: true, ...overrides });
const salesTable = source({ key: 'table:0', kind: 'table', name: 'Sales' });

describe('excelCsvFileName', () => {
  it("is the workbook's name for its only sheet, the sheet's name among several, and a table's own name", () => {
    expect(excelCsvFileName('Report 2024.v2.xlsx', source(), 1)).toBe('Report 2024.v2.csv');
    expect(excelCsvFileName('report', source(), 1)).toBe('report.csv');
    expect(excelCsvFileName('report.xlsx', source(), 2)).toBe('Orders.csv');
    expect(excelCsvFileName('report.xlsx', salesTable, 1)).toBe('Sales.csv');
  });
});

describe('excelSourceLabel', () => {
  it('says what the source is, and where', () => {
    expect(excelSourceLabel(source())).toBe('Sheet: Orders');
    expect(excelSourceLabel(source({ name: 'Old', hidden: true }))).toBe('Sheet: Old (hidden)');
    expect(excelSourceLabel(salesTable)).toBe('Table: Sales (on Orders)');
  });
});

describe('defaultExcelSource', () => {
  it("is the first sheet that isn't hidden, else the first source", () => {
    const hidden = source({ name: 'Old', hidden: true });
    const second = source({ key: 'sheet:1', name: 'New' });

    expect(defaultExcelSource([hidden, second, salesTable])).toBe(second);
    expect(defaultExcelSource([hidden, salesTable])).toBe(hidden);
    expect(defaultExcelSource([])).toBeUndefined();
  });
});

describe('stoppedText', () => {
  it('promises for MySQL only what a trigger cannot break', () => {
    expect(stoppedText('Create', sqlDialect(ServerType.PostgreSQL))).toBe('Stopped. Nothing was written.');
    expect(stoppedText('Append', sqlDialect(ServerType.MSSQLServer))).toBe('Stopped. Nothing was written.');
    expect(stoppedText('Create', sqlDialect(ServerType.MySQL))).toBe("Stopped. The new table wasn't made.");
    expect(stoppedText('Append', sqlDialect(ServerType.MySQL)))
      .toBe('Stopped. No rows were added. If the table has triggers, what they wrote to tables without transactions (MyISAM) stays.');
  });
});

describe('defaultTargets', () => {
  it('matches the header exactly', () => {
    expect(defaultTargets([column('id', 'id'), column('name', 'name')], ['name', 'id'])).toEqual(['id', 'name']);
  });

  it('then ignoring case', () => {
    expect(defaultTargets([column('ID', 'id'), column('Name', 'name')], ['id', 'name'])).toEqual(['id', 'name']);
  });

  it('then by the suggested name', () => {
    expect(defaultTargets([column('Order ID', 'order_id'), column(null, 'column_2')], ['order_id', 'column_2']))
      .toEqual(['order_id', 'column_2']);
  });

  it('prefers an exact match over a case-insensitive one', () => {
    expect(defaultTargets([column('Id', 'id')], ['ID', 'Id'])).toEqual(['Id']);
  });

  it('uses a table column once, for the first file column', () => {
    expect(defaultTargets([column('id', 'id'), column('ID', 'id_2'), column('Id', 'id_3')], ['id', 'other']))
      .toEqual(['id', null, null]);
  });

  it('leaves a column without a match unmapped', () => {
    expect(defaultTargets([column('id', 'id'), column('extra', 'extra')], ['id', 'name'])).toEqual(['id', null]);
    expect(defaultTargets([column('id', 'id')], [])).toEqual([null]);
  });
});

describe('initialColumns', () => {
  const preview: CsvPreview = {
    delimiter: 'Comma', hasHeader: true, suggestedTableName: 'sales',
    columns: [
      { header: 'Order ID', name: 'order_id', type: 'Integer', sample: '1' },
      { header: null, name: 'column_2', type: 'Text', sample: null },
    ],
    rows: [], rowCount: 0, sampleCut: false,
  };

  it('includes every column with the suggested name and type', () => {
    expect(initialColumns(preview, [])).toEqual([
      { source: 0, include: true, name: 'order_id', type: 'Integer', target: null },
      { source: 1, include: true, name: 'column_2', type: 'Text', target: null },
    ]);
  });

  it('maps targets by name', () => {
    expect(initialColumns(preview, ['order_id', 'total']).map(c => c.target)).toEqual(['order_id', null]);
  });
});

describe('startType', () => {
  const guessed = (type: CsvPreviewColumn['type'], isSafeNumber?: boolean | null) => ({ ...column('a', 'a'), type, isSafeNumber });

  it("is the guess, or SQLite's type in its place", () => {
    const sqlite = sqlDialect(ServerType.SQLite);
    const types = (['Text', 'Integer', 'BigInt', 'Numeric', 'Boolean', 'Date', 'Timestamp', 'TimestampTz', 'Uuid'] as const);

    expect(types.map(t => startType(guessed(t), sqlite))).toEqual(['Text', 'Integer', 'Integer', 'Numeric', 'Boolean', 'Text', 'Text', 'Text', 'Text']);
    for (const type of [ServerType.PostgreSQL, ServerType.MSSQLServer, ServerType.MySQL]) {
      expect(types.map(t => startType(guessed(t, false), sqlDialect(type)))).toEqual(types);
    }
  });

  it('is text for SQLite when a number would lose something', () => {
    const sqlite = sqlDialect(ServerType.SQLite);

    expect(startType(guessed('Numeric', false), sqlite)).toBe('Text');
    expect(startType(guessed('BigInt', false), sqlite)).toBe('Text');
    expect(startType(guessed('BigInt', true), sqlite)).toBe('Integer');
    expect(initialColumns({ delimiter: 'Comma', hasHeader: true, suggestedTableName: 't', columns: [guessed('Date', null)], rows: [], rowCount: 0, sampleCut: false }, [], sqlite)[0].type)
      .toBe('Text');
  });
});

describe('targetTableName', () => {
  it('is the name for the mode, trimmed', () => {
    expect(targetTableName(form({ newTable: '  sales ' }))).toBe('sales');
    expect(targetTableName(form({ mode: 'Append', existingTable: 'orders' }))).toBe('orders');
  });

  it('is a picked name as it is: "orders" and "orders " can both be there', () => {
    expect(targetTableName(form({ mode: 'Append', existingTable: ' orders ' }))).toBe(' orders ');
  });
});

describe('importColumns', () => {
  it('Create: the included columns with their names and types', () => {
    const f = form({
      columns: [choice({ name: ' id ' }), choice({ source: 1, include: false }), choice({ source: 2, name: 'n', type: 'Jsonb' })],
    });
    expect(importColumns(f)).toEqual([
      { source: 0, name: 'id', type: 'Integer' },
      { source: 2, name: 'n', type: 'Jsonb' },
    ]);
  });

  it('Append: the columns with a target, with no type', () => {
    const f = form({
      mode: 'Append',
      columns: [choice({ target: 'id' }), choice({ source: 1, target: null }), choice({ source: 2, target: 'total' })],
    });
    expect(importColumns(f)).toEqual([
      { source: 0, name: 'id', type: null },
      { source: 2, name: 'total', type: null },
    ]);
  });
});

describe('toImportRequest', () => {
  it('builds the request of the mode', () => {
    expect(toImportRequest(form({ delimiter: 'Semicolon', hasHeader: false, emptyAsNull: false }), true)).toEqual({
      database: 'pagila', schema: 'public', table: 'sales', mode: 'Create', delimiter: 'Semicolon', hasHeader: false,
      emptyAsNull: false,
      columns: [{ source: 0, name: 'id', type: 'Integer' }, { source: 1, name: 'name', type: 'Text' }],
      sampleIsWholeFile: true,
    });
  });

  it('Append uses the picked table and the targets', () => {
    const request = toImportRequest(
      form({ mode: 'Append', existingTable: 'orders', columns: [choice({ target: 'order_id' })] }), false);
    expect(request.table).toBe('orders');
    expect(request.mode).toBe('Append');
    expect(request.columns).toEqual([{ source: 0, name: 'order_id', type: null }]);
    expect(request.sampleIsWholeFile).toBe(false);
  });
});

describe('existingTableOf', () => {
  it('is the table picked, or the first one of another schema', () => {
    expect(existingTableOf('b', ['a', 'b'], null)).toBe('b');
    expect(existingTableOf('b', ['c', 'd'], null)).toBe('c');
    expect(existingTableOf('', [], null)).toBe('');
  });

  it('is never another table than the one whose menu opened the dialog', () => {
    expect(existingTableOf('orders', ['customers'], 'orders')).toBe('');
    expect(existingTableOf('orders ', ['orders'], 'orders ')).toBe('');
    expect(existingTableOf('customers', ['customers'], 'orders')).toBe('customers');
  });
});

describe('cannotImportReason', () => {
  it('is null for an import that can run', () => {
    expect(cannotImportReason(form(), ['orders'])).toBeNull();
    expect(cannotImportReason(form(), null)).toBeNull();
    expect(cannotImportReason(
      form({ mode: 'Append', columns: [choice({ target: 'id' }), choice({ source: 1, target: 'name' })] }), ['orders'])).toBeNull();
  });

  it('asks for a schema first', () => {
    expect(cannotImportReason(form({ schema: '', newTable: '' }), null)).toBe('Choose a schema.');
  });

  it('asks for a name when creating', () => {
    expect(cannotImportReason(form({ newTable: '  ' }), [])).toBe('Type a name for the new table.');
  });

  it('refuses a table name over the limit', () => {
    expect(cannotImportReason(form({ newTable: 'x'.repeat(64) }), [])).toBe('The table name can be at most 63 characters.');
    expect(cannotImportReason(form({ newTable: 'x'.repeat(63) }), [])).toBeNull();
  });

  it("takes another server type's limit for names", () => {
    const long = 'x'.repeat(128);
    expect(cannotImportReason(form({ newTable: long, columns: [choice({ name: long })] }), [], 128)).toBeNull();
    expect(cannotImportReason(form({ newTable: `${long}x` }), [], 128)).toBe('The table name can be at most 128 characters.');
    expect(cannotImportReason(form({ columns: [choice({ name: `${long}x` })] }), [], 128)).toContain('is longer than 128 characters.');
  });

  it('refuses a new name that exists, but not while the tables are unknown', () => {
    expect(cannotImportReason(form({ newTable: 'orders' }), ['orders']))
      .toBe('A table with this name already exists. Choose another name, or import into the existing table.');
    expect(cannotImportReason(form({ newTable: 'orders' }), null)).toBeNull();
  });

  it('asks for a table when appending', () => {
    expect(cannotImportReason(form({ mode: 'Append', existingTable: '' }), [])).toBe('Choose the table to import into.');
  });

  it('asks for at least one column, in both modes', () => {
    expect(cannotImportReason(form({ columns: [choice({ include: false })] }), []))
      .toBe('Choose at least one column to import.');
    expect(cannotImportReason(form({ mode: 'Append', columns: [choice({ target: null })] }), []))
      .toBe('Choose at least one column to import.');
  });

  it('asks for a name on every imported column', () => {
    expect(cannotImportReason(form({ columns: [choice({ name: ' ' })] }), [])).toBe('Every imported column needs a name.');
    // A column that is not imported may have an empty name.
    expect(cannotImportReason(form({ columns: [choice(), choice({ source: 1, include: false, name: '' })] }), [])).toBeNull();
  });

  it('refuses a column name over the limit', () => {
    const long = 'c'.repeat(64);
    expect(cannotImportReason(form({ columns: [choice({ name: long })] }), []))
      .toBe(`Column name "${long}" is longer than 63 characters.`);
  });

  it('refuses a column name used twice', () => {
    expect(cannotImportReason(form({ columns: [choice({ name: 'a' }), choice({ source: 1, name: 'a' })] }), []))
      .toBe('Column name "a" is used twice.');
    // Names are compared as they will be sent: exactly, after trimming.
    expect(cannotImportReason(form({ columns: [choice({ name: 'a' }), choice({ source: 1, name: 'A' })] }), [])).toBeNull();
  });

  it('refuses a table column chosen twice', () => {
    expect(cannotImportReason(
      form({ mode: 'Append', columns: [choice({ target: 'id' }), choice({ source: 1, target: 'id' })] }), []))
      .toBe('Column "id" is chosen for two file columns.');
  });

  it('reports problems in the order of the messages', () => {
    // An empty name comes before a duplicate that sits earlier in the list.
    expect(cannotImportReason(
      form({ columns: [choice({ name: 'a' }), choice({ source: 1, name: 'a' }), choice({ source: 2, name: '' })] }), []))
      .toBe('Every imported column needs a name.');
    expect(cannotImportReason(form({ schema: '', mode: 'Append', existingTable: '' }), [])).toBe('Choose a schema.');
  });
});

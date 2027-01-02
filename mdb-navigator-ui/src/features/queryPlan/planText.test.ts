import { describe, expect, it } from 'vitest';
import { ASSISTANT_PLAN_MAX_LENGTH } from '../../models/assistant/assistantLimits';
import type { CellValue } from '../../models/databaseCommand/result/cellValue';
import { parsePlanCell } from './parsePlanCell';
import { planText, withoutForeignValues } from './planText';
import type { ParsedPlan } from './queryPlan';

// The plans are cut from what the servers really send, as in the tests of their readers.

function read(format: string, plan: unknown): ParsedPlan {
  const result = parsePlanCell(format, (typeof plan === 'string' ? plan : JSON.stringify(plan)) as CellValue);
  if ('error' in result) {
    throw new Error(result.error);
  }
  return result.plan;
}

const linesOf = (plan: ParsedPlan, sql = '') => planText(plan, sql).split('\n');

describe('withoutForeignValues', () => {
  it.each([
    ['a value MySQL read while it planned', "(f.lang_name = 'TOPSECRET1')", 'where l.id = 1', "(f.lang_name = '?')"],
    ['a number that the SQL has', "(n > '150'::numeric)", 'where n > 150', "(n > '150'::numeric)"],
    ["a number that it doesn't have", "(n > '150'::numeric)", 'where n > 15', "(n > '?'::numeric)"],
    ['a doubled quote', "(a = 'it''s') and (b = 1)", 'where b = 1', "(a = '?') and (b = 1)"],
    ['a doubled quote of the SQL', "(a = 'it''s')", "where a = 'it''s'", "(a = 'it''s')"],
    ['a backslash in a string', String.raw`(a = 'x\\y\z') and (b = 'S')`, '', "(a = '?') and (b = '?')"],
    ['parameters and names with digits', '$0 + #1 + film2.x + Expr1003 + @1', '', '$0 + #1 + film2.x + Expr1003 + @1'],
    ['digits in quoted names', '[film 2].[a] = `a 1` + "b 2"', '', '[film 2].[a] = `a 1` + "b 2"'],
    ['a national string', "[t].[name]=N'x'", '', "[t].[name]=N'?'"],
    ['a hexadecimal number', '[b]=0xFF', '', '[b]=?'],
    ['decimals, exponents and a minus', '(1.50) (5.0000000000000000e-001) (-4) 1.5e30', '', '(?) (?) (-?) ?'],
    ["SQL Server's number with a bare point, and its money", '[n]*(3.)>(9.) AND [m]=($5.0000)', '', '[n]*(?)>(?) AND [m]=(?)'],
    ["Oracle's numbers", '"F"<99.25f AND "N">.375 AND "X">12.5d AND "Y"=3f AND "Z"=1.25e-8d AND "A"*.1234=7', '', '"F"<? AND "N">? AND "X">? AND "Y"=? AND "Z"=? AND "A"*?=?'],
    ["Oracle's short form of a number of the SQL", '"N">.375 AND "M">.5', 'where n > 0.375', '"N">.375 AND "M">?'],
    ["a list of PostgreSQL, which isn't a [name]", "(name = ANY (ARRAY[b, 'SECRET2'::text])) OR (tags[7] = ARRAY[5])", '', "(name = ANY (ARRAY[b, '?'::text])) OR (tags[?] = ARRAY[?])"],
    ['a text in double quotes of the SQL', "(f.rating = 'PG')", 'where rating = "PG"', "(f.rating = 'PG')"],
  ])('%s', (_, text, sql, expected) => {
    expect(withoutForeignValues(text, sql)).toBe(expected);
  });

  // PostgreSQL 17, SQL Server 2022 and MySQL 8.4 write the first one like this; the last two are a cut text and a name.
  it.each([
    String.raw`((path = 'C:\'::text) AND (name = 'SECRET'::text))`,
    String.raw`[t].[path]='C:\' AND [t].[name]=N'SECRET'`,
    String.raw`((path = 'C:\'::text) AND (p = 'D:\'::text) AND (q = '5" x'::text) AND (name = 'SECRET'::text) AND (r = '6"'::text))`,
    "(a = 'x') AND (name = 'SECR",
    "(t.it's = 'SECRET')",
  ])('lets everything go from the first quote on when one has no partner: %s', text => {
    const masked = withoutForeignValues(text, '');

    expect(masked).not.toMatch(/SECR/);
    expect(masked).toMatch(/'\?'…$/);
  });

  // MySQL 8.4: the stored value is p' SECRET 'q.
  it('takes everything between the first and the last quote where values are written with their own quotes', () => {
    const text = "Filter: ((u.id > 5) and (u.`path` = 'p' SECRET 'q') and (u.id < 9))";

    expect(withoutForeignValues(text, '... id > 5', true)).toBe("Filter: ((u.id > 5) and (u.`path` = '?') and (u.id < ?))");
    expect(withoutForeignValues("(a = ''SECRET'')", "where b <> ''", true)).toBe("(a = '?')");
    expect(withoutForeignValues("(a = 'x') and (b = 'y')", "where a = 'x' and b = 'y'", true)).toBe("(a = 'x') and (b = 'y')");
  });

  it('copes with a long SQL', () => {
    const sql = `insert into t values ('${'x'.repeat(1_000_000)}')`;

    expect(withoutForeignValues("(a = 'S')", sql)).toBe("(a = '?')");
  });
});

describe('planText: PostgreSQL', () => {
  const scan = {
    'Node Type': 'Seq Scan', 'Relation Name': 'rental', Alias: 'r', 'Total Cost': 90, 'Plan Rows': 120, Output: ['r.secret'],
    Filter: "((status = 'open'::text) AND (kind = 'SECRET'::text))",
  };

  it('writes a measured plan: a line for each step, its numbers, the listed details', () => {
    const plan = read('json', [{
      Plan: {
        'Node Type': 'Limit', 'Total Cost': 100, 'Plan Rows': 10, 'Actual Rows': 10, 'Actual Loops': 1, 'Actual Total Time': 501.1,
        Plans: [{
          'Node Type': 'Hash Join', 'Join Type': 'Inner', 'Total Cost': 99, 'Plan Rows': 5462, 'Actual Rows': 5462, 'Actual Loops': 1,
          'Actual Total Time': 501.1, 'Hash Cond': '(r.film_id = f.film_id)',
          Plans: [
            { ...scan, 'Actual Rows': 160440, 'Actual Loops': 1, 'Actual Total Time': 498, 'Rows Removed by Filter': 40112, 'Rows Removed by Index Recheck': 0 },
            { 'Node Type': 'Seq Scan', 'Relation Name': 'film', Alias: 'f', 'Subplan Name': 'InitPlan 1', 'Total Cost': 1, 'Plan Rows': 5, 'Actual Rows': 0, 'Actual Loops': 0, 'Actual Total Time': 0 },
          ],
        }],
      },
      'Planning Time': 0.4,
      'Execution Time': 512.3,
      Triggers: [{ 'Trigger Name': 'audit', Relation: 'film', Time: 12, Calls: 3000 }, { 'Trigger Name': 'other', Time: 1, Calls: 1 }],
    }]);

    expect(linesOf(plan, "select ... where status = 'open'")).toEqual([
      'PostgreSQL, measured, planning 0.4 ms, execution 512.3 ms',
      'Limit | rows 10 -> 10 | loops 1 | own 0 ms (0 %)',
      '  Hash Join | rows 5,462 -> 5,462 | loops 1 | own 3.1 ms (1 %) | Hash Cond: (r.film_id = f.film_id)',
      "    Seq Scan on rental r | rows 120 -> 160,440 | loops 1 | own 498 ms (99 %) | off by 1,337x | Filter: ((status = 'open'::text) AND (kind = '?'::text)) | Rows Removed by Filter: 40,112",
      '    Seq Scan on film f (InitPlan 1) | never run',
      'Trigger audit on film: 12 ms, 3,000 calls',
      'Trigger other: 1 ms, 1 calls',
    ]);
  });

  it('writes an estimated plan without times', () => {
    expect(linesOf(read('json', [{ Plan: scan }]))).toEqual([
      'PostgreSQL, estimated, not run, total cost 90',
      "Seq Scan on rental r | rows 120 | own cost 90 (100 %) | Filter: ((status = '?'::text) AND (kind = '?'::text))",
    ]);
  });

  it('replaces values before it cuts a detail, and keeps a value with line breaks on one line', () => {
    const long = read('json', [{ Plan: { ...scan, Filter: `${'(a = b) AND '.repeat(24)}(name = 'SECRET${'x'.repeat(100)}')` } }]);
    const broken = read('json', [{ Plan: { ...scan, Filter: "(a = 'x\n\n  y')" } }]);

    expect(planText(long, '')).not.toContain('SECRET');
    expect(linesOf(read('json', [{ Plan: { ...scan, Filter: 'a'.repeat(400) } }]))[1]).toMatch(/Filter: a{300}…$/);
    expect(linesOf(broken, "where a = 'x\n\n  y'")[1]).toMatch(/Filter: \(a = 'x y'\)$/);
  });
});

describe('planText: the other servers', () => {
  const NAMESPACE = 'xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Version="1.564"';
  const showplan = (statements: string) => `<ShowPlanXML ${NAMESPACE}><BatchSequence><Batch><Statements>${statements}</Statements></Batch></BatchSequence></ShowPlanXML>`;
  const scan = (more: string, threads = '') =>
    `<RelOp PhysicalOp="Table Scan" LogicalOp="Table Scan" EstimateRows="20" EstimatedTotalSubtreeCost="4.5" EstimatedRowsRead="1000">${threads}<TableScan>` +
    `<Object Schema="[dbo]" Table="[film]" Alias="[f]"></Object><Predicate><ScalarOperator ScalarString="${more}"></ScalarOperator></Predicate></TableScan></RelOp>`;

  it('SQL Server, estimated: the missing index and the warning, but no parameters and no statement text among the details', () => {
    const plan = read('xml', showplan('<StmtSimple StatementText="select * from film f where a = 7"><QueryPlan>' +
      '<Warnings NoJoinPredicate="true"></Warnings><MissingIndexes><MissingIndexGroup Impact="68.7"><MissingIndex Schema="[dbo]" Table="[film 2]">' +
      '<ColumnGroup Usage="EQUALITY"><Column Name="[a]"></Column></ColumnGroup></MissingIndex></MissingIndexGroup></MissingIndexes>' +
      `<ParameterList><ColumnReference Column="@p" ParameterRuntimeValue="'SECRET'"></ColumnReference></ParameterList>${
        scan('[lab].[dbo].[film].[a] as [f].[a]=(7) AND [f].[m]&lt;($5.0000) AND [f].[b]=N&apos;SECRET&apos;')}</QueryPlan></StmtSimple>`));

    expect(plan.root.details.some(([key]) => key === 'Parameter @p')).toBe(true);
    expect(linesOf(plan, 'select * from film f where a = 7')).toEqual([
      'SQL Server, estimated, not run, total cost 4.5',
      'select * from film f where a = 7 | Warning: No join predicate | Missing index (impact 69 %): CREATE INDEX [new_index] ON [dbo].[film 2] ([a]);',
      "  Table Scan on film f | rows 20 | own cost 4.5 (100 %) | Predicate: [lab].[dbo].[film].[a] as [f].[a]=(7) AND [f].[m]<(?) AND [f].[b]=N'?' | EstimatedRowsRead: 1,000",
    ]);
  });

  it('SQL Server, measured', () => {
    const threads = '<RunTimeInformation><RunTimeCountersPerThread Thread="0" ActualRows="600" ActualRowsRead="1000" ActualExecutions="1" ActualElapsedms="8"></RunTimeCountersPerThread></RunTimeInformation>';
    const plan = read('xml', showplan(`<StmtSimple StatementText="select 1"><QueryPlan><QueryTimeStats ElapsedTime="9"></QueryTimeStats>${scan('[a]=(1)', threads)}</QueryPlan></StmtSimple>`));

    expect(linesOf(plan, 'select 1')).toEqual([
      'SQL Server, measured, execution 9 ms',
      'select 1',
      '  Table Scan on film f | rows 20 -> 600 | loops 1 | own 8 ms (100 %) | off by 30x | Predicate: [a]=(1) | ActualRowsRead: 1,000 | EstimatedRowsRead: 1,000',
    ]);
  });

  it("SQL Server: a procedure's statement loses its comments, whose quotes have no partner, and its values", () => {
    const statement = (text: string) => read('xml', showplan(`<StmtSimple StatementText="${text}"><QueryPlan>${scan('[a]=[b]')}</QueryPlan></StmtSimple>`));

    expect(linesOf(statement("select * from t /* don&apos;t */ where a = &apos;SECRET&apos; and b = 5"))[1]).toBe("select * from t where a = '?' and b = ?");
    expect(linesOf(statement(`select * from t /* don&apos;t */ where ${'x = y and '.repeat(7)} a = &apos;SECRET&apos;`))[1]).not.toMatch(/SEC/);
    expect(linesOf(statement('select 2 as a&#xa;-- don&apos;t&#xa;from t'), 'select 2')[1]).toBe('select 2 as a');
  });

  it("MySQL, estimated: the conditions in the labels, and the table's name where the label has only the alias", () => {
    const table = { operation: 'Table scan on f', table_name: 'film', estimated_rows: 1000, estimated_total_cost: 103, query: 'SECRET' };
    const plan = read('mysql-json', {
      operation: 'Limit: 5 row(s)', inputs: [
        { operation: "Filter: ((f.rating = 'PG') and (f.lang_name = 'p' SECRET 'q'))", estimated_rows: 200.00000298, estimated_total_cost: 103, inputs: [table] },
        { ...table, operation: 'Table scan on film', heading: 'Select #2 (subquery in condition)' },
      ],
    });

    expect(linesOf(plan, "where f.rating = 'PG' limit 5")).toEqual([
      'MySQL, estimated, not run, total cost 206',
      'Limit: 5 row(s) | own cost 0 (0 %)',
      "  Filter: ((f.rating = '?')) | rows 200 | own cost 0 (0 %)",
      '    Table scan on f | rows 1,000 | own cost 103 (50 %) | table_name: film',
      '  Table scan on film (Select #2 (subquery in condition)) | rows 1,000 | own cost 103 (50 %)',
    ]);
  });

  it('MySQL, measured: a step without an estimate', () => {
    const plan = read('mysql-json', { operation: 'Sort: f.title', actual_rows: 5, actual_loops: 1, actual_last_row_ms: 3.5 });

    expect(linesOf(plan)).toEqual(['MySQL, measured, execution 3.5 ms', 'Sort: f.title | actual rows 5 | loops 1 | own 3.5 ms (100 %)']);
  });

  it('MariaDB, estimated and measured', () => {
    const table = {
      table_name: 'payment', access_type: 'ref', possible_keys: ['idx_1', 'idx_2'], key: 'idx_1', used_key_parts: ['customer_id'], rows: 1, cost: 2,
      attached_condition: "payment.amount > 10 and payment.note = 'p'' SECRET ''q'", filtered: 100,
    };
    const estimated = read('mariadb-json', { query_block: { select_id: 1, cost: 2, nested_loop: [{ table }] } });
    const measured = read('mariadb-json', {
      query_optimization: { r_total_time_ms: 0.1 },
      query_block: {
        select_id: 1, cost: 2, r_loops: 1, r_total_time_ms: 15,
        nested_loop: [{ table: { ...table, r_loops: 599, r_rows: 24.5, r_table_time_ms: 14, r_other_time_ms: 1, r_filtered: 12.5 } }],
      },
    });

    const details = "possible_keys: idx_1, idx_2 | key: idx_1 | used_key_parts: customer_id | attached_condition: payment.amount > 10 and payment.note = '?'";
    expect(linesOf(estimated, 'where amount > 10')).toEqual([
      'MariaDB, estimated, not run, total cost 2',
      'Select #1 | own cost 0 (0 %)',
      `  Index lookup on payment using idx_1 | rows 1 | own cost 2 (100 %) | ${details}`,
    ]);
    expect(linesOf(measured, 'where amount > 10')).toEqual([
      'MariaDB, measured, planning 0.1 ms, execution 15 ms',
      'Select #1 | loops 1 | own 0 ms (0 %)',
      `  Index lookup on payment using idx_1 | rows 1 -> 24.5 | loops 599 | own 15 ms (100 %) | off by 25x | ${details} | r_filtered: 12.5`,
    ]);
  });

  it("Oracle, estimated and measured: conditions without foreign values, names with digits as they are", () => {
    const scan = {
      id: 1, parent: 0, operation: 'TABLE ACCESS', options: 'FULL', owner: 'SAKILA', object: 'Film 2', alias: '"F"@"SEL$1"', cost: 176, rows: 20,
      filter: `("F"."RATING"='PG' AND "F"."NOTE"='O''Brien, SECRET' AND "F"."MADE">TO_DATE(' 2020-01-02 00:00:00', 'syyyy-mm-dd hh24:mi:ss'))`,
    };
    const estimated = read('oracle-json', { notes: { dynamic_sampling: '2' }, steps: [{ id: 0, operation: 'SELECT STATEMENT', cost: 176, rows: 20 }, scan] });
    const measured = read('oracle-json', { elapsedMs: 700, steps: [
      { id: 0, operation: 'SELECT STATEMENT', starts: 1, actualRows: 600, elapsedMs: 8, buffers: 629 },
      { ...scan, filter: undefined, starts: 1, actualRows: 600, elapsedMs: 8, buffers: 629, reads: 12 },
    ] });

    expect(linesOf(estimated, "where rating = 'PG'")).toEqual([
      'Oracle, estimated, not run, total cost 176',
      'SELECT STATEMENT | rows 20 | own cost 0 (0 %) | Dynamic sampling: 2',
      `  TABLE ACCESS FULL on Film 2 F | rows 20 | own cost 176 (100 %) | Filter: ("F"."RATING"='PG' AND "F"."NOTE"='?' AND "F"."MADE">TO_DATE('?', '?'))`,
    ]);
    expect(linesOf(measured)).toEqual([
      'Oracle, measured, execution 700 ms',
      'SELECT STATEMENT [692 ms in no step] | actual rows 600 | loops 1 | own 0 ms (0 %)',
      '  TABLE ACCESS FULL on Film 2 F | rows 20 -> 600 | loops 1 | own 8 ms (100 %) | off by 30x | Disk reads: 12',
    ]);
  });

  // As Oracle 23 writes a view's JSON conditions: the path again in a comment, its texts in double quotes, which name things elsewhere.
  it("Oracle: no value out of the comment of a JSON condition", () => {
    const filter = `"N"='/* kept' AND JSON_EXISTS2("J" /*+ LOB_BY_VALUE */  FORMAT OSON , '$.p?(@.a == "Jane SECRET")' /* json_path_str\t$.p?(@.a.string() == "Jane SECRET *\\/ MORE")  */  FALSE ON ERROR)=1`;
    const result = parsePlanCell('oracle-json', JSON.stringify({ steps: [{ id: 0, operation: 'SELECT STATEMENT', cost: 3, filter }] }));
    if ('error' in result) {
      throw new Error(result.error);
    }

    const sent = planText(result.plan, "select * from v where n = '/* kept'");

    expect(sent).not.toContain('SECRET');
    expect(sent).toContain(`Filter: "N"='/* kept' AND JSON_EXISTS2("J" FORMAT OSON , '?' FALSE ON ERROR)=?`);
  });

  it("SQLite: steps and marks only, and no value out of a column's name", () => {
    const steps = ['SCAN film', "SEARCH c USING AUTOMATIC COVERING INDEX (coalesce(name,'SECRET')=?)", 'SCAN 3-ROW VALUES CLAUSE', 'SEARCH a USING INDEX ix_2 (id=? AND x>?)'];

    expect(linesOf(read('sqlite-json', steps.map((detail, index) => ({ id: index + 1, parent: 0, detail }))))).toEqual([
      'SQLite, steps only, not run',
      'Query plan',
      '  SCAN film [full scan]',
      "  SEARCH c USING AUTOMATIC COVERING INDEX (coalesce(name,'?')=?) [automatic index]",
      '  SCAN 3-ROW VALUES CLAUSE',
      '  SEARCH a USING INDEX ix_2 (id=? AND x>?)',
    ]);
  });
});

describe('planText: a plan that is too long', () => {
  // Under the Append: cheap scans of cost 1 each, and expensive ones, all with a filter.
  const plan = (cheap: number, expensive: number, filter = 40) => {
    const child = (name: string, cost: number) => ({
      'Node Type': 'Seq Scan', 'Relation Name': name, Alias: name, 'Total Cost': cost, 'Plan Rows': 1, Filter: `(${'a'.repeat(filter)})`,
    });
    const children = [...Array.from({ length: cheap }, (_, i) => child(`cheap${i}`, 1)), ...Array.from({ length: expensive }, (_, i) => child(`dear${i}`, cheap * 10 + 10))];
    const total = children.reduce((sum, node) => sum + node['Total Cost'], 0);
    return read('json', [{ Plan: { 'Node Type': 'Append', 'Total Cost': total, 'Plan Rows': 1, Plans: children } }]);
  };

  it('is whole when it fits', () => {
    const text = planText(plan(50, 1), '');

    expect(text.match(/Filter/g)).toHaveLength(51);
  });

  it('first loses the details of the cheap steps', () => {
    const text = planText(plan(120, 1), '');

    expect(text.split('\n')).toHaveLength(123);
    expect(text.match(/Filter/g)).toHaveLength(1);
    expect(text).not.toContain('Only the expensive');
    expect(text.length).toBeLessThanOrEqual(ASSISTANT_PLAN_MAX_LENGTH);
  });

  it('then the cheap steps, but not those above an expensive one', () => {
    const lines = linesOf(plan(500, 1));

    expect(lines).toHaveLength(4);
    expect(lines[1]).toBe('Only the expensive steps are shown.');
    expect(lines[2]).toMatch(/^Append /);
    expect(lines[3]).toMatch(/^ {2}Seq Scan on dear0 .* Filter: /);
  });

  it('and at last its end, at the end of a line', () => {
    // Each far off its estimate, so all of them count.
    const child = (i: number) => ({
      'Node Type': 'Seq Scan', 'Relation Name': `t${i}`, 'Total Cost': 1, 'Plan Rows': 1, 'Actual Rows': 100, 'Actual Loops': 1, 'Actual Total Time': 1, Filter: 'a'.repeat(200),
    });
    const text = planText(read('json', [{
      Plan: { 'Node Type': 'Append', 'Total Cost': 100, 'Plan Rows': 1, 'Actual Rows': 1, 'Actual Loops': 1, 'Actual Total Time': 100, Plans: Array.from({ length: 100 }, (_, i) => child(i)) },
    }]), '');
    const lines = text.split('\n');

    expect(text.length).toBeLessThanOrEqual(ASSISTANT_PLAN_MAX_LENGTH);
    expect(text.length).toBeGreaterThan(ASSISTANT_PLAN_MAX_LENGTH - 400);
    expect(lines[1]).toBe('Only the expensive steps are shown.');
    expect(lines[lines.length - 1]).toBe('The plan is cut here.');
    expect(lines[lines.length - 2]).toMatch(/Filter: a{200}$/);
  });

  it("isn't too long because of one label: MySQL's holds the whole condition", () => {
    const list = Array.from({ length: 5000 }, (_, i) => i).join(',');
    const text = planText(read('mysql-json', { operation: `Filter: (f.id in (${list}))`, estimated_rows: 1, estimated_total_cost: 1 }), `in (${list})`);

    expect(text).toMatch(/^MySQL, .*\nFilter: \(f\.id in \(0,1,2,.*… \| rows 1 \| own cost 1 \(100 %\)$/);
  });
});

import { describe, expect, it } from 'vitest';
import type { ParsedPlan, PlanNode } from './queryPlan';
import { visiblePlanRows } from './queryPlan';
import { parseSqlitePlan } from './sqlitePlan';

// Plans as SQLite 3.54 gives them, as [parent, detail]; the ids are the places in the list, from 1.
function planOf(...steps: [number, string][]): ParsedPlan {
  const result = parseSqlitePlan(JSON.stringify(steps.map(([parent, detail], index) => ({ id: index + 1, parent, detail }))));
  if (!('plan' in result)) {
    throw new Error(result.error);
  }
  return result.plan;
}

const rows = (plan: ParsedPlan) => visiblePlanRows(plan.root, new Set()).slice(1);
const marks = (plan: ParsedPlan) => rows(plan).map(node => node.marks?.map(mark => mark.text).join() ?? '');
const only = (detail: string): PlanNode => rows(planOf([0, detail]))[0];
const meaning = (node: PlanNode) => node.details.find(([key]) => key === 'What it does')?.[1];

describe('parseSqlitePlan', () => {
  it('puts the steps below one row for the statement', () => {
    const plan = planOf([0, 'CO-ROUTINE vg'], [1, 'SCAN film USING COVERING INDEX ix_lang'], [0, 'SCAN vg'], [0, 'USE TEMP B-TREE FOR ORDER BY']);

    expect(plan).toMatchObject({ server: 'SQLite', format: 'Text', analyzed: false, stepsOnly: true, triggers: [] });
    expect(plan.root).toMatchObject({ id: '0', depth: 0, label: 'Query plan', group: true });
    expect(rows(plan).map(node => [node.id, node.depth, node.label])).toEqual([
      ['0.0', 1, 'CO-ROUTINE vg'],
      ['0.0.0', 2, 'SCAN film USING COVERING INDEX ix_lang'],
      ['0.1', 1, 'SCAN vg'],
      ['0.2', 1, 'USE TEMP B-TREE FOR ORDER BY'],
    ]);
    expect(plan.json).toBe([
      'QUERY PLAN',
      '|--CO-ROUTINE vg',
      '|  `--SCAN film USING COVERING INDEX ix_lang',
      '|--SCAN vg',
      '`--USE TEMP B-TREE FOR ORDER BY',
    ].join('\n'));
  });

  it.each([
    ['SCAN film', 'full scan'],
    ['SCAN l LEFT-JOIN', 'full scan'],
    ['SCAN film USING INDEX ix_lang', 'full index scan'],
    ['SCAN film USING COVERING INDEX ix_lang', 'full index scan'],
    ['SEARCH l USING AUTOMATIC COVERING INDEX (id=?) LEFT-JOIN', 'automatic index'],
    ['SEARCH film USING AUTOMATIC PARTIAL COVERING INDEX (title=?)', 'automatic index'],
    ['USE TEMP B-TREE FOR ORDER BY', 'temporary sort'],
    ['USE TEMP B-TREE FOR GROUP BY', 'temporary sort'],
    ['USE TEMP B-TREE FOR LAST TERM OF ORDER BY', 'temporary sort'],
    ['USE TEMP B-TREE FOR LAST 2 TERMS OF ORDER BY', 'temporary sort'],
    ['USE TEMP B-TREE FOR group_concat(ORDER BY)', 'temporary sort'],
    ['USE TEMP B-TREE FOR DISTINCT', 'temporary list'],
    ['USE TEMP B-TREE FOR count(DISTINCT)', 'temporary list'],
  ])('marks %s', (detail, mark) => {
    const node = only(detail);

    expect(node.label).toBe(detail);
    expect(node.marks?.map(m => m.text)).toEqual([mark]);
    expect(meaning(node)).toBe(node.marks?.[0].title);
  });

  it.each([
    ['SCAN CONSTANT ROW', 'reads no table'],
    ['SCAN 3-ROW VALUES CLAUSE', 'reads no table'],
    ['SCAN ft VIRTUAL TABLE INDEX 0:M1', 'virtual table'],
    ['SCAN (subquery-2)', 'subquery'],
    ['SEARCH film USING INTEGER PRIMARY KEY (rowid=?)', 'primary key'],
    ['SEARCH fa EXISTS USING PRIMARY KEY (film_id=?)', 'primary key'],
    ['SEARCH film USING INDEX ix_lang (language_id=?)', 'fetches them from the table'],
    ['SEARCH film USING COVERING INDEX ix_lang (language_id=?)', "itself isn't read"],
    ['SEARCH film USING COVERING INDEX ix_lang_title', 'smallest or the largest'],
    ['SEARCH film', 'smallest or the largest'],
    ['MULTI-INDEX OR', 'OR'],
    ['BLOOM FILTER ON l (id=?)', 'small filter'],
    ['CORRELATED SCALAR SUBQUERY 1', 'run again'],
    ['SCALAR SUBQUERY 1', 'runs once'],
    ['REUSE LIST SUBQUERY 1', 'again'],
    ['USING ROWID SEARCH ON TABLE actor FOR IN-OPERATOR', 'IN'],
    ['MATERIALIZE x', 'made first'],
    ['LEFT', 'One of the two queries'],
    ['LEFT-MOST SUBQUERY', 'first of the queries'],
    ['UNION ALL', 'next of the queries'],
    ['-- TRIGGER tr', 'trigger'],
    ['-- FOREIGN KEY ACTION', 'ON DELETE'],
  ])('explains %s without a mark', (detail, words) => {
    const node = only(detail);

    expect(node.marks).toBeUndefined();
    expect(meaning(node)).toContain(words);
  });

  it('shows a text that it does not know as it is', () => {
    const node = only('TELEPORT film USING WORMHOLE');

    expect(node).toMatchObject({ label: 'TELEPORT film USING WORMHOLE', details: [] });
    expect(node.marks).toBeUndefined();
  });

  it("doesn't take the rows of a subquery or a WITH query for a table's", () => {
    expect(marks(planOf([0, 'MATERIALIZE x'], [1, 'SCAN film'], [0, 'SCAN x'], [0, 'SCAN film']))).toEqual(['', 'full scan', '', 'full scan']);
    expect(marks(planOf([0, 'CO-ROUTINE r'], [1, 'SETUP'], [2, 'SCAN CONSTANT ROW'], [1, 'RECURSIVE STEP'], [4, 'SCAN r'], [0, 'SCAN r LEFT-JOIN'])))
      .toEqual(['', '', '', '', '', '']);
  });

  it('marks a table that has the name of a subquery', () => {
    // Inside the subquery the name is the table's, and a trigger doesn't know the statement's names.
    expect(marks(planOf([0, 'CO-ROUTINE child'], [1, 'SCAN child'], [0, 'SCAN child']))).toEqual(['', 'full scan', '']);
    expect(marks(planOf([0, 'CO-ROUTINE big'], [0, 'SCAN big'], [0, '-- TRIGGER t'], [3, 'SCAN big']))).toEqual(['', '', '', 'full scan']);
    expect(marks(planOf([0, '-- TRIGGER t'], [1, 'CO-ROUTINE x'], [2, 'SCAN y'], [1, 'SCAN x']))).toEqual(['', '', 'full scan', '']);
  });

  // The plans that SQLite 3.54 gives for these statements.
  it("takes each SCAN's name from the subquery next to it", () => {
    // select * from (select lang, count(*) n from film group by lang) t union all select * from actor t
    expect(marks(planOf(
      [0, 'COMPOUND QUERY'], [1, 'LEFT-MOST SUBQUERY'], [2, 'CO-ROUTINE t'], [3, 'SCAN film'], [3, 'USE TEMP B-TREE FOR GROUP BY'], [2, 'SCAN t'],
      [1, 'UNION ALL'], [7, 'SCAN t'],
    ))).toEqual(['', '', '', 'full scan', 'temporary sort', '', '', 'full scan']);
    // select * from v where n > (select avg(n) from v), v being a view with GROUP BY: every "SCAN v" reads a subquery.
    expect(marks(planOf(
      [0, 'CO-ROUTINE v'], [1, 'SCAN film'], [1, 'USE TEMP B-TREE FOR GROUP BY'], [1, 'SCALAR SUBQUERY 1'],
      [4, 'CO-ROUTINE v'], [5, 'SCAN film'], [5, 'USE TEMP B-TREE FOR GROUP BY'], [4, 'SCAN v'],
      [0, 'SCAN v'], [0, 'SCALAR SUBQUERY 1'],
      [10, 'CO-ROUTINE v'], [11, 'SCAN film'], [11, 'USE TEMP B-TREE FOR GROUP BY'], [10, 'SCAN v'],
    ))).toEqual(['', 'full scan', 'temporary sort', '', '', 'full scan', 'temporary sort', '', '', '', '', 'full scan', 'temporary sort', '']);
  });

  it('says that a scan in a change can be the search of a foreign key', () => {
    expect(meaning(only('SCAN copy'))).toContain("an index on the foreign key's columns saves it");
  });

  it('reads a name with a line break', () => {
    expect(marks(planOf([0, 'SCAN we\nird USING INDEX ix'], [0, 'SEARCH we\nird USING AUTOMATIC COVERING INDEX (id=?)']))).toEqual(['full index scan', 'automatic index']);
    expect(meaning(only('SEARCH we\nird USING INTEGER PRIMARY KEY (rowid=?)'))).toContain('primary key');
    expect(marks(planOf([0, 'MATERIALIZE a\nb'], [1, 'SCAN film'], [0, 'SCAN a\nb']))).toEqual(['', 'full scan', '']);
  });

  it('says so when there are no steps', () => {
    const plan = planOf();

    expect(plan.root).toMatchObject({ label: 'No steps', children: [], group: true });
    expect(plan.root.details[0][1]).toContain('INSERT with VALUES');
    expect(plan.json).toBe('QUERY PLAN');
  });

  it('puts a step without its parent at the top', () => {
    expect(rows(planOf([7, 'SCAN film']))[0].id).toBe('0.0');
    // Its own parent, or in a circle: never sent, and must not hang the browser.
    expect(rows(planOf([1, 'SCAN film'], [3, 'SCAN a'], [2, 'SCAN b'])).map(node => node.id)).toEqual(['0.0', '0.1', '0.1.0']);
  });

  it.each(['{"Plan": {}}', '[{"id": 1}]', '[1]', '[null]', 'null'])("doesn't read %s", cell => {
    expect(parseSqlitePlan(cell)).toEqual({ error: "The plan couldn't be read: unexpected format." });
  });

  it("says when it isn't JSON", () => {
    expect(parseSqlitePlan('[{')).toMatchObject({ error: expect.stringContaining("The plan couldn't be read:") as string });
  });
});

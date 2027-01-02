import { describe, expect, it } from 'vitest';
import { parseOraclePlan } from './oraclePlan';
import type { ParsedPlan, PlanNode } from './queryPlan';

// The numbers are those of plans that Oracle XE 21 and Free 23 really sent, shortened.

type Step = Record<string, unknown>;

const step = (id: number, parent: number | null, operation: string, more: Step = {}): Step => ({ id, ...(parent === null ? {} : { parent }), operation, ...more });

// starts, rows of all starts, ms and buffers, as the server sends them.
const ran = (starts: number, actualRows: number, elapsedMs: number, buffers: number, more: Step = {}): Step => ({ starts, actualRows, elapsedMs, buffers, ...more });

function read(steps: Step[], more: Step = {}): ParsedPlan {
  const result = parseOraclePlan(JSON.stringify({ ...more, steps }));
  if ('error' in result) {
    throw new Error(result.error);
  }
  return result.plan;
}

function all(plan: ParsedPlan): PlanNode[] {
  const nodes: PlanNode[] = [];
  const visit = (node: PlanNode) => { nodes.push(node); node.children.forEach(visit); };
  visit(plan.root);
  return nodes;
}

const own = (plan: ParsedPlan) => all(plan).map(node => Math.round((node.ownMs ?? 0) * 1000) / 1000);

describe('parseOraclePlan', () => {
  const join = [
    step(0, null, 'SELECT STATEMENT', { cost: 7, rows: 49 }),
    step(1, 0, 'HASH JOIN', { cost: 7, rows: 49, access: '"L"."ID"="F"."LANG_ID"' }),
    step(2, 1, 'TABLE ACCESS', { options: 'FULL', owner: 'PLAIN', object: 'LANG', alias: '"L"@"SEL$1"', objectType: 'TABLE', cost: 3, rows: 10 }),
    step(3, 1, 'TABLE ACCESS', { options: 'BY INDEX ROWID BATCHED', object: 'FILM', alias: '"FILM"@"SEL$1"', cost: 3, rows: 49, partitionStart: '1', partitionStop: '4' }),
  ];

  it('builds the tree of an estimated plan, with costs and no times', () => {
    const plan = read(join, { notes: { dynamic_sampling: '2', has_plsql: 'yes' } });

    expect([plan.server, plan.format, plan.analyzed, plan.totalCost, plan.executionMs]).toEqual(['Oracle', 'JSON', false, 7, null]);
    expect(all(plan).map(node => [node.id, node.label, node.ownCost, node.estimatedRows])).toEqual([
      ['0', 'SELECT STATEMENT', 0, 49],
      ['0.0', 'HASH JOIN', 1, 49],
      ['0.0.0', 'TABLE ACCESS FULL on LANG L', 3, 10],
      ['0.0.1', 'TABLE ACCESS BY INDEX ROWID BATCHED on FILM', 3, 49],
    ]);
    expect(plan.root.details).toEqual([['Cost', '7'], ['Expected rows', '49'], ['Dynamic sampling', '2'], ['Calls PL/SQL', 'yes']]);
    expect(all(plan)[1].details).toContainEqual(['Access', '"L"."ID"="F"."LANG_ID"']);
    expect(all(plan)[3].details).toContainEqual(['Partitions', '1 to 4']);
    expect(all(plan).every(node => node.ownMs === null && node.loops === null && !node.neverExecuted && !node.marks)).toBe(true);
  });

  it("takes the cost of the steps below for a step that has none", () => {
    const plan = read([step(0, null, 'SELECT STATEMENT', { cost: 5 }), step(1, 0, 'SORT', { options: 'AGGREGATE' }), step(2, 1, 'TABLE ACCESS', { cost: 5 })]);

    expect(all(plan).map(node => [node.totalCost, node.ownCost])).toEqual([[5, 0], [5, 0], [5, 5]]);
  });

  it('measures: rows per start, the time of a step without that of the steps below, and steps that never ran', () => {
    const plan = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 40, 10, 60)),
      step(1, 0, 'NESTED LOOPS', { rows: 40, ...ran(1, 40, 9.5, 60) }),
      step(2, 1, 'TABLE ACCESS', { rows: 4, ...ran(1, 4, 1, 10) }),
      step(3, 1, 'INDEX', { rows: 1, ...ran(4, 40, 8, 50) }),
      step(4, 1, 'INDEX', { rows: 1, ...ran(0, 0, 0, 0) }),
    ], { elapsedMs: 11 });

    expect(plan.analyzed).toBe(true);
    expect(plan.executionMs).toBe(11);
    expect(own(plan)).toEqual([0.5, 0.5, 1, 8, 0]);
    expect(all(plan)[3]).toMatchObject({ actualRows: 10, loops: 4, level: 'high', misestimate: { factor: 10, direction: 'under' } });
    expect(all(plan)[4]).toMatchObject({ actualRows: null, loops: 0, neverExecuted: true, misestimate: null });
  });

  // select * from (select name, (select count(*) ...) n from lang) order by n: the subquery is beside the view that runs it.
  const subquery = [
    step(0, null, 'SELECT STATEMENT', ran(1, 10, 27.2, 6297)),
    step(1, 0, 'SORT', { options: 'ORDER BY', ...ran(1, 10, 27.165, 6297) }),
    step(2, 1, 'SORT', { options: 'AGGREGATE', ...ran(10, 10, 26.764, 6290) }),
    step(3, 2, 'TABLE ACCESS', { options: 'FULL', object: 'FILM', ...ran(10, 20000, 26, 6290) }),
    step(4, 1, 'VIEW', ran(1, 10, 26.839, 6292)),
    step(5, 4, 'TABLE ACCESS', { options: 'FULL', object: 'LANG', ...ran(1, 10, 0.05, 2) }),
  ];

  it("doesn't count the time of a select list's subquery twice", () => {
    const plan = read(subquery, { elapsedMs: 30 });

    expect(own(plan)).toEqual([0.035, 0.326, 0.764, 26, 0.025, 0.05]);
    expect(own(plan).reduce((total, ms) => total + ms, 0)).toBeCloseTo(27.2);
  });

  it('finds the step that ran the subquery in an earlier branch of a UNION ALL, and in another subquery', () => {
    const union = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 20, 17.4, 6300)),
      step(1, 0, 'UNION-ALL', ran(1, 20, 17.4, 6300)),
      step(2, 1, 'SORT', { options: 'AGGREGATE', ...ran(10, 10, 17, 6290) }),
      step(3, 1, 'VIEW', ran(1, 10, 17.2, 6292)),
      step(4, 3, 'SORT', { options: 'ORDER BY', ...ran(1, 10, 17.15, 6292) }),
      step(5, 4, 'TABLE ACCESS', { object: 'LANG', ...ran(1, 10, 0.05, 2) }),
      step(6, 1, 'TABLE ACCESS', { object: 'LANG', ...ran(1, 10, 0.1, 8) }),
    ], { elapsedMs: 18 });
    // The inner one is listed first, beside the one that runs it.
    const nested = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 10, 91.6, 9002)),
      step(1, 0, 'SORT', { options: 'AGGREGATE', ...ran(1000, 1000, 50, 5000) }),
      step(2, 0, 'SORT', { options: 'AGGREGATE', ...ran(10, 10, 91, 9000) }),
      step(3, 2, 'TABLE ACCESS', { object: 'FILM', ...ran(10, 1000, 40, 4000) }),
      step(4, 0, 'SORT', { options: 'ORDER BY', ...ran(1, 10, 91.6, 9002) }),
      step(5, 4, 'TABLE ACCESS', { object: 'LANG', ...ran(1, 10, 0.5, 2) }),
    ], { elapsedMs: 92 });

    expect(own(union)).toEqual([0, 0.1, 17, 0.05, 0.1, 0.05, 0.1]);
    expect(own(nested)).toEqual([0, 50, 1, 40, 0.1, 0.5]);
  });

  it('compares rows with what Oracle expected: for all partitions or values together, but per row of a nested loop', () => {
    const plan = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 100000, 9, 90)),
      step(1, 0, 'PARTITION RANGE', { options: 'ALL', rows: 100000, ...ran(1, 100000, 9, 90) }),
      step(2, 1, 'NESTED LOOPS', { rows: 100000, ...ran(31, 100000, 9, 90) }),
      step(3, 2, 'TABLE ACCESS', { rows: 50000, ...ran(31, 50000, 4, 40) }),
      step(4, 2, 'INLIST ITERATOR', { rows: 2, ...ran(50000, 100000, 4, 40) }),
      step(5, 4, 'INDEX', { rows: 2, ...ran(150000, 100000, 4, 40) }),
    ], { elapsedMs: 9 });

    expect(all(plan).map(node => node.actualRows)).toEqual([100000, 100000, 100000, 50000, 2, 2]);
    expect(all(plan).every(node => node.misestimate === null)).toBe(true);
  });

  it('counts the rows of a subquery below a table or an index per start, also below a partition step', () => {
    const plan = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 29971, 410, 180258)),
      step(1, 0, 'PARTITION RANGE', { options: 'ITERATOR', rows: 1538, ...ran(1, 29971, 410, 180258) }),
      step(2, 1, 'TABLE ACCESS', { options: 'FULL', rows: 1538, ...ran(3, 29971, 410, 180258) }),
      step(3, 2, 'SORT', { options: 'AGGREGATE', rows: 1, ...ran(30000, 30000, 390, 180000) }),
      step(4, 3, 'TABLE ACCESS', { options: 'FULL', rows: 10, ...ran(30000, 300000, 370, 180000) }),
    ], { elapsedMs: 429 });
    // The index that a table is read through stays with the table.
    const through = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 3000, 9, 90)),
      step(1, 0, 'PARTITION RANGE', { options: 'ALL', rows: 3000, ...ran(1, 3000, 9, 90) }),
      step(2, 1, 'TABLE ACCESS', { options: 'BY LOCAL INDEX ROWID', rows: 3000, ...ran(3, 3000, 9, 90) }),
      step(3, 2, 'INDEX', { options: 'RANGE SCAN', rows: 3000, ...ran(3, 3000, 4, 40) }),
      step(4, 3, 'SORT', { options: 'AGGREGATE', rows: 1, ...ran(3000, 3000, 1, 10) }),
    ], { elapsedMs: 9 });

    expect(all(plan).map(node => node.actualRows)).toEqual([29971, 29971, 29971, 1, 10]);
    expect(all(plan).slice(3).every(node => node.misestimate === null)).toBe(true);
    expect(all(through).map(node => node.actualRows)).toEqual([3000, 3000, 3000, 3000, 1]);
  });

  it("doesn't judge the second input of a merge join, whose rows Oracle counts again and again", () => {
    const plan = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 100, 9, 90)),
      step(1, 0, 'MERGE JOIN', { rows: 100, ...ran(1, 100, 9, 90) }),
      step(2, 1, 'SORT', { options: 'JOIN', rows: 20000, ...ran(1, 20000, 4, 40) }),
      step(3, 1, 'SORT', { options: 'JOIN', rows: 1000, ...ran(20000, 100000, 4, 40) }),
    ], { elapsedMs: 9 });

    expect(all(plan)[3]).toMatchObject({ actualRows: 100000, loops: 20000, misestimate: null });
  });

  it("gives a statement that Oracle didn't measure, as for MINUS, the numbers of the step below it", () => {
    const plan = read([
      step(0, null, 'SELECT STATEMENT', ran(0, 0, 0, 0)),
      step(1, 0, 'MINUS', { options: 'HASH', ...ran(1, 19990, 8, 90) }),
    ], { elapsedMs: 9 });

    expect(plan.root).toMatchObject({ neverExecuted: false, loops: 1, actualRows: 19990, ownMs: 0 });
  });

  // Oracle doesn't count the subquery on CATEGORY (4 buffers) in the steps above. Taken off first, it would take the room of the other one.
  it('looks at the largest subquery first, and stops when no buffers are too many', () => {
    const uncounted = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 1000, 5.93, 218)),
      step(1, 0, 'SORT', { options: 'AGGREGATE', ...ran(8, 8, 0.355, 4) }),
      step(2, 1, 'INDEX', { options: 'UNIQUE SCAN', ...ran(8, 7, 0.347, 4) }),
      step(3, 0, 'SORT', { options: 'AGGREGATE', ...ran(1000, 1000, 4.233, 166) }),
      step(4, 3, 'INDEX', { options: 'RANGE SCAN', ...ran(1000, 4581, 3.769, 166) }),
      step(5, 0, 'VIEW', ran(1, 1000, 5.93, 218)),
      step(6, 5, 'SORT', { options: 'ORDER BY', ...ran(1, 1000, 5.868, 218) }),
      step(7, 6, 'TABLE ACCESS', { options: 'FULL', object: 'FILM', ...ran(1, 1000, 1.063, 52) }),
    ], { elapsedMs: 11 });
    // A join's first input stands where a subquery would, but no buffers are too many once the real one is taken off.
    const join = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 1000, 3.679, 224)),
      step(1, 0, 'SORT', { options: 'ORDER BY', ...ran(1, 1000, 3.679, 224) }),
      step(2, 1, 'HASH JOIN', { options: 'RIGHT OUTER', ...ran(1, 1000, 3.325, 224) }),
      step(3, 2, 'TABLE ACCESS', { options: 'FULL', object: 'CATEGORY', ...ran(1, 16, 0.673, 6) }),
      step(4, 2, 'SORT', { options: 'AGGREGATE', ...ran(1000, 1000, 1.39, 166) }),
      step(5, 4, 'INDEX', { options: 'RANGE SCAN', ...ran(1000, 4581, 0.987, 166) }),
      step(6, 2, 'VIEW', ran(1, 1000, 2.164, 218)),
      step(7, 6, 'TABLE ACCESS', { options: 'FULL', object: 'FILM', ...ran(1, 1000, 0.475, 52) }),
    ], { elapsedMs: 9 });
    // The small one is listed first, and the sort would have room for it.
    const small = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 39, 21.692, 667)),
      step(1, 0, 'SORT', { options: 'AGGREGATE', ...ran(2, 2, 4.316, 78) }),
      step(2, 1, 'INDEX', { options: 'FAST FULL SCAN', ...ran(2, 320, 4.281, 78) }),
      step(3, 0, 'SORT', { options: 'AGGREGATE', ...ran(39, 39, 21.068, 663) }),
      step(4, 3, 'INDEX', { options: 'FAST FULL SCAN', ...ran(39, 2566, 20.948, 663) }),
      step(5, 0, 'VIEW', ran(1, 39, 21.692, 667)),
      step(6, 5, 'SORT', { options: 'ORDER BY', ...ran(1, 39, 21.684, 667) }),
      step(7, 6, 'TABLE ACCESS', { options: 'BY INDEX ROWID BATCHED', object: 'FILM', ...ran(1, 39, 0.54, 4) }),
      step(8, 7, 'INDEX', { options: 'RANGE SCAN', ...ran(1, 39, 0.498, 2) }),
    ], { elapsedMs: 30 });

    expect(own(uncounted)).toEqual([0, 0.008, 0.347, 0.464, 3.769, 0.062, 0.572, 1.063]);
    expect(own(join)).toEqual([0, 0.354, 0.488, 0.673, 0.403, 0.987, 0.299, 0.475]);
    expect(own(small)).toEqual([0, 0.035, 4.281, 0.12, 20.948, 0.008, 0.076, 0.042, 0.498]);
  });

  // The sort ran the outer subquery, and is itself the one that ran the inner one: what was taken off a step counts for it again.
  it('takes a subquery of a subquery off the step that ran it', () => {
    const plan = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 10, 10, 100)),
      step(1, 0, 'SORT', { options: 'AGGREGATE', ...ran(10, 10, 1, 10) }),
      step(2, 0, 'SORT', { options: 'AGGREGATE', ...ran(10, 10, 6, 60) }),
      step(3, 2, 'TABLE ACCESS', { object: 'FILM', ...ran(10, 20, 5.5, 60) }),
      step(4, 0, 'SORT', { options: 'ORDER BY', ...ran(1, 10, 10, 100) }),
      step(5, 4, 'TABLE ACCESS', { object: 'LANG', ...ran(1, 10, 3, 30) }),
    ], { elapsedMs: 10 });

    expect(own(plan).reduce((total, ms) => total + ms, 0)).toBeCloseTo(10);
    expect(own(plan)[4]).toBe(0);
  });

  it('leaves the times alone where the step that ran the subquery is not certain', () => {
    // The root doesn't count it at all, and the step beside it reads a table itself.
    const plan = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 10, 0.144, 2)),
      step(1, 0, 'SORT', { options: 'AGGREGATE', ...ran(10, 10, 1.265, 70) }),
      step(2, 0, 'TABLE ACCESS', { options: 'FULL', ...ran(1, 10, 2, 629) }),
    ], { elapsedMs: 3 });

    expect(own(plan)).toEqual([0, 1.265, 2]);
  });

  it('says so when most of the time is in no step', () => {
    const steps = [step(0, null, 'SELECT STATEMENT', ran(1, 10, 0.068, 2)), step(1, 0, 'TABLE ACCESS', ran(1, 10, 0.068, 2))];

    expect(read(steps, { elapsedMs: 619 }).root.marks?.map(mark => mark.text)).toEqual(['619 ms in no step']);
    expect(read(steps, { elapsedMs: 5 }).root.marks).toBeUndefined();
  });

  it("doesn't call a parallel query's steps never run", () => {
    const plan = read([
      step(0, null, 'SELECT STATEMENT', ran(1, 10, 20, 5)),
      step(1, 0, 'PX COORDINATOR', ran(1, 10, 20, 5)),
      step(2, 1, 'PX SEND', { options: 'QC (RANDOM)', rows: 10, distribution: 'QC (RAND)', ...ran(0, 0, 0, 0) }),
    ], { elapsedMs: 100 });

    expect(plan.root.marks?.map(mark => mark.text)).toEqual(['parallel']);
    expect(all(plan)[2]).toMatchObject({ loops: null, neverExecuted: false, actualRows: null });
  });

  it('refuses what it cannot read', () => {
    const error = (cell: string) => { const result = parseOraclePlan(cell); return 'error' in result ? result.error : 'a plan'; };

    expect(error('{')).toMatch(/^The plan couldn't be read: /);
    expect(error('{"steps": [{"id": 0}]}')).toBe("The plan couldn't be read: unexpected format.");
    expect(error('{"steps": []}')).toBe("The plan couldn't be read: it has no steps.");
    expect(error(JSON.stringify({ steps: [step(0, null, 'A'), step(1, 7, 'B')] }))).toBe("The plan couldn't be read: a step has no place in it.");
  });
});

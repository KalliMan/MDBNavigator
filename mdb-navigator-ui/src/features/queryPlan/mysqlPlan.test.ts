import { describe, expect, it } from 'vitest';
import { parseMySqlPlan } from './mysqlPlan';
import { visiblePlanRows } from './queryPlan';
import type { ParsedPlan, PlanNode } from './queryPlan';

// Cut from what MySQL 8.4 sends for EXPLAIN FORMAT=JSON and EXPLAIN ANALYZE FORMAT=JSON with explain_json_format_version = 2
// (Sakila): the keys the reader uses and a few details; the numbers are the server's.

type Raw = Record<string, unknown>;

const scanF: Raw = {
  operation: 'Table scan on f', table_name: 'film', access_type: 'table', estimated_rows: 1000, estimated_total_cost: 103,
};
const lookupFa: Raw = {
  operation: 'Covering index lookup on fa using idx_fk_film_id (film_id=f.film_id)', table_name: 'film_actor',
  estimated_rows: 5.478435516357422, estimated_total_cost: 0.25437846937049347,
};
const join = (...inputs: Raw[]): Raw => ({
  operation: 'Nested loop inner join', estimated_rows: 1095.6871195984945, estimated_total_cost: 262.8965630404193, inputs,
});
const filter = (input: Raw): Raw => ({
  operation: "Filter: (f.rating = 'PG')", estimated_rows: 200.00000298023224, estimated_total_cost: 103, inputs: [input],
});

// SELECT f.title, count(*) FROM film f JOIN film_actor fa ... WHERE f.rating = 'PG' GROUP BY f.title ORDER BY 2 DESC LIMIT 5.
// Sort and Limit have no cost of their own.
const estimated = {
  query: "/* select#1 */ select `f`.`title` AS `title`,count(0) AS `count(*)` from `sakila`.`film` `f` join ...",
  operation: 'Limit: 5 row(s)', query_type: 'select', limit: 5,
  inputs: [{ operation: 'Sort: count(*) DESC, limit input to 5 row(s) per chunk', inputs: [join(filter(scanF), lookupFa)] }],
};

const measured = (raw: Raw, rows: number | null, loops: number | null, lastRowMs: number | null): Raw =>
  ({ ...raw, actual_rows: rows, actual_loops: loops, actual_last_row_ms: lastRowMs, actual_first_row_ms: lastRowMs });

const analyzed = {
  ...measured({ operation: 'Limit: 5 row(s)', query: '...' }, 5, 1, 3.375012),
  inputs: [{
    ...measured({ operation: 'Sort: `count(*)` DESC, limit input to 5 row(s) per chunk' }, 5, 1, 3.373812),
    inputs: [{
      ...measured(join(), 1143, 1, 2.005507),
      inputs: [
        { ...measured(filter(scanF), 194, 1, 0.841601), inputs: [measured(scanF, 1000, 1, 0.6654)] },
        measured(lookupFa, 5.891752577319588, 194, 0.005141778350515464),
      ],
    }],
  }],
};

function read(plan: unknown): ParsedPlan {
  const result = parseMySqlPlan(JSON.stringify(plan));
  if ('error' in result) {
    throw new Error(result.error);
  }
  return result.plan;
}

const rowsOf = (plan: ParsedPlan) => visiblePlanRows(plan.root, new Set());
const labels = (plan: ParsedPlan) => rowsOf(plan).map(node => '  '.repeat(node.depth) + node.label);
const named = (plan: ParsedPlan, label: string): PlanNode => rowsOf(plan).find(node => node.label.startsWith(label))!;
const detail = (node: PlanNode, name: string) => node.details.find(([key]) => key === name)?.[1];

describe('parseMySqlPlan', () => {
  it('reads an estimated plan: the steps as FORMAT=TREE names them, costs and shares, no times', () => {
    const plan = read(estimated);

    expect(plan.server).toBe('MySQL');
    expect(plan.format).toBe('JSON');
    expect(plan.analyzed).toBe(false);
    expect(labels(plan)).toEqual([
      'Limit: 5 row(s)',
      '  Sort: count(*) DESC, limit input to 5 row(s) per chunk',
      '    Nested loop inner join',
      "      Filter: (f.rating = 'PG')",
      '        Table scan on f',
      '      Covering index lookup on fa using idx_fk_film_id (film_id=f.film_id)',
    ]);
    expect(plan.totalCost).toBeCloseTo(262.897, 3);
    expect(plan.executionMs).toBeNull();
    expect(plan.planningMs).toBeNull();
    expect(named(plan, 'Nested loop').ownCost).toBeCloseTo(262.897 - 103 - 0.254, 2);
    expect(named(plan, 'Table scan').ownCost).toBe(103);
    expect(named(plan, 'Nested loop').level).toBe('high');
    expect(named(plan, 'Table scan').totalMs).toBeNull();
    expect(named(plan, 'Table scan').loops).toBeNull();
    expect(named(plan, 'Table scan').estimatedRows).toBe(1000);
  });

  it("gives a step without a cost (Sort, Limit) its children's, so it adds nothing of its own", () => {
    const plan = read(estimated);

    expect(plan.root.totalCost).toBeCloseTo(262.897, 3);
    expect(plan.root.ownCost).toBe(0);
    expect(named(plan, 'Sort').ownCost).toBe(0);
    expect(plan.root.estimatedRows).toBeNull();
  });

  it("gives a step with less cost than its children's (a window aggregate and its Limit: 0) its children's", () => {
    const sort = { operation: 'Sort: f.rental_rate', estimated_rows: 1000, estimated_total_cost: 100.25, inputs: [{ ...scanF, estimated_total_cost: 100.25 }] };
    const plan = read({
      operation: 'Limit: 5 row(s)', estimated_rows: 5, estimated_total_cost: 0,
      inputs: [{ operation: 'Window aggregate: rank() OVER (ORDER BY f.rental_rate )', estimated_rows: 1000, estimated_total_cost: 0, inputs: [sort] }],
    });

    expect(plan.totalCost).toBe(100.25);
    expect(plan.root.totalCost).toBe(100.25);
    expect(plan.root.ownCost).toBe(0);
    expect(named(plan, 'Window aggregate').totalCost).toBe(100.25);
    expect(named(plan, 'Window aggregate').ownCost).toBe(0);
  });

  it('reads Explain Analyze: time per loop times loops, own time, rows per loop, the execution time', () => {
    const plan = read(analyzed);
    const lookup = named(plan, 'Covering index lookup');

    expect(plan.analyzed).toBe(true);
    expect(lookup.loops).toBe(194);
    expect(lookup.actualRows).toBeCloseTo(5.89, 2);
    expect(lookup.totalMs).toBeCloseTo(0.005141778 * 194, 6);
    expect(named(plan, 'Nested loop').ownMs).toBeCloseTo(2.005507 - 0.841601 - 0.997505, 5);
    expect(plan.executionMs).toBeCloseTo(3.375012, 6);
    expect(plan.root.ownMs).toBeCloseTo(0.0012, 4);
    expect(rowsOf(plan).reduce((total, node) => total + node.share, 0)).toBeCloseTo(1, 6);
  });

  it('marks a step whose rows were far off the estimate, per loop', () => {
    const plan = read({
      ...measured({ ...scanF, estimated_rows: 20 }, 200, 1, 1.2),
    });

    expect(plan.root.misestimate).toEqual({ factor: 10, direction: 'under' });
    expect(named(read(analyzed), 'Covering index lookup').misestimate).toBeNull();
  });

  it('marks a step that never ran (actual_loops null): no rows, no time, no misestimate', () => {
    const lookupF = { operation: 'Single-row index lookup on f using PRIMARY (film_id=(a.actor_id + 0))', estimated_rows: 1, estimated_total_cost: 0.73 };
    const plan = read({
      ...measured({ operation: 'Nested loop inner join', estimated_rows: 20, estimated_total_cost: 37.5 }, 0, 1, 1.307904),
      inputs: [
        measured({ ...scanF, operation: 'Table scan on a', estimated_rows: 200, estimated_total_cost: 21 }, 200, 1, 1.285504),
        measured(lookupF, null, null, null),
      ],
    });
    const never = named(plan, 'Single-row');

    expect(never.neverExecuted).toBe(true);
    expect(never.loops).toBe(0);
    expect(never.actualRows).toBeNull();
    expect(never.totalMs).toBe(0);
    expect(never.misestimate).toBeNull();
    expect(named(plan, 'Table scan').neverExecuted).toBe(false);
  });

  it("counts a select-list subquery's cost and time in its parent, which MySQL leaves out", () => {
    const subquery = {
      ...measured({ operation: 'Aggregate: count(0)', estimated_rows: 1, estimated_total_cost: 1.3473 }, 1, 3, 0.0076),
      heading: 'Select #2 (subquery in projection; dependent)',
      inputs: [measured(lookupFa, 7.33, 3, 0.0063667)],
    };
    const plan = read({
      ...measured({ operation: 'Limit: 3 row(s)', estimated_rows: 3, estimated_total_cost: 227203 }, 3, 1, 1.154104),
      inputs: [measured({ ...scanF, estimated_total_cost: 227203 }, 3, 1, 1.152804)],
      inputs_from_select_list: [subquery],
    });
    const aggregate = named(plan, 'Aggregate');

    expect(labels(plan)).toEqual([
      'Limit: 3 row(s)',
      '  Table scan on f',
      '  Aggregate: count(0)',
      '    Covering index lookup on fa using idx_fk_film_id (film_id=f.film_id)',
    ]);
    expect(aggregate.subplanName).toBe('Select #2 (subquery in projection; dependent)');
    expect(plan.root.totalCost).toBeCloseTo(227203 + 1.3473, 4);
    expect(plan.root.ownCost).toBeCloseTo(0, 6);
    expect(aggregate.totalMs).toBeCloseTo(0.0228, 4);
    expect(plan.root.totalMs).toBeCloseTo(1.154104 + 0.0228, 4);
    expect(plan.root.ownMs).toBeCloseTo(0.0013, 4);
    expect(plan.executionMs).toBeCloseTo(1.176904, 5);
  });

  it("gives a step without actual_loops in an analyzed plan its children's time, not a step that never ran", () => {
    const plan = read({
      operation: 'Insert into ilog',
      inputs: [measured({ ...scanF, operation: 'Table scan on actor', estimated_rows: 200, estimated_total_cost: 20.25 }, 200, 1, 0.127)],
    });

    expect(plan.analyzed).toBe(true);
    expect(plan.root.neverExecuted).toBe(false);
    expect(plan.root.loops).toBeNull();
    expect(plan.root.totalMs).toBeCloseTo(0.127, 6);
    expect(plan.root.ownMs).toBe(0);
  });

  it("reads MySQL 9's plan, which is under query_plan", () => {
    const plan = read({ query: '...', query_plan: estimated, query_type: 'select', json_schema_version: '2.0' });

    expect(plan.root.label).toBe('Limit: 5 row(s)');
    expect(plan.totalCost).toBeCloseTo(262.897, 3);
    expect(plan.json).toContain('"json_schema_version": "2.0"');
  });

  it('shows every key but the children in the details, the query among them', () => {
    const plan = read(estimated);

    expect(detail(plan.root, 'query')).toContain('select#1');
    expect(detail(plan.root, 'limit')).toBe('5');
    expect(detail(plan.root, 'inputs')).toBeUndefined();
    expect(detail(named(plan, 'Table scan'), 'table_name')).toBe('film');
    expect(plan.json).toBe(JSON.stringify(estimated, null, 2));
  });

  it("refuses what isn't a MySQL plan", () => {
    expect(parseMySqlPlan('{ not json')).toEqual({ error: expect.stringMatching(/^The plan couldn't be read: /) as unknown });
    expect(parseMySqlPlan('[{"Plan": {"Node Type": "Seq Scan"}}]')).toEqual({ error: "The plan couldn't be read: unexpected format." });
    expect(parseMySqlPlan('{"query_block": {"select_id": 1}}')).toEqual({ error: "The plan couldn't be read: unexpected format." });
    expect(parseMySqlPlan(null)).toEqual({ error: "The plan couldn't be read: unexpected format." });
  });
});

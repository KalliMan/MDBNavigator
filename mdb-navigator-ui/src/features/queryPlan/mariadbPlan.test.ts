import { describe, expect, it } from 'vitest';
import { parseMariaDbPlan } from './mariadbPlan';
import { visiblePlanRows } from './queryPlan';
import type { ParsedPlan, PlanNode } from './queryPlan';

// Cut from what MariaDB 11.8 sends for EXPLAIN FORMAT=JSON and ANALYZE FORMAT=JSON (Sakila): the keys the reader uses and
// a few details; the numbers are the server's.

type Raw = Record<string, unknown>;

const customer: Raw = {
  table_name: 'customer', access_type: 'ALL', possible_keys: ['PRIMARY'], loops: 1, rows: 599, cost: 0.111911, filtered: 100,
};
const payment: Raw = {
  table_name: 'payment', access_type: 'ref', key: 'idx_fk_customer_id', ref: ['sakila.customer.customer_id'], loops: 599,
  rows: 1, cost: 1.17874944, attached_condition: 'payment.amount > 10',
};
const ran = (table: Raw, loops: number, rows: number | null, tableMs: number, otherMs: number): Raw =>
  ({ ...table, r_loops: loops, r_rows: rows, r_table_time_ms: tableMs, r_other_time_ms: otherMs });

// SELECT * FROM customer WHERE customer_id IN (SELECT customer_id FROM payment WHERE amount > 10)
const estimated = {
  query_block: { select_id: 1, cost: 1.29066044, nested_loop: [{ table: customer }, { table: payment }] },
};
const analyzed = {
  query_optimization: { r_total_time_ms: 0.105865824 },
  query_block: {
    select_id: 1, cost: 1.29066044, r_loops: 1, r_total_time_ms: 15.10154957,
    nested_loop: [
      { table: ran(customer, 1, 599, 0.233830152, 0.075016989) },
      { table: ran(payment, 599, 24.52587646, 13.43859666, 1.348889444) },
    ],
  },
};

function read(plan: unknown): ParsedPlan {
  const result = parseMariaDbPlan(JSON.stringify(plan));
  if ('error' in result) {
    throw new Error(result.error);
  }
  return result.plan;
}

const rowsOf = (plan: ParsedPlan) => visiblePlanRows(plan.root, new Set());
const labels = (plan: ParsedPlan) => rowsOf(plan).map(node => '  '.repeat(node.depth) + node.label);
const named = (plan: ParsedPlan, label: string): PlanNode => rowsOf(plan).find(node => node.label.startsWith(label))!;
const detail = (node: PlanNode, name: string) => node.details.find(([key]) => key === name)?.[1];

describe('parseMariaDbPlan', () => {
  it('reads an estimated plan: a block, its tables in join order under a nested loop, named as FORMAT=TREE does', () => {
    const plan = read(estimated);

    expect(plan.server).toBe('MariaDB');
    expect(plan.format).toBe('JSON');
    expect(plan.analyzed).toBe(false);
    expect(labels(plan)).toEqual([
      'Select #1',
      '  Nested loop',
      '    Table scan on customer',
      '    Index lookup on payment using idx_fk_customer_id',
    ]);
    expect(plan.totalCost).toBeCloseTo(1.29066, 5);
    expect(plan.root.ownCost).toBeCloseTo(0, 6);
    expect(named(plan, 'Index lookup').ownCost).toBeCloseTo(1.17875, 5);
    expect(named(plan, 'Index lookup').level).toBe('high');
    expect(named(plan, 'Index lookup').estimatedRows).toBe(1);
    expect(named(plan, 'Index lookup').totalMs).toBeNull();
    expect(plan.planningMs).toBeNull();
    expect(plan.executionMs).toBeNull();
  });

  it('reads ANALYZE: a table\'s own time is r_table_time_ms plus r_other_time_ms, a block\'s total is r_total_time_ms', () => {
    const plan = read(analyzed);
    const lookup = named(plan, 'Index lookup');

    expect(plan.analyzed).toBe(true);
    expect(plan.planningMs).toBeCloseTo(0.105866, 6);
    expect(plan.executionMs).toBeCloseTo(15.10155, 5);
    expect(lookup.loops).toBe(599);
    expect(lookup.actualRows).toBeCloseTo(24.53, 2);
    expect(lookup.totalMs).toBeCloseTo(13.43859666 + 1.348889444, 6);
    expect(lookup.misestimate).toEqual({ factor: 25, direction: 'under' });
    expect(named(plan, 'Nested loop').totalMs).toBeCloseTo(15.0963, 4);
    expect(named(plan, 'Nested loop').ownMs).toBe(0);
    expect(plan.root.ownMs).toBeCloseTo(0.0052, 4);
    expect(rowsOf(plan).reduce((total, node) => total + node.share, 0)).toBeCloseTo(1, 6);
  });

  it('marks a table that was never read (r_loops 0), but not a constant one, which is read while the query is optimized', () => {
    const plan = read({
      query_optimization: { r_total_time_ms: 0.1 },
      query_block: {
        select_id: 1, r_loops: 1, r_total_time_ms: 0.086,
        nested_loop: [
          { table: ran({ table_name: 'a', access_type: 'ALL', rows: 200, cost: 0.04 }, 1, 200, 0.06, 0.02) },
          { table: { table_name: 'f', access_type: 'eq_ref', key: 'PRIMARY', loops: 200, r_loops: 0, rows: 1, r_rows: null, cost: 0.19 } },
          { table: { table_name: 'l', access_type: 'const', key: 'PRIMARY', r_loops: 0, rows: 1, r_rows: null } },
        ],
      },
    });

    expect(named(plan, 'Single-row index lookup on f').neverExecuted).toBe(true);
    expect(named(plan, 'Single-row index lookup on f').totalMs).toBe(0);
    expect(named(plan, 'Single-row index lookup on f').misestimate).toBeNull();
    expect(named(plan, 'Constant row from l').neverExecuted).toBe(false);
    expect(named(plan, 'Constant row from l').loops).toBeNull();
  });

  it('shows a single table without a nested loop, and a block without tables by its message', () => {
    expect(labels(read({ query_block: { select_id: 1, nested_loop: [{ table: customer }] } })))
      .toEqual(['Select #1', '  Table scan on customer']);
    expect(labels(read({ query_block: { select_id: 1, table: { message: 'No tables used' } } })))
      .toEqual(['Select #1', '  No tables used']);
    expect(labels(read({ query_block: { select_id: 1, table: { update: 1, table_name: 'film', access_type: 'range', key: 'PRIMARY', rows: 1 } } })))
      .toEqual(['Select #1', '  Update film']);
  });

  it('puts a union in place of the block without a select_id that holds it', () => {
    const plan = read({
      query_block: {
        union_result: {
          table_name: '<union1,2>', access_type: 'ALL', r_loops: 1, r_rows: 647,
          query_specifications: [
            { query_block: { select_id: 1, cost: 0.0434548, r_loops: 1, r_total_time_ms: 0.1376, nested_loop: [{ table: ran({ table_name: 'actor', access_type: 'ALL', rows: 200, cost: 0.0434548 }, 1, 200, 0.04, 0.083) }] } },
            { query_block: { select_id: 2, operation: 'UNION', cost: 0.111911, r_loops: 1, r_total_time_ms: 0.271, nested_loop: [{ table: ran(customer, 1, 599, 0.0914, 0.1783) }] } },
          ],
        },
      },
    });

    expect(labels(plan)).toEqual([
      'Union <union1,2>',
      '  Select #1',
      '    Table scan on actor',
      '  Select #2 (UNION)',
      '    Table scan on customer',
    ]);
    expect(plan.root.actualRows).toBe(647);
    expect(plan.root.loops).toBeNull();
    expect(plan.root.totalMs).toBeCloseTo(0.4086, 4);
    expect(plan.totalCost).toBeCloseTo(0.155366, 6);
  });

  it("counts a table a sort reads in the sort's time, but not a temporary table, which is filled before the sort", () => {
    const measurements = ran({ table_name: 'measurements', access_type: 'ALL', rows: 199680, cost: 33.023706 }, 1, 200000, 26.27821659, 19.16403666);
    const onTable = read({
      query_optimization: { r_total_time_ms: 0.047 },
      query_block: {
        select_id: 1, cost: 33.023706, r_loops: 1, r_total_time_ms: 45.46315703,
        nested_loop: [{ read_sorted_file: { r_rows: 5, filesort: { sort_key: 'demo.measurements.`value` desc', r_loops: 1, r_total_time_ms: 45.43194229, r_output_rows: 6, table: measurements } } }],
      },
    });
    const onTemporary = read({
      query_optimization: { r_total_time_ms: 0.19 },
      query_block: {
        select_id: 1, cost: 0.70378, r_loops: 1, r_total_time_ms: 5.41,
        filesort: { sort_key: 'count(r.rental_id) desc', r_loops: 1, r_total_time_ms: 0.1059, r_output_rows: 11, temporary_table: { nested_loop: [{ table: measurements }] } },
      },
    });

    expect(labels(onTable)).toEqual([
      'Select #1',
      '  Read sorted rows',
      '    Sort: demo.measurements.`value` desc',
      '      Table scan on measurements',
    ]);
    expect(named(onTable, 'Sort').totalMs).toBeCloseTo(45.43194, 5);
    expect(named(onTable, 'Sort').ownMs).toBe(0);
    expect(named(onTable, 'Sort').actualRows).toBe(6);
    expect(labels(onTemporary)).toEqual(['Select #1', '  Sort: count(r.rental_id) desc', '    Temporary table', '      Table scan on measurements']);
    expect(named(onTemporary, 'Sort').ownMs).toBeCloseTo(0.1059, 6);
    expect(named(onTemporary, 'Sort').totalMs).toBeCloseTo(0.1059 + 45.44225325, 5);
  });

  it("counts a temporary table right below a block once: the block's time holds it (GROUP BY without a sort)", () => {
    // SELECT b.w % 100 g, count(*) FROM b GROUP BY g ORDER BY NULL, as MariaDB 11.8 answered.
    const plan = read({
      query_optimization: { r_total_time_ms: 0.05 },
      query_block: {
        select_id: 1, cost: 0.17, r_loops: 1, r_total_time_ms: 0.88,
        temporary_table: { nested_loop: [{ table: ran({ table_name: 'b', access_type: 'ALL', rows: 1000, cost: 0.17 }, 1, 1000, 0.5, 0.372) }] },
      },
    });

    expect(labels(plan)).toEqual(['Select #1', '  Temporary table', '    Table scan on b']);
    expect(plan.executionMs).toBeCloseTo(0.88, 6);
    expect(plan.root.ownMs).toBeCloseTo(0.008, 6);
    expect(named(plan, 'Temporary table').totalMs).toBeCloseTo(0.872, 6);
    expect(rowsOf(plan).reduce((total, node) => total + node.share, 0)).toBeCloseTo(1, 6);
  });

  it('shows subqueries, derived tables, window functions and block joins with what they hold', () => {
    const plan = read({
      query_block: {
        select_id: 1, cost: 93.29,
        nested_loop: [
          { table: { table_name: '<derived2>', access_type: 'ALL', rows: 1000, cost: 0.05, materialized: { query_block: { select_id: 2, cost: 0.84, window_functions_computation: { sorts: [{ filesort: { sort_key: 'rental.customer_id' } }], temporary_table: { nested_loop: [{ table: customer }] } } } } } },
          { 'block-nl-join': { table: { table_name: 't', access_type: 'hash_ALL', key: '#hash#$hj', rows: 1000, cost: 93.1 }, join_type: 'BNLH', buffer_size: '213KiB' } },
        ],
        subqueries: [
          { subquery_cache: { state: 'disabled', query_block: { select_id: 3, nested_loop: [{ table: payment }] } } },
          { materialization: { query_block: { select_id: 4, nested_loop: [{ table: customer }] } } },
          { query_block: { select_id: 5, table: { message: 'No tables used' } } },
        ],
      },
    });

    expect(labels(plan)).toEqual([
      'Select #1',
      '  Nested loop',
      '    Table scan on <derived2>',
      '      Select #2',
      '        Window functions',
      '          Sort: rental.customer_id',
      '          Temporary table',
      '            Table scan on customer',
      '    Block hash join',
      '      Table scan on t',
      '  Subquery cache',
      '    Select #3',
      '      Index lookup on payment using idx_fk_customer_id',
      '  Materialize subquery',
      '    Select #4',
      '      Table scan on customer',
      '  Select #5',
      '    No tables used',
    ]);
    expect(detail(named(plan, 'Block hash join'), 'buffer_size')).toBe('213KiB');
    expect(detail(named(plan, 'Subquery cache'), 'state')).toBe('disabled');
  });

  it("takes a block-nl-join's own time from r_unpack_time_ms and r_other_time_ms", () => {
    const plan = read({
      query_optimization: { r_total_time_ms: 0.07 },
      query_block: {
        select_id: 1, cost: 93.29, r_loops: 1, r_total_time_ms: 85.455,
        nested_loop: [
          { table: ran({ table_name: 'f', access_type: 'ALL', rows: 1000, cost: 0.18 }, 1, 1000, 0.402, 0.087) },
          { 'block-nl-join': { table: ran({ table_name: 't', access_type: 'ALL', rows: 1000, cost: 93.11 }, 1, 1000, 0.4996, 0.0356), join_type: 'BNL', r_loops: 1000, r_unpack_time_ms: 35.3175, r_other_time_ms: 49.1082 } },
        ],
      },
    });
    const block = named(plan, 'Block nested loop');

    expect(block.loops).toBe(1000);
    expect(block.ownMs).toBeCloseTo(84.4257, 4);
    expect(block.totalMs).toBeCloseTo(84.9609, 4);
    expect(block.level).toBe('high');
  });

  it('never gives a block less cost than what is below it: its own cost leaves out its subqueries', () => {
    const plan = read({
      query_block: {
        select_id: 1, cost: 0.1832576,
        nested_loop: [{ table: { table_name: 'f', access_type: 'ALL', rows: 1000, cost: 0.1832576 } }],
        subqueries: [{ query_block: { select_id: 2, cost: 0.18, nested_loop: [{ table: { table_name: 'g', access_type: 'ALL', rows: 1000, cost: 0.18 } }] } }],
      },
    });

    expect(plan.totalCost).toBeCloseTo(0.3632576, 7);
    expect(plan.root.ownCost).toBe(0);
  });

  it('shows a part it doesn\'t know by its name, with what it holds', () => {
    const plan = read({ query_block: { select_id: 1, some_new_step: { note: 'x', nested_loop: [{ table: customer }] } } });

    expect(labels(plan)).toEqual(['Select #1', '  some_new_step', '    Table scan on customer']);
    expect(detail(named(plan, 'some_new_step'), 'note')).toBe('x');
  });

  it('shows the details as the server gave them, without the parts shown as children', () => {
    const plan = read(analyzed);
    const lookup = named(plan, 'Index lookup');

    expect(detail(lookup, 'attached_condition')).toBe('payment.amount > 10');
    expect(detail(lookup, 'ref')).toBe('sakila.customer.customer_id');
    expect(detail(plan.root, 'nested_loop')).toBeUndefined();
    expect(detail(plan.root, 'select_id')).toBe('1');
    expect(plan.json).toBe(JSON.stringify(analyzed, null, 2));
  });

  it("refuses what isn't a MariaDB plan", () => {
    expect(parseMariaDbPlan('{ not json')).toEqual({ error: expect.stringMatching(/^The plan couldn't be read: /) as unknown });
    expect(parseMariaDbPlan('{"operation": "Table scan on f"}')).toEqual({ error: "The plan couldn't be read: unexpected format." });
    expect(parseMariaDbPlan('[{"Plan": {}}]')).toEqual({ error: "The plan couldn't be read: unexpected format." });
  });
});

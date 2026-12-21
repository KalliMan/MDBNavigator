import { CellValue } from '../../models/databaseCommand/result/cellValue';
import { formatPlanValue, markShares, misestimateOf, unreadable } from './queryPlan';
import type { PlanNode, PlanParseResult } from './queryPlan';

// Reads MariaDB's EXPLAIN FORMAT=JSON and ANALYZE FORMAT=JSON (docs/api.md, "plan") into the plan model of queryPlan.ts.
// MariaDB's plan isn't a tree of steps: a query block ("Select #1") lists its tables in join order under "nested_loop",
// and wraps them in what it does with their rows (filesort, a temporary table, window functions); subqueries, derived
// tables and unions hold query blocks of their own. This reader makes a tree of it, with the names MySQL's FORMAT=TREE
// uses where there is one ("Table scan on film", "Index lookup on payment using idx_fk_customer_id").
//
// The numbers, as measured on MariaDB 11.8 (docs/plans/2.10h-plan-viewer.md):
// - A table's "rows" is the estimate per access and "r_rows" the actual rows per access (r_loops accesses). Its "cost" is
//   for all its accesses, and r_table_time_ms plus r_other_time_ms is its own time for all of them.
// - A query block's "cost" is the sum of its tables'; its r_total_time_ms is its whole time, subqueries included.
// - A filesort's r_total_time_ms holds the table it reads, but not a temporary table, which is filled before the sort.
//   A query block's r_total_time_ms does hold a temporary table right below it (GROUP BY without a sort, DISTINCT).
// - A block-nl-join's own time is r_unpack_time_ms plus r_other_time_ms.
// - Window functions have no time of their own in the plan: their work shows as the query block's own time.

type Raw = Record<string, unknown>;

interface Draft {
  label: string;
  subplanName: string | null;
  estimatedRows: number | null;
  actualRows: number | null;
  loops: number | null;
  neverExecuted: boolean;
  // The server's numbers where it gives them; null: the children's sum.
  cost: number | null;
  // ownMs: time of the step alone; totalMs: with its children. At most one of them.
  ownMs: number | null;
  totalMs: number | null;
  // Its time isn't in its parent's totalMs: a temporary table under a sort.
  apart?: true;
  details: [string, string][];
  children: Draft[];
}

// Shown as children, not as details.
const PARTS = new Set([
  'query_block', 'nested_loop', 'table', 'filesort', 'temporary_table', 'window_functions_computation', 'subqueries',
  'subquery_cache', 'materialization', 'materialized', 'union_result', 'recursive_union', 'query_specifications',
  'duplicates_removal', 'read_sorted_file', 'block-nl-join', 'sorts',
]);

function isRaw(value: unknown): value is Raw {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function optionalNum(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

function str(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

const sumOf = (...values: (number | null)[]): number | null =>
  values.every(value => value === null) ? null : values.reduce<number>((total, value) => total + (value ?? 0), 0);

export function parseMariaDbPlan(cell: CellValue): PlanParseResult {
  let top: unknown = cell;
  if (typeof cell === 'string') {
    try {
      top = JSON.parse(cell);
    } catch (error) {
      return unreadable(error instanceof Error ? error.message : 'not valid JSON.');
    }
  }
  if (!isRaw(top) || !isRaw(top['query_block'])) {
    return unreadable('unexpected format.');
  }

  const optimization = isRaw(top['query_optimization']) ? top['query_optimization'] : null;
  const analyzed = optimization !== null || JSON.stringify(top['query_block']).includes('"r_loops"');
  const draft = block(top['query_block']);

  const steps: PlanNode[] = [];
  const root = finish(draft, '0', 0, analyzed, steps);
  markShares(steps, analyzed);

  return {
    plan: {
      server: 'MariaDB',
      format: 'JSON',
      analyzed,
      root,
      planningMs: analyzed ? optionalNum(optimization?.['r_total_time_ms']) : null,
      executionMs: analyzed ? root.totalMs : null,
      totalCost: root.totalCost,
      triggers: [],
      json: JSON.stringify(top, null, 2),
    },
  };
}

// The model's node from a draft: the totals, own parts and the misestimate. Every node, depth-first, also goes to `all`.
function finish(draft: Draft, id: string, depth: number, analyzed: boolean, all: PlanNode[]): PlanNode {
  const node: PlanNode = {
    id,
    depth,
    label: draft.label,
    subplanName: draft.subplanName,
    estimatedRows: draft.estimatedRows,
    actualRows: analyzed ? draft.actualRows : null,
    loops: analyzed ? draft.loops : null,
    neverExecuted: analyzed && draft.neverExecuted,
    totalCost: 0,
    ownCost: 0,
    totalMs: null,
    ownMs: null,
    share: 0,
    level: null,
    misestimate: null,
    details: draft.details,
    children: [],
  };
  all.push(node);
  node.children = draft.children.map((child, index) => finish(child, `${id}.${index}`, depth + 1, analyzed, all));

  const childCost = node.children.reduce((total, child) => total + child.totalCost, 0);
  // A block's cost leaves out its subqueries: never less than what is below it.
  node.totalCost = Math.max(draft.cost ?? 0, childCost);
  node.ownCost = Math.max(0, node.totalCost - childCost);

  if (analyzed) {
    const childMs = node.children.reduce((total, child) => total + (child.totalMs ?? 0), 0);
    const apartMs = node.children.reduce((total, child, index) => total + (draft.children[index].apart ? child.totalMs ?? 0 : 0), 0);
    node.totalMs = draft.neverExecuted ? 0 : draft.totalMs !== null ? draft.totalMs + apartMs : (draft.ownMs ?? 0) + childMs;
    node.ownMs = Math.max(0, node.totalMs - childMs);
    if (!node.neverExecuted && node.actualRows !== null && node.estimatedRows !== null) {
      node.misestimate = misestimateOf(node.estimatedRows, node.actualRows);
    }
  }
  return node;
}

function draftOf(label: string, raw: Raw, more: Partial<Draft> = {}): Draft {
  return {
    label,
    subplanName: null,
    estimatedRows: null,
    actualRows: null,
    loops: null,
    neverExecuted: false,
    cost: null,
    ownMs: null,
    totalMs: null,
    details: Object.entries(raw)
      .filter(([key]) => !PARTS.has(key))
      .map(([key, value]): [string, string] => [key, formatPlanValue(value)]),
    children: [],
    ...more,
  };
}

// r_loops: how often the step ran; 0 is a step that never ran. Missing: MariaDB doesn't say.
function loopsOf(raw: Raw): Pick<Draft, 'loops' | 'neverExecuted'> {
  const loops = optionalNum(raw['r_loops']);
  return { loops, neverExecuted: loops === 0 };
}

// A query block. One without a select_id (a union's, a derived table's) is only a holder: its one part stands for it.
function block(raw: Raw): Draft {
  const children = partsOf(raw);
  const id = optionalNum(raw['select_id']);
  if (id === null && children.length === 1) {
    return children[0];
  }
  const operation = str(raw['operation']);
  return draftOf(id === null ? 'Query' : `Select #${id}${operation ? ` (${operation})` : ''}`, raw, {
    ...loopsOf(raw),
    cost: optionalNum(raw['cost']),
    totalMs: optionalNum(raw['r_total_time_ms']),
    children,
  });
}

// What a block, a temporary table or a sort holds, in the server's order.
function partsOf(raw: Raw): Draft[] {
  return Object.entries(raw).flatMap(([key, value]) => part(key, value));
}

function part(key: string, value: unknown): Draft[] {
  if (Array.isArray(value)) {
    if (key === 'nested_loop') {
      const tables = value.filter(isRaw).flatMap(partsOf);
      return tables.length === 1
        ? tables
        : [draftOf('Nested loop', {}, { children: tables })];
    }
    if (key === 'duplicates_removal') {
      return [draftOf('Remove duplicates', {}, { children: value.filter(isRaw).flatMap(partsOf) })];
    }
    if (key === 'subqueries' || key === 'sorts' || key === 'query_specifications') {
      return value.filter(isRaw).flatMap(partsOf);
    }
    return [];
  }
  if (!isRaw(value)) {
    return [];
  }
  switch (key) {
    case 'query_block':
      return [block(value)];
    case 'table':
      return [table(value)];
    case 'filesort':
      return [draftOf(`Sort${str(value['sort_key']) ? `: ${str(value['sort_key'])}` : ''}`, value, {
        ...loopsOf(value),
        actualRows: optionalNum(value['r_output_rows']),
        totalMs: optionalNum(value['r_total_time_ms']),
        // Only a sort leaves out the temporary table below it; a query block's time holds its temporary table.
        children: partsOf(value).map(child => (child.label === 'Temporary table' ? { ...child, apart: true as const } : child)),
      })];
    case 'temporary_table':
      return [draftOf('Temporary table', value, { children: partsOf(value) })];
    case 'window_functions_computation':
      return [draftOf('Window functions', value, { children: partsOf(value) })];
    case 'read_sorted_file':
      return [draftOf('Read sorted rows', value, { actualRows: optionalNum(value['r_rows']), children: partsOf(value) })];
    case 'subquery_cache':
      return [draftOf('Subquery cache', value, { ...loopsOf(value), children: partsOf(value) })];
    case 'materialization':
      return [draftOf('Materialize subquery', value, { ...loopsOf(value), children: partsOf(value) })];
    case 'union_result':
    case 'recursive_union': {
      // r_loops of a recursive union is 0 though its parts ran (measured): not a step that never ran.
      const name = str(value['table_name']);
      return [draftOf(`${key === 'recursive_union' ? 'Recursive union' : 'Union'}${name ? ` ${name}` : ''}`, value, {
        actualRows: optionalNum(value['r_rows']),
        children: partsOf(value),
      })];
    }
    case 'block-nl-join': {
      const hashed = str(value['join_type'])?.startsWith('BNLH') ?? false;
      return [draftOf(hashed ? 'Block hash join' : 'Block nested loop', value, {
        ...loopsOf(value),
        ownMs: sumOf(optionalNum(value['r_unpack_time_ms']), optionalNum(value['r_other_time_ms'])),
        children: partsOf(value),
      })];
    }
    default:
      // A part this reader doesn't know (a later version's): shown with what it holds, if it holds anything known.
      return Object.keys(value).some(inner => PARTS.has(inner))
        ? [draftOf(key, value, { children: partsOf(value) })]
        : [];
  }
}

// MariaDB's access types, in FORMAT=TREE's words.
const ACCESS: Record<string, string> = {
  ALL: 'Table scan on',
  index: 'Index scan on',
  range: 'Index range scan on',
  ref: 'Index lookup on',
  ref_or_null: 'Index lookup on',
  eq_ref: 'Single-row index lookup on',
  const: 'Constant row from',
  system: 'Constant row from',
  fulltext: 'Full-text search on',
  index_merge: 'Index merge on',
  unique_subquery: 'Single-row index lookup on',
  index_subquery: 'Index lookup on',
};

function table(raw: Raw): Draft {
  const name = str(raw['table_name']);
  const message = str(raw['message']);
  if (!name && message) {
    return draftOf(message, raw);
  }
  // hash_ALL, hash_index, hash_range: the table of a hash join (BNLH), read as without "hash_"; its key is the join's
  // hash ("#hash#$hj"), not an index.
  const access = str(raw['access_type'])?.replace(/^hash_/, '') ?? null;
  const verb = access === null ? 'Table' : ACCESS[access] ?? `${access} on`;
  const key = str(raw['key'])?.startsWith('#hash#') ? null : str(raw['key']);
  // A single-table UPDATE or DELETE: the statement's own table. How it is read is in the details.
  const label = 'update' in raw ? `Update ${name}`
    : 'delete' in raw ? `Delete from ${name}`
    : `${verb} ${name ?? ''}${key && access !== 'ALL' ? ` using ${key}` : ''}`.trim();
  const children = isRaw(raw['materialized']) ? partsOf(raw['materialized']) : [];
  // A constant table is read while the query is optimized: r_loops 0 doesn't mean it wasn't read (measured).
  const constant = access === 'const' || access === 'system';
  return draftOf(label, raw, {
    ...(constant ? {} : loopsOf(raw)),
    estimatedRows: optionalNum(raw['rows']),
    actualRows: optionalNum(raw['r_rows']),
    cost: optionalNum(raw['cost']),
    ownMs: sumOf(optionalNum(raw['r_table_time_ms']), optionalNum(raw['r_other_time_ms'])),
    children,
  });
}

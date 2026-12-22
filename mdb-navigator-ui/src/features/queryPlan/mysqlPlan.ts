import { CellValue } from '../../models/databaseCommand/result/cellValue';
import { formatPlanValue, markShares, misestimateOf, unreadable } from './queryPlan';
import type { PlanNode, PlanParseResult } from './queryPlan';

// Reads MySQL's EXPLAIN FORMAT=JSON in its second version (explain_json_format_version = 2, MySQL 8.3 and later; docs/api.md,
// "plan") into the plan model of queryPlan.ts. That version is a tree already: each step has its "operation" (the label
// FORMAT=TREE writes), its estimates, with ANALYZE its actual rows, loops and times, and its inputs. MySQL 8.4 sends the root
// step itself; 9.x wraps it as "query_plan" beside "query" and "json_schema_version".

type Raw = Record<string, unknown>;

// Children that are part of the step's own work, in this order.
const INPUTS = 'inputs';
// A subquery in the select list. MySQL doesn't count its cost or time in the step it belongs to (measured on 8.4 and
// 9.7), so this reader adds them, and every step's total holds what is below it, as in the other servers' plans.
const SELECT_LIST = 'inputs_from_select_list';

// Shown another way: as the children, and as the step's subplan name.
const NOT_DETAILS = new Set([INPUTS, SELECT_LIST, 'heading']);

function isRaw(value: unknown): value is Raw {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function optionalNum(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

const isStep = (value: unknown): value is Raw => isRaw(value) && typeof value['operation'] === 'string';

export function parseMySqlPlan(cell: CellValue): PlanParseResult {
  let top: unknown = cell;
  if (typeof cell === 'string') {
    try {
      top = JSON.parse(cell);
    } catch (error) {
      return unreadable(error instanceof Error ? error.message : 'not valid JSON.');
    }
  }
  const rootRaw = isRaw(top) && isRaw(top['query_plan']) ? top['query_plan'] : top;
  if (!isStep(rootRaw)) {
    return unreadable('unexpected format.');
  }

  // Every measured step has "actual_loops"; one that wasn't run has it as null.
  const analyzed = hasKey(rootRaw, 'actual_loops');
  const steps: PlanNode[] = [];
  const root = buildNode(rootRaw, '0', 0, analyzed, steps);
  markShares(steps, analyzed);

  return {
    plan: {
      server: 'MySQL',
      format: 'JSON',
      analyzed,
      root,
      planningMs: null,
      executionMs: analyzed ? root.totalMs : null,
      totalCost: root.totalCost,
      triggers: [],
      json: JSON.stringify(top, null, 2),
    },
  };
}

function hasKey(raw: Raw, key: string): boolean {
  return key in raw || childrenOf(raw).some(([child]) => hasKey(child, key));
}

// The step's children and whether each is a select-list subquery: "inputs" first, then the select list, then any other
// list of steps a later version adds.
function childrenOf(raw: Raw): [Raw, boolean][] {
  const children: [Raw, boolean][] = [];
  const add = (key: string, selectList: boolean) => {
    const list = raw[key];
    if (Array.isArray(list)) {
      list.filter(isStep).forEach(child => children.push([child, selectList]));
    }
  };
  add(INPUTS, false);
  add(SELECT_LIST, true);
  for (const key of Object.keys(raw)) {
    if (key !== INPUTS && key !== SELECT_LIST && Array.isArray(raw[key]) && (raw[key] as unknown[]).some(isStep)) {
      add(key, false);
    }
  }
  return children;
}

function buildNode(raw: Raw, id: string, depth: number, analyzed: boolean, all: PlanNode[]): PlanNode {
  // A step that never ran has "actual_loops": null (measured). A step without the key isn't measured at all (the INSERT of
  // an INSERT ... SELECT): its time is its children's.
  const measured = analyzed && 'actual_loops' in raw;
  const loops = measured ? optionalNum(raw['actual_loops']) ?? 0 : null;
  const neverExecuted = measured && loops === 0;
  const estimatedRows = optionalNum(raw['estimated_rows']);
  const actualRows = analyzed && !neverExecuted ? optionalNum(raw['actual_rows']) : null;
  // actual_last_row_ms is per loop, as PostgreSQL's Actual Total Time is.
  const measuredMs = measured ? (neverExecuted ? 0 : (optionalNum(raw['actual_last_row_ms']) ?? 0) * (loops ?? 0)) : null;

  const node: PlanNode = {
    id,
    depth,
    label: raw['operation'] as string,
    subplanName: typeof raw['heading'] === 'string' && raw['heading'] !== '' ? raw['heading'] : null,
    estimatedRows,
    actualRows,
    loops,
    neverExecuted,
    totalCost: 0,
    ownCost: 0,
    totalMs: analyzed ? measuredMs ?? 0 : null,
    ownMs: null,
    share: 0,
    level: null,
    misestimate: null,
    details: Object.entries(raw)
      .filter(([key]) => !NOT_DETAILS.has(key))
      .map(([key, value]): [string, string] => [key, formatPlanValue(value)]),
    children: [],
  };
  all.push(node);

  const children = childrenOf(raw);
  node.children = children.map(([child], index) => buildNode(child, `${id}.${index}`, depth + 1, analyzed, all));
  const selectList = node.children.filter((_, index) => children[index][1]);
  const childCost = node.children.reduce((total, child) => total + child.totalCost, 0);
  const selectListCost = selectList.reduce((total, child) => total + child.totalCost, 0);

  // A step without a cost, or with less than its children's (MySQL gives a window aggregate and the Limit above it 0, and
  // leaves a condition's subquery out of its Filter), takes its children's.
  const ownTotal = optionalNum(raw['estimated_total_cost']);
  node.totalCost = ownTotal === null ? childCost : Math.max(ownTotal + selectListCost, childCost);
  node.ownCost = Math.max(0, node.totalCost - childCost);

  if (node.totalMs !== null) {
    node.totalMs += (measured ? selectList : node.children).reduce((total, child) => total + (child.totalMs ?? 0), 0);
    node.ownMs = Math.max(0, node.totalMs - node.children.reduce((total, child) => total + (child.totalMs ?? 0), 0));
  }

  if (analyzed && !neverExecuted && actualRows !== null && estimatedRows !== null) {
    node.misestimate = misestimateOf(estimatedRows, actualRows);
  }
  return node;
}

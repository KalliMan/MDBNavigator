import { CellValue } from '../../models/databaseCommand/result/cellValue';
import { formatPlanValue, HIGH_SHARE, markShares, misestimateOf, unreadable } from './queryPlan';
import type { PlanMark, PlanNode, PlanParseResult } from './queryPlan';

// Reads the plan that the server makes of Oracle's steps (OracleExplain.ToJson; docs/api.md, "Oracle") into the plan model of queryPlan.ts:
// { elapsedMs, notes, steps: [{ id, parent, operation, options, object, ... }] }, the steps as a flat list in Oracle's order. elapsedMs is
// there only after Explain Analyze, and then each step has starts, actualRows, ms and more, all for the whole run.

type Raw = Record<string, unknown>;

interface Step extends Raw { id: number; operation: string }

// Keys of a step that the details show, under these names. What isn't here is in the label, or shown another way.
const DETAILS: [string, string][] = [
  ['owner', 'Owner'], ['object', 'Object'], ['objectType', 'Object type'], ['alias', 'Alias'], ['access', 'Access'], ['filter', 'Filter'],
  ['partitions', 'Partitions'], ['distribution', 'Distribution'], ['cost', 'Cost'], ['rows', 'Expected rows'], ['bytes', 'Expected bytes'],
  ['tempSpace', 'Expected temp bytes'], ['starts', 'Starts'], ['actualRows', 'Rows, all starts'], ['elapsedMs', 'Time with the steps below, ms'],
  ['buffers', 'Buffers'], ['reads', 'Disk reads'], ['writes', 'Disk writes'], ['memory', 'Memory bytes'], ['tempUsed', 'Temp bytes'],
];

// A time that no step has is worth a word from so many milliseconds on, when it is also a large part of the whole.
const UNSEEN_MS = 10;

function isRaw(value: unknown): value is Raw {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

const isStep = (value: unknown): value is Step => isRaw(value) && typeof value['id'] === 'number' && typeof value['operation'] === 'string';

function num(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

const str = (value: unknown): string => (typeof value === 'string' ? value : '');

const sum = (values: number[]) => values.reduce((total, value) => total + value, 0);

export function parseOraclePlan(cell: CellValue): PlanParseResult {
  let top: unknown = cell;
  if (typeof cell === 'string') {
    try {
      top = JSON.parse(cell);
    } catch (error) {
      return unreadable(error instanceof Error ? error.message : 'not valid JSON.');
    }
  }
  const list: unknown = isRaw(top) ? top['steps'] : undefined;
  if (!isRaw(top) || !Array.isArray(list) || !list.every(isStep)) {
    return unreadable('unexpected format.');
  }
  const steps: Step[] = list;
  const ids = new Set(steps.map(step => step.id));
  const below = new Map<number, Step[]>();
  for (const step of steps.slice(1)) {
    const parent = num(step['parent']);
    // Oracle lists a step after the one above it.
    if (parent === null || !ids.has(parent) || parent >= step.id) {
      return unreadable('a step has no place in it.');
    }
    below.set(parent, [...below.get(parent) ?? [], step]);
  }
  if (steps.length === 0) {
    return unreadable('it has no steps.');
  }

  const elapsedMs = num(top['elapsedMs']);
  const analyzed = elapsedMs !== null;
  const isParallel = steps.some(step => step.operation.startsWith('PX '));
  const nodes: PlanNode[] = [];
  const buffers = new Map<PlanNode, number>();

  // rowsPer: by how many starts the rows are divided, so that they compare with what Oracle expected; null: the step's own.
  const build = (step: Step, id: string, depth: number, rowsPer: number | null): PlanNode => {
    const starts = analyzed ? num(step['starts']) : null;
    // Of a parallel query Oracle keeps only what the coordinating process did, so there a 0 says nothing.
    const loops = isParallel && starts === 0 ? null : starts;
    const neverExecuted = loops === 0;
    const estimatedRows = num(step['rows']);
    const allRows = num(step['actualRows']);
    const actualRows = loops ? (allRows ?? 0) / (rowsPer || loops) : null;
    const node: PlanNode = {
      id,
      depth,
      label: labelOf(step),
      subplanName: null,
      estimatedRows,
      actualRows,
      loops,
      neverExecuted,
      totalCost: 0,
      ownCost: 0,
      totalMs: analyzed ? num(step['elapsedMs']) ?? 0 : null,
      ownMs: null,
      share: 0,
      level: null,
      misestimate: estimatedRows !== null && actualRows !== null ? misestimateOf(estimatedRows, actualRows) : null,
      details: detailsOf(step),
      children: [],
    };
    nodes.push(node);
    buffers.set(node, num(step['buffers']) ?? 0);
    node.children = (below.get(step.id) ?? []).map((child, index) =>
      build(child, `${id}.${index}`, depth + 1, rowsPerOf(step, child, index, loops, rowsPer)));
    // Its second input is sorted once, but Oracle counts a start, and the rows again, for each row of the first.
    if (step.operation === 'MERGE JOIN' && node.children[1]?.label === 'SORT JOIN') {
      node.children[1].misestimate = null;
    }
    // Some steps, such as SORT AGGREGATE, have no cost: theirs is that of what is below them.
    const childCost = sum(node.children.map(child => child.totalCost));
    node.totalCost = num(step['cost']) ?? childCost;
    node.ownCost = Math.max(0, node.totalCost - childCost);
    return node;
  };
  const root = build(startedRoot(steps[0], below.get(steps[0].id) ?? []), '0', 0, null);

  if (analyzed) {
    setOwnTimes(nodes, buffers);
  }
  markShares(nodes, analyzed);

  for (const [name, value] of Object.entries(isRaw(top['notes']) ? top['notes'] : {})) {
    root.details.push([noteName(name), formatPlanValue(value)]);
  }
  const marks: PlanMark[] = [];
  const unseenMs = analyzed && !isParallel ? elapsedMs - sum(nodes.map(node => node.ownMs ?? 0)) : 0;
  if (elapsedMs !== null && unseenMs >= UNSEEN_MS && unseenMs >= elapsedMs * HIGH_SHARE) {
    marks.push({
      text: `${formatPlanValue(Math.round(unseenMs))} ms in no step`,
      title: 'Oracle counts no step for a function in the select list, for reading the query and planning it, and for the way of the rows to this app.',
    });
  }
  if (analyzed && isParallel) {
    marks.push({
      text: 'parallel',
      title: 'The query ran in parallel. Oracle gives only the numbers of the process that led it, so steps of the others have none.',
    });
  }
  if (marks.length > 0) {
    root.marks = marks;
  }

  return {
    plan: {
      server: 'Oracle',
      format: 'JSON',
      analyzed,
      root,
      planningMs: null,
      executionMs: elapsedMs,
      totalCost: root.totalCost,
      triggers: [],
      json: JSON.stringify(top, null, 2),
    },
  };
}

// What Oracle expects of a step is per start, but below a step that goes through partitions, or through the values of an IN list, it is for all
// of them together (measured on 21c and 23ai). What a nested loop or a filter starts for each row counts per start again, and so does a
// subquery that a step of a table or an index runs for each of its rows.
function rowsPerOf(step: Step, child: Step, index: number, loops: number | null, rowsPer: number | null): number | null {
  if (index > 0 && /^(NESTED LOOPS|FILTER)\b/.test(step.operation)) {
    return null;
  }
  // Below a table's step only the index that it reads through goes with it. Anything else there, and below an index, is a subquery.
  const readsThrough = /^(INDEX|BITMAP|DOMAIN INDEX)\b/.test(child.operation);
  if (/^(INDEX|BITMAP INDEX)\b/.test(step.operation) || (/^(TABLE ACCESS|MAT_VIEW)\b/.test(step.operation) && !readsThrough)) {
    return null;
  }
  if (index > 0 && step.operation === 'MERGE JOIN' && child.operation === 'SORT' && child['options'] === 'JOIN') {
    return rowsPer ?? loops;
  }
  return rowsPer ?? (/^(PARTITION|INLIST ITERATOR)\b/.test(step.operation) ? loops : null);
}

// Of MINUS, INTERSECT and their like Oracle measures everything but the statement itself, which then looks as if it had never run.
function startedRoot(root: Step, children: Step[]): Step {
  const main = children[children.length - 1];
  if (root['starts'] !== 0 || !main || !num(main['starts'])) {
    return root;
  }
  return { ...root, starts: 1, actualRows: main['actualRows'], elapsedMs: main['elapsedMs'], buffers: main['buffers'] };
}

// A step's own time is what its children's leave. But Oracle lists a subquery of a select list beside the part of the plan that runs it, before it, and
// counts its time there too (measured on 21c and 23ai: the buffers that are too many are exactly the subquery's). So both would look slow. That
// part can be another such subquery, or one branch of a UNION. The sign is that the children have read more buffers than the step above them. Then the subquery's time is taken off the step that ran it: the
// deepest one beside the subquery whose own buffers and time have room for it, and which reads no table itself. Where none is found, nothing changes.
// The largest subquery is looked at first, and only as long as buffers are too many: Oracle doesn't count every subquery above, and a small one
// of those, or a join's input, would take the room of the one that was counted.
function setOwnTimes(nodes: PlanNode[], buffers: ReadonlyMap<PlanNode, number>): void {
  const ownMs = new Map(nodes.map(node => [node, (node.totalMs ?? 0) - sum(node.children.map(child => child.totalMs ?? 0))]));
  const ownBuffers = new Map(nodes.map(node => [node, buffers.get(node)! - sum(node.children.map(child => buffers.get(child)!))]));
  const add = (map: Map<PlanNode, number>, node: PlanNode, value: number) => map.set(node, map.get(node)! + value);

  // From the bottom up, so that what is below a step is right before the step is looked at.
  for (const parent of [...nodes].reverse()) {
    if (parent.children.length < 2 || ownBuffers.get(parent)! >= 0) {
      continue;
    }
    const largestFirst = [...parent.children.slice(0, -1).entries()].sort(([, a], [, b]) => buffers.get(b)! - buffers.get(a)!);
    for (const [index, subquery] of largestFirst) {
      const reads = buffers.get(subquery)!;
      const ms = subquery.totalMs ?? 0;
      const fits = (node: PlanNode) => !readsItself(node) && ownBuffers.get(node)! >= reads && ownMs.get(node)! >= ms;
      const tooMany = ownBuffers.get(parent)! < 0;
      const host = tooMany && reads > 0 ? parent.children.slice(index + 1).map(later => deepest(later, fits)).find(found => found) : null;
      if (host) {
        add(ownMs, host, -ms);
        add(ownBuffers, host, -reads);
        add(ownMs, parent, ms);
        add(ownBuffers, parent, reads);
      }
    }
  }
  for (const node of nodes) {
    node.ownMs = Math.max(0, ownMs.get(node)!);
  }
}

const readsItself = (node: PlanNode) => /^(TABLE ACCESS|MAT_VIEW|INDEX|BITMAP INDEX|FIXED TABLE|EXTERNAL TABLE)\b/.test(node.label);

function deepest(node: PlanNode, fits: (node: PlanNode) => boolean): PlanNode | null {
  let found = fits(node) ? node : null;
  for (const child of node.children) {
    const below = deepest(child, fits);
    if (below && (!found || below.depth > found.depth)) {
      found = below;
    }
  }
  return found;
}

// "TABLE ACCESS FULL on FILM F": Oracle's words, and the alias without its query block ("F"@"SEL$1").
function labelOf(step: Step): string {
  const words = [step.operation, str(step['options'])].filter(Boolean).join(' ');
  const object = str(step['object']);
  const alias = /^"([^"]+)"@/.exec(str(step['alias']))?.[1] ?? '';
  return `${words}${object && ` on ${object}`}${object && alias && alias !== object ? ` ${alias}` : ''}`;
}

function detailsOf(step: Step): [string, string][] {
  const from = str(step['partitionStart']);
  const to = str(step['partitionStop']);
  const shown: Raw = { ...step, partitions: from === to ? from : `${from} to ${to}` };
  return DETAILS.map(([key, name]): [string, string] => [name, formatPlanValue(shown[key])]).filter(([, value]) => value !== '');
}

// "dynamic_sampling" -> "Dynamic sampling"
function noteName(name: string): string {
  const words = name === 'has_plsql' ? 'calls PL/SQL' : name.replace(/_/g, ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

import { CellValue } from '../../models/databaseCommand/result/cellValue';
import { markShares, misestimateOf, unreadable } from './queryPlan';
import type { PlanMark, PlanNode, PlanParseResult } from './queryPlan';
import { readXml } from './showplanXml';
import type { XmlElement } from './showplanXml';

// Reads SQL Server's showplan XML (docs/api.md, "plan") into the plan model of queryPlan.ts. The steps are SQL Server's
// operators (RelOp). Above them are rows that only group (PlanNode.group): the statement, a procedure or function it
// calls, and the batch when it has several statements. Statements without a plan (SET, PRINT, SELECT 1) are left out:
// with Explain Analyze SQL Server doesn't report them at all. The XML view has everything.

type Detail = [string, string];

// A longer value is cut in the details; the XML view has it whole.
const MAX_DETAIL = 2000;

// Parts of an operator that are shown another way, or are too long to help.
const NOT_DETAILS = new Set([
  'RelOp', 'Object', 'OutputList', 'Warnings', 'MemoryFractions', 'RunTimeInformation', 'RunTimePartitionSummary', 'InternalInfo',
]);

// A statement's numbers and hashes that only SQL Server itself can use.
const STATEMENT_NOISE = /^(StatementId|StatementCompId|StatementText|StatementSqlHandle|DatabaseContextSettingsId|ParentObjectId|StatementParameterizationType|BatchSqlHandle|.*Hash)$/;

const COMPARISONS: Record<string, string> = { EQ: '=', LT: '<', LE: '<=', GT: '>', GE: '>=', NE: '<>' };

export function parseShowplan(cell: CellValue): PlanParseResult {
  let document: ReturnType<typeof readXml>;
  try {
    document = readXml(typeof cell === 'string' ? cell : '');
  } catch (error) {
    return unreadable(error instanceof Error ? error.message : 'not valid XML.');
  }
  if (document.root.name !== 'ShowPlanXML') {
    return unreadable('unexpected format.');
  }

  const analyzed = document.indented.includes('<RunTimeInformation');
  const statements = groupsIn(document.root, analyzed);
  if (statements.length === 0) {
    return unreadable('it has no steps.');
  }
  const root = statements.length === 1
    ? statements[0]
    : groupNode(`Batch, ${statements.length} statements`, statements, analyzed);

  const steps: PlanNode[] = [];
  const place = (node: PlanNode, id: string, depth: number) => {
    node.id = id;
    node.depth = depth;
    if (!node.group) {
      steps.push(node);
    }
    node.children.forEach((child, index) => place(child, `${id}.${index}`, depth + 1));
  };
  place(root, '0', 0);
  markShares(steps, analyzed);

  const times = descendants(document.root, 'QueryTimeStats').map(stats => numberOf(stats, 'ElapsedTime') ?? 0);
  return {
    plan: {
      server: 'SQL Server',
      format: 'XML',
      analyzed,
      root,
      // The compile time is in the statement's details: for a plan from the cache it is an earlier run's, not this one's.
      planningMs: null,
      executionMs: analyzed && times.length > 0 ? sum(times) : null,
      totalCost: root.totalCost,
      triggers: [],
      json: document.indented,
    },
  };
}

// The rows for the statements, procedures, functions and plans inside an element, in their order.
function groupsIn(element: XmlElement, analyzed: boolean): PlanNode[] {
  return element.children.flatMap(child => {
    if (child.name === 'QueryPlan') {
      return child.children.filter(part => part.name === 'RelOp').map(step => stepNode(step, analyzed, false));
    }
    const inside = groupsIn(child, analyzed);
    if (inside.length === 0) {
      return [];
    }
    if (child.name.startsWith('Stmt')) {
      return [statementNode(child, inside, analyzed)];
    }
    if (child.name === 'StoredProc' || child.name === 'UDF') {
      const kind = child.name === 'UDF' ? 'Function' : 'Procedure';
      return [groupNode(`${kind} ${plainName(child.attributes.ProcName)}`, inside, analyzed)];
    }
    // Batch, Statements, the Condition, Then and Else of an IF, a cursor's plans: only what is inside counts.
    return inside;
  });
}

function groupNode(label: string, children: PlanNode[], analyzed: boolean): PlanNode {
  return {
    id: '', depth: 0, label, subplanName: null, group: true,
    estimatedRows: null, actualRows: null, loops: null, neverExecuted: false,
    totalCost: sum(children.map(child => child.totalCost)), ownCost: 0,
    totalMs: analyzed ? sum(children.map(child => child.totalMs ?? 0)) : null, ownMs: analyzed ? 0 : null,
    share: 0, level: null, misestimate: null, marks: [], details: [], children,
  };
}

function statementNode(element: XmlElement, children: PlanNode[], analyzed: boolean): PlanNode {
  const text = (element.attributes.StatementText ?? '').replace(/^[\s;]+/, '').trimEnd();
  const node = groupNode(shorten(text.replace(/\s+/g, ' '), 120) || (element.attributes.StatementType ?? 'Statement'), children, analyzed);

  // Its own plan; an IF's is its condition's, a cursor has one for each operation.
  const plans = element.children.flatMap(child =>
    child.name === 'QueryPlan' ? [child]
      : child.name === 'Condition' || child.name === 'CursorPlan' ? descendants(child, 'QueryPlan')
      : []);
  const warnings = plans.flatMap(warningsOf);
  const missing = plans.flatMap(missingIndexes);
  node.marks = [...warningMarks(warnings), ...missingIndexMarks(missing)];
  node.details = [
    ['Statement', shorten(text, MAX_DETAIL)],
    ...warnings.map((warning): Detail => ['Warning', warning]),
    ...missing,
    ...attributeDetails(element).filter(([key]) => !STATEMENT_NOISE.test(key)),
    ...plans.flatMap(plan => [...attributeDetails(plan), ...plan.children.flatMap(planPartDetails)]),
  ];
  return node;
}

function planPartDetails(part: XmlElement): Detail[] {
  switch (part.name) {
    case 'MemoryGrantInfo':
    case 'QueryTimeStats':
      return attributeDetails(part);
    case 'WaitStats':
      return part.children.map(({ attributes }) => [`Wait ${attributes.WaitType}`, `${attributes.WaitTimeMs} ms, ${attributes.WaitCount} times`]);
    case 'ParameterList':
      return part.children
        .filter(({ attributes }) => attributes.ParameterRuntimeValue !== undefined)
        .map(({ attributes }) => [`Parameter ${attributes.Column}`, shorten(attributes.ParameterRuntimeValue, MAX_DETAIL)]);
    default:
      return [];
  }
}

// repeated: on the inner side of a nested loop, where the step runs again for each outer row.
function stepNode(element: XmlElement, analyzed: boolean, repeated: boolean): PlanNode {
  const { PhysicalOp: physical = 'Unknown', LogicalOp: logical } = element.attributes;
  // The element that says what the operator does: IndexScan, Hash, NestedLoops, …. Its inputs are inside it.
  const work = element.children.find(child => !NOT_DETAILS.has(child.name));
  const inputs = work ? descendants(work, 'RelOp') : [];
  const inner = physical === 'Nested Loops' ? 1 : physical === 'Adaptive Join' ? 2 : -1;
  const children = inputs.map((input, index) => stepNode(input, analyzed, repeated || index === inner));
  // An adaptive join has an input for each way it may run. Only the one SQL Server expects is in the join's cost.
  const expected = element.attributes.EstimatedJoinType;
  const spare = physical === 'Adaptive Join' && expected ? children[expected === 'Nested Loops' ? 1 : 2] : undefined;
  if (spare) {
    clearCost(spare);
  }

  const objects = work?.children.filter(child => child.name === 'Object') ?? [];
  const threads = element.children.find(child => child.name === 'RunTimeInformation')?.children ?? [];
  const warnings = warningsOf(element);
  const totalCost = numberOf(element, 'EstimatedTotalSubtreeCost') ?? 0;
  const node: PlanNode = {
    id: '', depth: 0, label: stepLabel(element, physical, logical, objects[0]), subplanName: null,
    estimatedRows: numberOf(element, 'EstimateRows') ?? 0, actualRows: null, loops: null, neverExecuted: false,
    totalCost, ownCost: Math.max(0, totalCost - sum(children.map(child => (child === spare ? 0 : child.totalCost)))),
    totalMs: null, ownMs: null,
    share: 0, level: null, misestimate: null, marks: warningMarks(warnings),
    details: [
      ...warnings.map((warning): Detail => ['Warning', warning]),
      ...objects.map((object): Detail => ['Object', objectName(object)]),
      ...runtimeDetails(threads),
      ...(work?.children ?? [])
        .filter(child => !NOT_DETAILS.has(child.name))
        .map((child): Detail => [child.name, shorten(expressionText(child), MAX_DETAIL)])
        .filter(([, value]) => value !== ''),
      ...attributeDetails(element),
      ...(work ? attributeDetails(work) : []),
    ],
    children,
  };
  if (analyzed) {
    addActuals(node, threads, repeated);
  }
  return node;
}

function clearCost(node: PlanNode): void {
  node.ownCost = 0;
  node.children.forEach(clearCost);
}

// What really happened, in PostgreSQL's terms. Every thread has its own counters.
function addActuals(node: PlanNode, threads: XmlElement[], repeated: boolean): void {
  const childMs = sum(node.children.map(child => child.totalMs ?? 0));
  node.totalMs = childMs;
  node.ownMs = 0;
  if (threads.length === 0) {
    // SQL Server measured nothing here, such as for a Compute Scalar whose work another step does.
    return;
  }

  // Threads run side by side, so a step takes as long as its slowest thread; added up, their times would be more than
  // the user waited. In row mode a step's time includes its inputs', as in PostgreSQL; in batch mode it doesn't.
  const ms = Math.max(...threads.map(thread => numberOf(thread, 'ActualElapsedms') ?? 0));
  const batchMode = threads.some(thread => thread.attributes.ActualExecutionMode === 'Batch');
  node.totalMs = batchMode ? ms + childMs : ms;
  node.ownMs = Math.max(0, node.totalMs - childMs);

  // The estimate is for one execution, so the rows are too. Every thread counts an execution: four threads that share
  // one scan report four, but it is one scan, with the rows of all four. Only on the inner side of a nested loop are the
  // threads' executions really different ones.
  const executions = threads.map(thread => numberOf(thread, 'ActualExecutions') ?? 0);
  node.loops = repeated ? sum(executions) : Math.max(...executions);
  node.neverExecuted = node.loops === 0;
  // Rows a columnstore scan has already added up never leave it as rows, but it did read them.
  const rows = sum(threads.map(thread => (numberOf(thread, 'ActualRows') ?? 0) + (numberOf(thread, 'ActualLocallyAggregatedRows') ?? 0)));
  node.actualRows = node.neverExecuted ? 0 : rows / node.loops;
  // The step that fills a multi-statement function's table always reports 0 rows; the step reading the table has the count.
  const filled = node.label.startsWith('Table-valued function') && rows === 0;
  node.misestimate = node.neverExecuted || filled ? null : misestimateOf(node.estimatedRows ?? 0, node.actualRows);
}

// "Clustered Index Seek using PK_film on film f", "Hash Match (Left Outer Join)": in the order of PostgreSQL's labels.
function stepLabel(element: XmlElement, physical: string, logical: string | undefined, object: XmlElement | undefined): string {
  let label = logical && logical !== physical ? `${physical} (${logical})` : physical;
  if (element.attributes.Parallel === '1' && physical !== 'Parallelism') {
    label = `Parallel ${label}`;
  }
  if (object?.attributes.Table) {
    const { Table: table, Index: index, Alias: alias } = object.attributes;
    label += `${index ? ` using ${plainName(index)}` : ''} on ${plainName(table)}`;
    if (alias && alias !== table) {
      label += ` ${plainName(alias)}`;
    }
  }
  return label;
}

// The counters added up over the threads (the time: the slowest thread's), and how the rows were spread.
function runtimeDetails(threads: XmlElement[]): Detail[] {
  const totals = new Map<string, number>();
  for (const thread of threads) {
    for (const key of Object.keys(thread.attributes)) {
      const value = numberOf(thread, key);
      if (value !== null && key !== 'Thread') {
        const before = totals.get(key) ?? 0;
        totals.set(key, key === 'ActualElapsedms' ? Math.max(before, value) : before + value);
      }
    }
  }
  const details = [...totals]
    .filter(([key, value]) => value !== 0 || key === 'ActualRows' || key === 'ActualExecutions')
    .map(([key, value]): Detail => [key, formatText(String(value))]);
  const working = threads.filter(thread => (numberOf(thread, 'ActualExecutions') ?? 0) > 0);
  if (working.length > 1) {
    details.push(['Rows per thread', working.map(thread => formatText(thread.attributes.ActualRows ?? '0')).join(', ')]);
  }
  return details;
}

function warningsOf(element: XmlElement): string[] {
  return element.children
    .filter(child => child.name === 'Warnings')
    .flatMap(warnings => [
      ...Object.entries(warnings.attributes).filter(([, value]) => value === '1' || value === 'true').map(([key]) => words(key)),
      ...warnings.children.map(warningText),
    ])
    .map(text => shorten(text, MAX_DETAIL));
}

function warningText(warning: XmlElement): string {
  const { name, attributes } = warning;
  if (name === 'PlanAffectingConvert') {
    return `Type conversion that may affect the plan (${attributes.ConvertIssue}): ${attributes.Expression}`;
  }
  const rest = [
    ...Object.entries(attributes).map(([key, value]) => `${words(key).toLowerCase()} ${formatText(value)}`),
    expressionText(warning),
  ].filter(Boolean).join(', ');
  return rest ? `${words(name)}: ${rest}` : words(name);
}

function warningMarks(warnings: string[]): PlanMark[] {
  return warnings.length === 0
    ? []
    : [{ text: warnings.length === 1 ? 'warning' : `${warnings.length} warnings`, title: warnings.join('\n') }];
}

// The indexes SQL Server misses, each as the statement that makes it.
function missingIndexes(plan: XmlElement): Detail[] {
  return descendants(plan, 'MissingIndexGroup').flatMap(group => descendants(group, 'MissingIndex').map((index): Detail => {
    const columns = (...usages: string[]) => usages
      .flatMap(usage => index.children.filter(columnGroup => columnGroup.attributes.Usage === usage))
      .flatMap(columnGroup => columnGroup.children.map(column => column.attributes.Name))
      .join(', ');
    const include = columns('INCLUDE');
    return [
      `Missing index (impact ${Math.round(numberOf(group, 'Impact') ?? 0)} %)`,
      `CREATE INDEX [new_index] ON ${index.attributes.Schema}.${index.attributes.Table} (${columns('EQUALITY', 'INEQUALITY')})${include ? ` INCLUDE (${include})` : ''};`,
    ];
  }));
}

function missingIndexMarks(missing: Detail[]): PlanMark[] {
  return missing.length === 0 ? [] : [{ text: 'missing index', title: missing.map(([key, value]) => `${key}: ${value}`).join('\n') }];
}

// What a part of an operator says: its expressions as SQL Server writes them, or else its columns.
function expressionText(element: XmlElement): string {
  const { name, attributes, children } = element;
  if (attributes.ScalarString !== undefined) {
    return attributes.ScalarString;
  }
  if (name === 'ColumnReference') {
    return [attributes.Alias ?? attributes.Table, attributes.Column].filter(Boolean).join('.');
  }
  const textOf = (parts: XmlElement[]) => parts.map(expressionText).filter(Boolean);
  if (attributes.ScanType !== undefined) {
    // One side of a seek: which columns are compared with what.
    const part = (wanted: string) => textOf(children.filter(child => child.name === wanted)).join(', ');
    return `${part('RangeColumns')} ${COMPARISONS[attributes.ScanType] ?? attributes.ScanType} ${part('RangeExpressions')}`;
  }
  const parts = textOf(children);
  if (name === 'DefinedValue') {
    // Without a value it is only a column that is passed on.
    return parts.length > 1 ? `${parts[0]} = ${parts.slice(1).join(', ')}` : '';
  }
  if (name === 'OrderByColumn') {
    return parts.join(', ') + (attributes.Ascending === '0' || attributes.Ascending === 'false' ? ' DESC' : '');
  }
  return parts.join(name === 'SeekKeys' ? ' AND ' : ', ');
}

function attributeDetails(element: XmlElement): Detail[] {
  return Object.entries(element.attributes).map(([key, value]) => [key, shorten(formatText(value), MAX_DETAIL)]);
}

// "[lab].[dbo].[film].[PK_film] [f]": the names as SQL Server gives them.
function objectName({ attributes }: XmlElement): string {
  const name = [attributes.Database, attributes.Schema, attributes.Table, attributes.Index].filter(Boolean).join('.');
  return attributes.Alias ? `${name} ${attributes.Alias}` : name;
}

// "[my table]" without its brackets; a name of several parts stays as it is.
function plainName(name = ''): string {
  return /^\[(?:[^\]]|\]\])*\]$/.test(name) ? name.slice(1, -1).replace(/\]\]/g, ']') : name;
}

// The nearest elements of that name below this one; what is inside a found one isn't searched. A stack, because a plan's
// expressions can be nested deeper than a function may call itself.
function descendants(element: XmlElement, name: string): XmlElement[] {
  const found: XmlElement[] = [];
  const stack = [...element.children].reverse();
  while (stack.length > 0) {
    const next = stack.pop()!;
    if (next.name === name) {
      found.push(next);
    } else {
      for (let i = next.children.length - 1; i >= 0; i--) {
        stack.push(next.children[i]);
      }
    }
  }
  return found;
}

function numberOf(element: XmlElement, key: string): number | null {
  const value = Number(element.attributes[key] ?? NaN);
  return Number.isFinite(value) ? value : null;
}

function sum(values: number[]): number {
  return values.reduce((total, value) => total + value, 0);
}

// A whole number gets separators; the rest, such as a cost far below 0.001, stays as SQL Server writes it.
function formatText(value: string): string {
  return /^\d{4,15}$/.test(value) ? Number(value).toLocaleString('en-US') : value;
}

// "NoJoinPredicate" -> "No join predicate".
function words(name: string): string {
  const spaced = name.replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase();
  return spaced.charAt(0).toUpperCase() + spaced.slice(1);
}

function shorten(text: string, length: number): string {
  return text.length > length ? `${text.slice(0, length)}…` : text;
}

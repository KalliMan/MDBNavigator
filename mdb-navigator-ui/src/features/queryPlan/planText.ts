import { ASSISTANT_PLAN_MAX_LENGTH } from '../../models/assistant/assistantLimits';
import { formatPlanValue, formatShare } from './queryPlan';
import type { ParsedPlan, PlanNode } from './queryPlan';

// The plan as a short text for the AI assistant, made from the plan viewer's model, so one piece of code serves all servers. A plan can hold
// values that the user never wrote: MySQL and MariaDB read a table with one matching row while they plan and write what they found into the
// conditions, and every server shows the constants inside a view. Those become a "?" here, before anything leaves the browser.

type Server = ParsedPlan['server'];

// The details that go along, in this order. Anything else stays out, also a new key of a later server version, until somebody has looked at it.
const DETAILS: Record<Server, string[]> = {
  PostgreSQL: [
    'Index Cond', 'Recheck Cond', 'Hash Cond', 'Merge Cond', 'Join Filter', 'Filter', 'One-Time Filter', 'Rows Removed by Index Recheck',
    'Rows Removed by Join Filter', 'Rows Removed by Filter', 'Sort Key', 'Presorted Key', 'Sort Method', 'Sort Space Type', 'Sort Space Used',
    'Group Key', 'Hash Batches', 'Heap Fetches', 'Workers Launched', 'Shared Read Blocks', 'Temp Read Blocks', 'Temp Written Blocks',
  ],
  'SQL Server': [
    'Warning', 'Missing index', 'SeekPredicates', 'Predicate', 'HashKeysBuild', 'HashKeysProbe', 'ProbeResidual', 'Residual', 'OrderBy', 'GroupBy',
    'OuterReferences', 'ActualRowsRead', 'EstimatedRowsRead', 'Lookup', 'NonParallelPlanReason',
  ],
  // Its conditions are in the labels already.
  MySQL: ['table_name'],
  MariaDB: [
    'possible_keys', 'key', 'used_key_parts', 'index_condition', 'attached_condition', 'having_condition', 'r_filtered', 'sort_key', 'join_type',
  ],
  SQLite: [],
  Oracle: [
    'Access', 'Filter', 'Partitions', 'Distribution', 'Disk reads', 'Expected temp bytes', 'Temp bytes', 'Adaptive plan', 'Dynamic sampling',
    'Cardinality feedback', 'Calls PL/SQL',
  ],
};

// The server's own numbers: nothing in them to replace.
const NUMBERS = new Set([
  'Rows Removed by Index Recheck', 'Rows Removed by Join Filter', 'Rows Removed by Filter', 'Sort Space Used', 'Hash Batches', 'Heap Fetches',
  'Workers Launched', 'Shared Read Blocks', 'Temp Read Blocks', 'Temp Written Blocks', 'ActualRowsRead', 'EstimatedRowsRead', 'Lookup', 'r_filtered',
  'Partitions', 'Disk reads', 'Expected temp bytes', 'Temp bytes', 'Dynamic sampling',
]);

// "Missing index (impact 69 %)": the key goes on after its name.
const MISSING_INDEX = 'Missing index';

// A label or a detail. MySQL's labels hold whole conditions, so a list of a thousand values would be in one.
const MAX_PART = 300;

const ONLY_EXPENSIVE = 'Only the expensive steps are shown.';
const CUT = 'The plan is cut here.';

// Quoted names first, so nothing inside them counts as a value. A [ behind a word or a bracket begins no name: it is PostgreSQL's ARRAY['x'] or
// tags[1]. A quote that begins no string stands alone (see withoutForeignValues). $5.0000 is SQL Server's money, and 9. its number without decimals. Oracle writes .5, 12.5d and 3f.
const TOKENS = /"(?:[^"]|"")*"|`(?:[^`]|``)*`|(?<![\w\])"])\[(?:[^\]]|\]\])*\]|'(?:[^'\\]|\\[^']|'')*'|'|(?<![\w$])\$\d+\.\d+|(?<![\w.#$@])(?:0x[0-9a-f]+|(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?[fd]?)(?![\w.])/gi;

const unquoted = (token: string) => (token.length > 1 && /^['"]/.test(token) ? token.slice(1, -1) : token);

// The plan as the text that goes to the AI service, at most ASSISTANT_PLAN_MAX_LENGTH characters.
export function planText(plan: ParsedPlan, sql: string): string {
  const own = valuesIn(sql);
  const head = headOf(plan);
  const steps = stepsOf(plan.root);
  const triggers = plan.triggers.map(({ name, relation, ms, calls }) =>
    oneLine(`Trigger ${name}${relation ? ` on ${relation}` : ''}: ${formatPlanValue(ms)} ms, ${formatPlanValue(calls)} calls`));
  const lines = steps.map(node => lineOf(plan, node, own));

  const whole = [head, ...lines.map(line => line.full), ...triggers].join('\n');
  if (whole.length <= ASSISTANT_PLAN_MAX_LENGTH) {
    return whole;
  }

  // Too long: first the details of the cheap steps go, then those steps, then the end.
  const expensive = steps.map(isExpensive);
  const fewer = lines.map((line, index) => (expensive[index] ? line.full : line.short));
  const fewerDetails = [head, ...fewer, ...triggers].join('\n');
  if (fewerDetails.length <= ASSISTANT_PLAN_MAX_LENGTH) {
    return fewerDetails;
  }

  // An expensive step's ancestors stay, so its place in the plan can be seen. Backwards: a step comes before those below it.
  const kept = new Set<string>();
  for (let index = steps.length - 1; index >= 0; index--) {
    const node = steps[index];
    if (expensive[index] || node.children.some(child => kept.has(child.id))) {
      kept.add(node.id);
    }
  }
  const all = [head, ONLY_EXPENSIVE, ...fewer.filter((_, index) => kept.has(steps[index].id)), ...triggers];
  const onlyExpensive = all.join('\n');
  if (onlyExpensive.length <= ASSISTANT_PLAN_MAX_LENGTH) {
    return onlyExpensive;
  }

  const shown: string[] = [];
  let left = ASSISTANT_PLAN_MAX_LENGTH - CUT.length;
  for (const line of all) {
    left -= line.length + 1;
    if (left < 0) {
      break;
    }
    shown.push(line);
  }
  return [...shown, CUT].join('\n');
}

// Oracle 23 adds to a JSON condition a comment with the path once more, and in it the path's texts stand in double quotes, as names do (XE 21
// doesn't). So Oracle's comments go, wherever one stands outside a string and a name. A */ in the path Oracle writes as *\/.
const withoutComments = (text: string) => text.replace(/'(?:[^']|'')*'|"[^"]*"|\/\*.*?(?:\*\/|$)/gs, token => (token.startsWith('/*') ? '' : token));

// Exported for the tests. The text with every value that the SQL doesn't have as a ?.
// Where a string ends isn't always certain: PostgreSQL and SQL Server write 'C:\' for a value that ends with a backslash, MariaDB writes \\, and
// a text that was cut or a comment can have a quote without its partner. One wrong pair of quotes and all strings behind it would stand in the open.
// So when a quote is left over, everything from the first one on goes.
// rawQuotes: MySQL writes a value it has read as it is, with the quotes in it ('p' SECRET 'q' is one value). So as soon as one string isn't from
// the SQL, everything between the first and the last quote goes.
export function withoutForeignValues(text: string, sql: string, rawQuotes = false): string {
  return masked(text, valuesIn(sql), rawQuotes);
}

// The values in the user's SQL, without their quotes, so 150 there lets '150'::numeric in the plan stay. "x" is a text in MySQL, and the user's own
// everywhere.
function valuesIn(sql: string): ReadonlySet<string> {
  // Oracle writes the user's 0.5 as .5.
  return new Set([...sql.matchAll(TOKENS)].flatMap(([token]) => (/^0\.\d/.test(token) ? [token, token.slice(1)] : [unquoted(token)])));
}

function masked(text: string, own: ReadonlySet<string>, rawQuotes: boolean): string {
  const strings = [...text.matchAll(TOKENS)].filter(([token]) => token.startsWith("'"));
  if (strings.some(([token]) => token === "'")) {
    return `${replaceValues(text.slice(0, strings[0].index), own)}'?'…`;
  }
  // '' could be the beginning of a value that has quotes around it.
  if (rawQuotes && strings.some(([token]) => token === "''" || !own.has(unquoted(token)))) {
    return `${replaceValues(text.slice(0, strings[0].index), own)}'?'${replaceValues(text.slice(text.lastIndexOf("'") + 1), own)}`;
  }
  return replaceValues(text, own);
}

function replaceValues(text: string, own: ReadonlySet<string>): string {
  return text.replace(TOKENS, token => {
    if (!/^['$\d.]/.test(token) || own.has(unquoted(token))) {
      return token;
    }
    return token.startsWith("'") ? "'?'" : '?';
  });
}

// "PostgreSQL, measured, planning 0.4 ms, execution 512.3 ms"
function headOf(plan: ParsedPlan): string {
  if (plan.stepsOnly) {
    return `${plan.server}, steps only, not run`;
  }
  if (!plan.analyzed) {
    return `${plan.server}, estimated, not run, total cost ${formatPlanValue(plan.totalCost)}`;
  }
  return [
    plan.server, 'measured',
    ...(plan.planningMs !== null ? [`planning ${formatPlanValue(plan.planningMs)} ms`] : []),
    ...(plan.executionMs !== null ? [`execution ${formatPlanValue(plan.executionMs)} ms`] : []),
  ].join(', ');
}

// Depth-first, as the tree shows them.
function stepsOf(root: PlanNode): PlanNode[] {
  const steps: PlanNode[] = [];
  const stack = [root];
  while (stack.length > 0) {
    const node = stack.pop()!;
    steps.push(node);
    for (let i = node.children.length - 1; i >= 0; i--) {
      stack.push(node.children[i]);
    }
  }
  return steps;
}

// SQL Server's warnings and missing indexes are marks too.
function isExpensive(node: PlanNode): boolean {
  return node.level !== null || node.misestimate !== null || (node.marks?.length ?? 0) > 0;
}

function lineOf(plan: ParsedPlan, node: PlanNode, own: ReadonlySet<string>): { full: string; short: string } {
  const short = [
    '  '.repeat(node.depth) + labelOf(plan.server, node, own) + (node.subplanName ? ` (${oneLine(node.subplanName)})` : ''),
    ...numbersOf(plan, node),
  ];
  return { full: [...short, ...detailsOf(plan.server, node, own)].join(' | '), short: short.join(' | ') };
}

function labelOf(server: Server, node: PlanNode, own: ReadonlySet<string>): string {
  switch (server) {
    case 'PostgreSQL':
      // Only names.
      return part(node.label);
    case 'Oracle':
      // Oracle's words and names, never a value.
      return part(node.label) + (node.marks ?? []).map(mark => ` [${mark.text}]`).join('');
    case 'SQLite': {
      // Only a search names columns, and a view's or a CREATE TABLE … AS SELECT's can be called by its expression: coalesce(name,'nobody').
      const label = /^(SEARCH|BLOOM FILTER) /.test(node.label) ? masked(node.label, own, false) : node.label;
      return part(label) + (node.marks ?? []).map(mark => ` [${mark.text}]`).join('');
    }
    case 'SQL Server':
      // A statement, perhaps out of a procedure. Its comments go: a "don't" in one would upset the quotes, and the label has no line breaks, so a
      // -- takes the rest with it.
      return part(masked(node.group ? node.label.replace(/\/\*.*?(?:\*\/|$)|--.*$/gs, ' ') : node.label, own, false));
    default:
      return part(masked(node.label, own, server === 'MySQL'));
  }
}

function numbersOf(plan: ParsedPlan, node: PlanNode): string[] {
  if (plan.stepsOnly || node.group) {
    return [];
  }
  if (node.neverExecuted) {
    return ['never run'];
  }
  const { estimatedRows, actualRows, loops, ownMs, ownCost, share, misestimate } = node;
  const numbers: string[] = [];
  if (!plan.analyzed) {
    if (estimatedRows !== null) numbers.push(`rows ${formatPlanValue(estimatedRows)}`);
    numbers.push(`own cost ${formatPlanValue(ownCost)} (${formatShare(share)})`);
    return numbers;
  }
  if (estimatedRows !== null && actualRows !== null) {
    numbers.push(`rows ${formatPlanValue(estimatedRows)} -> ${formatPlanValue(actualRows)}`);
  } else if (estimatedRows !== null) {
    numbers.push(`expected rows ${formatPlanValue(estimatedRows)}`);
  } else if (actualRows !== null) {
    numbers.push(`actual rows ${formatPlanValue(actualRows)}`);
  }
  if (loops !== null) numbers.push(`loops ${formatPlanValue(loops)}`);
  if (ownMs !== null) numbers.push(`own ${formatPlanValue(ownMs)} ms (${formatShare(share)})`);
  if (misestimate) numbers.push(`off by ${formatPlanValue(misestimate.factor)}x`);
  return numbers;
}

function detailsOf(server: Server, node: PlanNode, own: ReadonlySet<string>): string[] {
  return DETAILS[server].flatMap(wanted => node.details
    .filter(([key, value]) => (wanted === MISSING_INDEX ? key.startsWith(wanted) : key === wanted) && value !== '' && value !== '0')
    // MySQL's labels have the alias, so the table's name is news unless the two are the same.
    .filter(([key, value]) => !(server === 'MySQL' && key === 'table_name' && hasWord(node.label, value)))
    // Replaced before it is cut: a string that was cut has no closing quote.
    .map(([key, value]) => {
      const text = server === 'Oracle' ? withoutComments(value) : value;
      return `${key}: ${part(NUMBERS.has(key) ? value : masked(text, own, server === 'MySQL'))}`;
    }));
}

function hasWord(text: string, word: string): boolean {
  return new RegExp(`(?<![\\w$])${word.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}(?![\\w$])`).test(text);
}

// A step is one line, whatever is in a name or a value.
function oneLine(text: string): string {
  return text.replace(/\s+/g, ' ').trim();
}

function part(text: string): string {
  const line = oneLine(text);
  return line.length > MAX_PART ? `${line.slice(0, MAX_PART)}…` : line;
}

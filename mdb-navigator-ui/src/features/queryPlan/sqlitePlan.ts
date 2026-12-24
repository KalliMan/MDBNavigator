import { CellValue } from '../../models/databaseCommand/result/cellValue';
import { unreadable } from './queryPlan';
import type { PlanMark, PlanNode, PlanParseResult } from './queryPlan';

// Reads SQLite's plan (docs/api.md, "plan"): the steps of EXPLAIN QUERY PLAN as a list of { id, parent, detail }, each after the one it
// belongs to. detail is SQLite's own text and is always shown as it is. SQLite says that this text can change with any version, so what is
// read out of it here, a mark and a sentence, is only an addition: a text that no rule knows gets neither.
// A name inside the text can hold anything, " USING INDEX " too. The worst it can do is a wrong mark.

interface Step { id: number; parent: number; detail: string }

const TREE_HINT = 'Tables that are joined stand on the same level, in the order in which they are read: for each row of one, SQLite looks into the next. '
  + 'SQLite gives no costs, row counts or times.';
const CHANGE_HINT = 'For a change, the steps also show the search for rows that refer to the changed ones by a foreign key, and what triggers read. '
  + "The lookup of the row that a new foreign key points to isn't listed.";
const NO_STEPS_HINT = 'SQLite lists no steps for this statement. That is usual for an INSERT with VALUES and for a DELETE of all rows.';

const ENDS_EARLY = ', unless something ends it early, such as a LIMIT';
const SMALL_TABLE = 'That is right for a small table, or when most of the rows are needed.';

const FULL_SCAN: PlanMark = {
  text: 'full scan',
  title: `Goes through all rows of the table (or of the query that this name stands for)${ENDS_EARLY}. ${SMALL_TABLE} `
    + 'On a large one, an index on the columns in WHERE or ON can let SQLite look up only the rows it needs. '
    + "In a change, this can be the search for rows that refer to the changed ones: an index on the foreign key's columns saves it.",
};
const INDEX_SCAN: PlanMark = {
  text: 'full index scan',
  title: `Goes through the whole index${ENDS_EARLY}, and fetches each row from the table. `
    + 'SQLite does this to get the rows in the order of the index, or because a partial index has only the rows that match.',
};
const COVERING_SCAN: PlanMark = {
  text: 'full index scan',
  title: `Goes through the whole index${ENDS_EARLY}. The index has every column that is needed, so the table itself isn't read. ${SMALL_TABLE}`,
};
const AUTOMATIC_INDEX: PlanMark = {
  text: 'automatic index',
  title: 'SQLite builds this index for this one statement and drops it afterwards. If this is a table, an index of your own on the columns in brackets saves that work. '
    + "The rows of a subquery, a view or a WITH query can't have one.",
};
const SORT: PlanMark = {
  text: 'temporary sort',
  title: 'SQLite collects the rows and sorts them before it goes on. An index in this order can save the sort.',
};
const PART_SORT: PlanMark = {
  text: 'temporary sort',
  title: 'The rows already come in the order of the first columns. SQLite collects those that are equal there and sorts them by the rest. An index with all the columns can save that.',
};
const DISTINCT: PlanMark = {
  text: 'temporary list',
  title: 'SQLite keeps every value it has seen, to leave out the repeated ones. An index on them can save the list.',
};

const RESULT_SCAN = 'Goes through the rows of a subquery, a view or a WITH query that has a step of its own in this plan.';
const MIN_MAX = 'Looks for the smallest or the largest value (min, max). It reads one row where the row number or an index has that order, and all rows otherwise. '
  + "SQLite doesn't say which.";

// What a step does, by its text. The first rule that fits counts. A step with a mark has the mark's title as its sentence.
const RULES: [RegExp, PlanMark | string][] = [
  [/^SCAN (CONSTANT ROW|\d+ CONSTANT ROWS?|\d+-ROW VALUES CLAUSE)$/, 'Rows that are made from the statement itself. This step reads no table.'],
  [/^(SCAN|SEARCH) .* VIRTUAL TABLE INDEX /s, "A virtual table, such as a full-text index, json_each or a PRAGMA's. Its own code finds the rows, and SQLite doesn't say how many it looks at."],
  [/^SCAN \((subquery|join)-\d+\)/, RESULT_SCAN],
  [/^SCAN .* USING COVERING INDEX /s, COVERING_SCAN],
  [/^SCAN .* USING INDEX /s, INDEX_SCAN],
  [/^SCAN /, FULL_SCAN],
  [/^SEARCH .* USING AUTOMATIC .*INDEX /s, AUTOMATIC_INDEX],
  [/^SEARCH .* USING (INTEGER )?PRIMARY KEY \(/s, 'Finds the rows by the primary key or the row number.'],
  [/^SEARCH .* USING COVERING INDEX .*\(/s, "Finds the rows through the index, by the columns in brackets. The index has every column that is needed, so the table itself isn't read."],
  [/^SEARCH .* USING INDEX .*\(/s, 'Finds the rows through the index, by the columns in brackets, and fetches them from the table.'],
  [/^SEARCH /, MIN_MAX],
  [/^USE TEMP B-TREE FOR (DISTINCT$|.*\(DISTINCT\)$)/s, DISTINCT],
  [/^USE TEMP B-TREE FOR LAST /, PART_SORT],
  [/^USE TEMP B-TREE FOR /, SORT],
  [/^MULTI-INDEX OR$/, 'Each part of an OR is looked up by itself. A row that is found twice counts once.'],
  [/^INDEX \d+$/, 'One part of the OR.'],
  [/BLOOM FILTER/, 'A small filter in memory. It skips most of the rows that have no partner before they are looked up.'],
  [/^CO-ROUTINE /, 'A subquery, a view or a WITH query. Its rows are made one by one, when the step that reads them asks.'],
  [/^MATERIALIZE /, 'A subquery, a view or a WITH query. Its rows are made first and kept while the statement runs.'],
  [/^CORRELATED .*SUBQUERY \d+$/s, 'A subquery that uses columns of the query around it, so it can run again for each of its rows.'],
  [/^REUSE .*SUBQUERY \d+$/s, 'Uses the result of the subquery with this number again.'],
  [/^LIST SUBQUERY \d+$/, 'The list of an IN. It is made once and kept.'],
  [/^SCALAR SUBQUERY \d+$/, 'A subquery that gives one value. It runs once.'],
  [/ FOR IN-OPERATOR$/, 'The list of an IN is not made: each value is looked up in the table or the index itself.'],
  [/^COMPOUND QUERY$/, 'Several queries, one after the other.'],
  [/^MERGE \(/, 'Two queries that are read in the same order, side by side, and put together.'],
  [/^(LEFT|RIGHT)$/, 'One of the two queries that are put together.'],
  [/^LEFT-MOST SUBQUERY$/, 'The first of the queries.'],
  [/^UNION ALL$/, 'The next of the queries. Its rows are added as they are.'],
  [/^SETUP$/, 'The first rows of a recursive WITH query.'],
  [/^RECURSIVE STEP$/, 'Runs for each row that the recursive WITH query has made, and makes the next ones.'],
  [/^RIGHT-JOIN /, 'After the join: the rows of this table that found no partner.'],
  [/^-- TRIGGER /, 'A trigger that the statement fires, or that another trigger in this plan fires. The steps in it run each time.'],
  [/^-- FOREIGN KEY ACTION$/, 'What ON DELETE or ON UPDATE of a foreign key does, for each row that is deleted or gets another key.'],
];

export function parseSqlitePlan(cell: CellValue): PlanParseResult {
  let steps: unknown = cell;
  if (typeof cell === 'string') {
    try {
      steps = JSON.parse(cell);
    } catch (error) {
      return unreadable(error instanceof Error ? error.message : 'not valid JSON.');
    }
  }
  if (!Array.isArray(steps) || !steps.every(isStep)) {
    return unreadable('unexpected format.');
  }

  // SQLite can give several steps at the top, and the tree has one: a row that stands for the statement.
  const root = nodeOf(steps.length === 0 ? 'No steps' : 'Query plan', '0', 0,
    steps.length === 0 ? [['What it means', NO_STEPS_HINT]] : [['How to read it', TREE_HINT], ['Changes', CHANGE_HINT]]);
  root.group = true;

  // By id, to go up from a step. Only those that come after their parent, as all of the server's do, so going up always ends.
  const byId = new Map(steps.filter(step => step.parent < step.id).map(step => [step.id, step]));
  // The trigger or foreign key action that a step belongs to, 0 for the statement itself: a name counts only within one of them.
  const programOf = (id: number) => {
    let step = byId.get(id);
    while (step && step.parent !== 0) step = byId.get(step.parent);
    return step?.detail.startsWith('-- ') ? step.id : 0;
  };
  const made = new Set<string>();
  const kept = new Set<string>();
  for (const { id, parent, detail } of steps) {
    const found = /^(CO-ROUTINE|MATERIALIZE) (.+)$/s.exec(detail);
    if (found) made.add(`${parent} ${found[2]}`);
    if (found?.[1] === 'MATERIALIZE') kept.add(`${programOf(id)} ${found[2]}`);
  }
  // "SCAN x" reads the step x beside it. Without one, and inside the step x, it is the table x, but for a recursive WITH query,
  // which reads its own rows. Elsewhere only a MATERIALIZE can be meant: its rows are kept, a CO-ROUTINE's go to the step beside it.
  const isResult = (name: string, parent: number) => {
    if (made.has(`${parent} ${name}`)) return true;
    let recursive = false;
    for (let step = byId.get(parent); step; step = byId.get(step.parent)) {
      if (step.detail === 'RECURSIVE STEP') recursive = true;
      if (step.detail === `CO-ROUTINE ${name}` || step.detail === `MATERIALIZE ${name}`) return recursive;
    }
    return kept.has(`${programOf(parent)} ${name}`);
  };
  const nodes = new Map<number, PlanNode>([[0, root]]);
  for (const { id, parent, detail } of steps) {
    // A step whose parent isn't there still shows, at the top.
    const above = nodes.get(parent) ?? root;
    const [meaning, mark] = meaningOf(detail, name => isResult(name, parent));
    const node = nodeOf(detail, `${above.id}.${above.children.length}`, above.depth + 1, meaning ? [['What it does', meaning]] : []);
    if (mark) {
      node.marks = [mark];
    }
    above.children.push(node);
    nodes.set(id, node);
  }

  return {
    plan: {
      server: 'SQLite', format: 'Text', analyzed: false, stepsOnly: true, root,
      planningMs: null, executionMs: null, totalCost: 0, triggers: [], json: planText(root),
    },
  };
}

function isStep(value: unknown): value is Step {
  const step = value as Step | null;
  return typeof step === 'object' && step !== null && typeof step.id === 'number' && typeof step.parent === 'number' && typeof step.detail === 'string';
}

// isResult: whether a name is that of a subquery, view or WITH query that has a step of its own. SQLite writes "SCAN x" for them as for a table.
// It writes the alias where there is one, and then the two can't be told apart: FULL_SCAN's sentence says so.
function meaningOf(detail: string, isResult: (name: string) => boolean): [string | null, PlanMark | null] {
  if (isResult(/^SCAN (.+?)(?: EXISTS)?(?: LEFT-JOIN)?$/s.exec(detail)?.[1] ?? '')) {
    return [RESULT_SCAN, null];
  }
  const found = RULES.find(([pattern]) => pattern.test(detail))?.[1];
  return found === undefined ? [null, null] : typeof found === 'string' ? [found, null] : [found.title, found];
}

function nodeOf(label: string, id: string, depth: number, details: [string, string][]): PlanNode {
  return {
    id, depth, label, subplanName: null, details, children: [],
    estimatedRows: null, actualRows: null, loops: null, neverExecuted: false,
    totalCost: 0, ownCost: 0, totalMs: null, ownMs: null, share: 0, level: null, misestimate: null,
  };
}

// The plan as SQLite's own program, sqlite3, prints it, so it can be compared or sent to somebody.
function planText(root: PlanNode): string {
  const lines = ['QUERY PLAN'];
  const visit = (node: PlanNode, before: string) => node.children.forEach((child, index) => {
    const last = index === node.children.length - 1;
    lines.push(`${before}${last ? '`--' : '|--'}${child.label}`);
    visit(child, before + (last ? '   ' : '|  '));
  });
  visit(root, '');
  return lines.join('\n');
}

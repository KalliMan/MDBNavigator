import { describe, expect, it } from 'vitest';
import { visiblePlanRows } from './queryPlan';
import type { ParsedPlan, PlanNode } from './queryPlan';
import { parseShowplan } from './showplan';
import { readXml } from './showplanXml';

// The XML below is cut from what SQL Server 2022 really sends.
const NAMESPACE = 'xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Version="1.564" Build="16.0.4265.3"';

const showplan = (...statements: string[]) =>
  `<ShowPlanXML ${NAMESPACE}><BatchSequence><Batch><Statements>${statements.join('')}</Statements></Batch></BatchSequence></ShowPlanXML>`;

const statement = (text: string, plan: string, inQueryPlan = '') =>
  `<StmtSimple StatementText="${text}" StatementId="1" StatementType="SELECT" StatementSubTreeCost="9">${
    plan ? `<QueryPlan DegreeOfParallelism="1" CompileTime="3">${inQueryPlan}${plan}</QueryPlan>` : ''}</StmtSimple>`;

interface Step { logical?: string; rows?: number; cost?: number; threads?: string; parts?: string; inputs?: string; parallel?: boolean; more?: string }

const step = (physical: string, { logical = physical, rows = 1, cost = 1, threads, parts = '', inputs = '', parallel = false, more = '' }: Step = {}) =>
  `<RelOp NodeId="0" PhysicalOp="${physical}" LogicalOp="${logical}" EstimateRows="${rows}" EstimatedTotalSubtreeCost="${cost}" Parallel="${parallel ? 1 : 0}" ${more}>` +
  `<OutputList><ColumnReference Column="id"></ColumnReference></OutputList>${parts.startsWith('<Warnings') ? parts : ''}` +
  (threads ? `<RunTimeInformation>${threads}</RunTimeInformation>` : '') +
  `<Work>${parts.startsWith('<Warnings') ? '' : parts}${inputs}</Work></RelOp>`;

const thread = (number: number, rows: number, executions: number, ms: number, more = 'ActualExecutionMode="Row"') =>
  `<RunTimeCountersPerThread Thread="${number}" ActualRows="${rows}" ActualExecutions="${executions}" ActualElapsedms="${ms}" ${more}></RunTimeCountersPerThread>`;

function read(xml: string): ParsedPlan {
  const result = parseShowplan(xml);
  if ('error' in result) {
    throw new Error(result.error);
  }
  return result.plan;
}

const rowsOf = (plan: ParsedPlan) => visiblePlanRows(plan.root, new Set());
const labels = (plan: ParsedPlan) => rowsOf(plan).map(node => '  '.repeat(node.depth) + node.label);
const named = (plan: ParsedPlan, label: string): PlanNode => rowsOf(plan).find(node => node.label === label)!;
const detail = (node: PlanNode, name: string) => node.details.find(([key]) => key === name)?.[1];

describe('readXml', () => {
  it('reads elements and attributes, and the entities in them', () => {
    const { root, indented } = readXml(`<a x="1 &lt; 2 &amp;&amp; &quot;b&quot;" y='&#x41;&#66;'><b/><c z=""></c></a>`);

    expect(root.attributes).toEqual({ x: '1 < 2 && "b"', y: 'AB' });
    expect(root.children.map(child => child.name)).toEqual(['b', 'c']);
    expect(indented).toBe(`<a x="1 &lt; 2 &amp;&amp; &quot;b&quot;" y='&#x41;&#66;'>\n  <b/>\n  <c z="">\n  </c>\n</a>`);
  });

  it('decodes once, so text that looks like an entity stays text', () => {
    expect(readXml('<a x="&amp;lt;b&amp;gt;"/>').root.attributes.x).toBe('&lt;b&gt;');
  });

  it.each([
    ['a DOCTYPE', '<!DOCTYPE a [<!ENTITY x SYSTEM "file:///c:/secret">]><a/>'],
    ['a processing instruction', '<?xml-stylesheet href="x"?><a/>'],
    ['CDATA', '<a><![CDATA[x]]></a>'],
    ['two roots', '<a/><b/>'],
    ['nothing', ''],
    ['something else', 'not a plan'],
  ])('refuses %s', (_, xml) => {
    expect(() => readXml(xml)).toThrow('unexpected format.');
  });

  it('refuses XML that is cut off or crossed', () => {
    expect(() => readXml('<a><b></b>')).toThrow('it is cut off.');
    expect(() => readXml('<a><b></a></b>')).toThrow('unexpected </a>.');
  });
});

describe('parseShowplan', () => {
  it('reads one statement: its text above, its operators below', () => {
    const seek = step('Clustered Index Seek', {
      rows: 3, cost: 0.25,
      parts: '<Object Database="[lab]" Schema="[dbo]" Table="[my ]] table]" Index="[PK_t]" Alias="[m]" Storage="RowStore"></Object>' +
        '<SeekPredicates><SeekPredicateNew><SeekKeys><EndRange ScanType="LT"><RangeColumns><ColumnReference Table="[t]" Alias="[m]" Column="id"></ColumnReference></RangeColumns>' +
        '<RangeExpressions><ScalarOperator ScalarString="(5)"><Const ConstValue="(5)"></Const></ScalarOperator></RangeExpressions></EndRange></SeekKeys></SeekPredicateNew></SeekPredicates>',
    });
    const plan = read(showplan(statement(';&#xd;&#xa;select *&#xa;  from t', step('Hash Match', { logical: 'Left Outer Join', rows: 40, cost: 1, inputs: seek }))));

    expect(labels(plan)).toEqual(['select * from t', '  Hash Match (Left Outer Join)', '    Clustered Index Seek using PK_t on my ] table m']);
    expect(plan).toMatchObject({ server: 'SQL Server', format: 'XML', analyzed: false, planningMs: null, executionMs: null, totalCost: 1, triggers: [] });
    expect(plan.json).toContain('\n    <Batch>\n');
    const [group, join, scan] = rowsOf(plan);
    expect(group).toMatchObject({ id: '0', depth: 0, group: true, estimatedRows: null, share: 0 });
    expect(detail(group, 'Statement')).toBe('select *\n  from t');
    expect(detail(group, 'CompileTime')).toBe('3');
    expect(join).toMatchObject({ id: '0.0', depth: 1, estimatedRows: 40, actualRows: null, loops: null, ownCost: 0.75, share: 0.75, level: 'high' });
    expect(scan).toMatchObject({ id: '0.0.0', depth: 2, ownCost: 0.25, share: 0.25, level: 'medium' });
    expect(detail(scan, 'Object')).toBe('[lab].[dbo].[my ]] table].[PK_t] [m]');
    expect(detail(scan, 'SeekPredicates')).toBe('[m].id < (5)');
    expect(detail(scan, 'OutputList')).toBeUndefined();
  });

  it('puts several statements under the batch, with shares of the whole batch, and leaves out those without a plan', () => {
    const plan = read(showplan(
      statement('select 1', step('Table Scan', { cost: 3 })),
      statement('print 1', ''),
      statement('select 2', step('Index Scan', { cost: 1 }))));

    expect(labels(plan)).toEqual(['Batch, 2 statements', '  select 1', '    Table Scan', '  select 2', '    Index Scan']);
    expect(plan.totalCost).toBe(4);
    expect(named(plan, 'Table Scan').share).toBe(0.75);
    expect(named(plan, 'Index Scan').share).toBe(0.25);
  });

  it('shows what an IF, a procedure, a function and a cursor hold', () => {
    const plan = read(showplan(
      `<StmtCond StatementText="if exists(select 1 from t)"><Condition><QueryPlan>${step('Constant Scan')}</QueryPlan></Condition>` +
        `<Then><Statements>${statement('delete t', step('Table Delete'))}</Statements></Then><Else><Statements>${statement('print 2', '')}</Statements></Else></StmtCond>`,
      `<StmtSimple StatementText="exec p"><StoredProc ProcName="[my proc]"><Statements>${statement('select 3', step('Table Scan'))}</Statements></StoredProc></StmtSimple>`,
      `<StmtSimple StatementText="select f()"><QueryPlan>${step('Compute Scalar')}</QueryPlan><UDF ProcName="[lab].[dbo].[f]"><Statements>${statement('select 4', step('Top'))}</Statements></UDF></StmtSimple>`,
      `<StmtCursor StatementText="declare c cursor"><CursorPlan CursorName="c"><Operation OperationType="FetchQuery"><QueryPlan>${step('Sort')}</QueryPlan></Operation></CursorPlan></StmtCursor>`));

    expect(labels(plan)).toEqual([
      'Batch, 4 statements',
      '  if exists(select 1 from t)', '    Constant Scan', '    delete t', '      Table Delete',
      '  exec p', '    Procedure my proc', '      select 3', '        Table Scan',
      '  select f()', '    Compute Scalar', '    Function [lab].[dbo].[f]', '      select 4', '        Top',
      '  declare c cursor', '    Sort',
    ]);
  });

  it('reads an actual plan: own time, and rows for each execution on the inner side of a nested loop', () => {
    const plan = read(showplan(statement('select 1',
      step('Nested Loops', {
        logical: 'Inner Join', rows: 100, threads: thread(0, 100, 1, 50),
        inputs: step('Table Scan', { rows: 100, threads: thread(0, 100, 1, 10) }) +
          step('Index Seek', { rows: 1, threads: thread(0, 200, 100, 30) }),
      }), '<QueryTimeStats ElapsedTime="52" CpuTime="40"></QueryTimeStats><WaitStats><Wait WaitType="CXPACKET" WaitTimeMs="7" WaitCount="2"></Wait></WaitStats>')));

    expect(plan).toMatchObject({ analyzed: true, executionMs: 52, planningMs: null });
    expect(named(plan, 'Nested Loops (Inner Join)')).toMatchObject({ actualRows: 100, loops: 1, totalMs: 50, ownMs: 10, share: 0.2 });
    expect(named(plan, 'Index Seek')).toMatchObject({ actualRows: 2, loops: 100, ownMs: 30, misestimate: null });
    expect(detail(named(plan, 'Index Seek'), 'ActualRows')).toBe('200');
    expect(detail(plan.root, 'ElapsedTime')).toBe('52');
    expect(detail(plan.root, 'Wait CXPACKET')).toBe('7 ms, 2 times');
  });

  it('adds up the rows of parallel threads, but takes the time of the slowest', () => {
    const plan = read(showplan(statement('select 1', step('Table Scan', {
      rows: 1000, parallel: true, threads: thread(0, 0, 0, 0) + thread(1, 600, 1, 40) + thread(2, 400, 1, 25),
    }))));

    const scan = named(plan, 'Parallel Table Scan');
    expect(scan).toMatchObject({ actualRows: 1000, loops: 1, ownMs: 40, misestimate: null });
    expect(detail(scan, 'ActualElapsedms')).toBe('40');
    expect(detail(scan, 'Rows per thread')).toBe('600, 400');
  });

  it('knows that in batch mode a step measures only its own time, and that a columnstore scan can add rows up itself', () => {
    const batch = 'ActualExecutionMode="Batch"';
    const plan = read(showplan(statement('select 1', step('Hash Match', {
      logical: 'Aggregate', rows: 50, threads: thread(0, 50, 1, 5, batch),
      inputs: step('Columnstore Index Scan', { rows: 5000, threads: thread(0, 0, 1, 15, `${batch} ActualLocallyAggregatedRows="5000"`) }),
    }))));

    expect(named(plan, 'Hash Match (Aggregate)')).toMatchObject({ totalMs: 20, ownMs: 5, share: 0.25 });
    expect(named(plan, 'Columnstore Index Scan')).toMatchObject({ actualRows: 5000, ownMs: 15, misestimate: null });
  });

  it('marks a wrong estimate, a step never run, and a step without measurements by its estimate only', () => {
    const plan = read(showplan(statement('select 1', step('Nested Loops', {
      logical: 'Inner Join', rows: 2, threads: thread(0, 500, 1, 9),
      inputs: step('Compute Scalar', { rows: 7, inputs: step('Table Scan', { rows: 90000, threads: thread(0, 30, 1, 4) }) }) +
        step('Index Seek', { rows: 5, threads: thread(0, 0, 0, 0) }),
    }))));

    expect(named(plan, 'Nested Loops (Inner Join)').misestimate).toEqual({ factor: 250, direction: 'under' });
    expect(named(plan, 'Table Scan').misestimate).toEqual({ factor: 3000, direction: 'over' });
    expect(named(plan, 'Index Seek')).toMatchObject({ neverExecuted: true, loops: 0, actualRows: 0, misestimate: null });
    expect(named(plan, 'Compute Scalar')).toMatchObject({ estimatedRows: 7, actualRows: null, loops: null, neverExecuted: false, totalMs: 4, ownMs: 0 });
  });

  it.each([
    ['Nested Loops', 0, 2],
    ['Hash Match', 3, 0],
  ])('counts only the input an adaptive join is expected to use: %s', (expected, scanCost, seekCost) => {
    const plan = read(showplan(statement('select 1', step('Adaptive Join', {
      logical: 'Inner Join', cost: 6, more: `EstimatedJoinType="${expected}" IsAdaptive="1"`,
      inputs: step('Clustered Index Seek', { cost: 1 }) + step('Filter', { cost: 3, inputs: step('Table Scan', { cost: 3 }) }) + step('Index Seek', { cost: 2 }),
    }))));

    expect(named(plan, 'Table Scan')).toMatchObject({ totalCost: 3, ownCost: scanCost });
    expect(named(plan, 'Index Seek')).toMatchObject({ totalCost: 2, ownCost: seekCost });
    expect(named(plan, 'Adaptive Join (Inner Join)').ownCost).toBe(6 - 1 - scanCost - seekCost);
  });

  it('does not mark the rows of a step that fills the table of a function', () => {
    const plan = read(showplan(statement('select 1', step('Sequence', {
      threads: thread(0, 5, 1, 2),
      inputs: step('Table-valued function', { rows: 100, threads: thread(0, 0, 1, 1) }) + step('Table Scan', { rows: 100, threads: thread(0, 0, 1, 1) }),
    }))));

    expect(named(plan, 'Table-valued function').misestimate).toBeNull();
    expect(named(plan, 'Table Scan').misestimate).toEqual({ factor: 100, direction: 'over' });
  });

  it('shows warnings and missing indexes', () => {
    const inPlan = '<Warnings><PlanAffectingConvert ConvertIssue="Seek Plan" Expression="CONVERT_IMPLICIT(nvarchar(20),[t].[code],0)=N&apos;x&apos;"></PlanAffectingConvert></Warnings>' +
      '<MissingIndexes><MissingIndexGroup Impact="68.7"><MissingIndex Database="[lab]" Schema="[dbo]" Table="[t]">' +
      '<ColumnGroup Usage="INEQUALITY"><Column Name="[b]" ColumnId="2"></Column></ColumnGroup><ColumnGroup Usage="EQUALITY"><Column Name="[a]" ColumnId="1"></Column></ColumnGroup>' +
      '<ColumnGroup Usage="INCLUDE"><Column Name="[c]" ColumnId="3"></Column></ColumnGroup></MissingIndex></MissingIndexGroup></MissingIndexes>';
    const plan = read(showplan(statement('select 1', step('Sort', {
      parts: '<Warnings NoJoinPredicate="true"><SpillToTempDb SpillLevel="8" SpilledThreadCount="12"></SpillToTempDb></Warnings>',
    }), inPlan)));

    const index = 'CREATE INDEX [new_index] ON [dbo].[t] ([a], [b]) INCLUDE ([c]);';
    expect(plan.root.marks).toEqual([
      { text: 'warning', title: "Type conversion that may affect the plan (Seek Plan): CONVERT_IMPLICIT(nvarchar(20),[t].[code],0)=N'x'" },
      { text: 'missing index', title: `Missing index (impact 69 %): ${index}` },
    ]);
    expect(detail(plan.root, 'Missing index (impact 69 %)')).toBe(index);
    expect(named(plan, 'Sort').marks).toEqual([
      { text: '2 warnings', title: 'No join predicate\nSpill to temp db: spill level 8, spilled thread count 12' },
    ]);
  });

  it('reads an expression nested deeper than a function may call itself', () => {
    const depth = 50_000;
    const parts = `<Predicate>${'<ScalarOperator ScalarString="deep">'.repeat(depth)}${'</ScalarOperator>'.repeat(depth)}</Predicate>`;
    const plan = read(showplan(statement('select 1', step('Filter', { parts }))));

    expect(detail(named(plan, 'Filter'), 'Predicate')).toBe('deep');
  });

  it.each([
    ['not XML', 'Msg 208', 'unexpected format.'],
    ['other XML', '<html></html>', 'unexpected format.'],
    ['a cut-off plan', showplan(statement('select 1', step('Top'))).slice(0, -20), 'unexpected format.'],
    ['a plan without steps', showplan(statement('print 1', '')), 'it has no steps.'],
    ['no cell', null, 'unexpected format.'],
  ])("says so when it can't read %s", (_, cell, reason) => {
    expect(parseShowplan(cell)).toEqual({ error: `The plan couldn't be read: ${reason}` });
  });
});

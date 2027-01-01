using MDBNavigator.Providers.Abstractions;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace MDBNavigator.Providers.Oracle
{
    // One step of a plan, as both of Oracle's tables have it. Of a step that wasn't measured the second half is null. Of the numbers only
    // ElapsedMs is the app's own (the server counts microseconds), and it holds what is below the step and all of its starts.
    internal sealed record OraclePlanStep(int Id, int? Parent, string Operation, string? Options, string? Owner, string? Object, string? Alias, string? ObjectType,
        double? Cost, double? Rows, double? Bytes, double? TempSpace, string? PartitionStart, string? PartitionStop, string? Distribution,
        string? Access, string? Filter,
        double? Starts = null, double? ActualRows = null, double? ElapsedMs = null, double? Buffers = null, double? Reads = null, double? Writes = null,
        double? Memory = null, double? TempUsed = null);

    // What a plan request may hold, what is sent for it, and the JSON that the UI reads. Pure, so it has unit tests; OracleQueryRunner.StreamPlan
    // talks to the server. Rules (spec, "Plan viewer (2.21h)"):
    // - Exactly one statement.
    // - Explain runs nothing, so it takes what the server can explain: queries, changes, CREATE TABLE … AS and CREATE INDEX. What else
    //   begins with CREATE or ALTER the server refuses itself.
    // - Explain Analyze runs the statement, so it takes only a query, and that in a read-only transaction.
    internal static class OracleExplain
    {
        internal const string Format = "oracle-json";

        internal const string NoStatementMessage = "There is no statement to explain.";
        internal const string SeveralStatementsMessage = "Explain works on one statement at a time. Select the statement you want to explain.";
        internal const string AlreadyExplainMessage = "This is already an EXPLAIN PLAN statement. Remove EXPLAIN PLAN FOR to see its plan here, or use Run.";
        internal const string NotExplainableMessage =
            "Explain works on SELECT, WITH, INSERT, UPDATE, DELETE, MERGE, CREATE TABLE … AS SELECT and CREATE INDEX. Select the statement you want to explain, or use Run for this one.";
        internal const string NotForAnalyzeMessage =
            "Explain Analyze runs the statement, so it takes only queries: SELECT and WITH. Use Explain for this one, which shows the plan without running it.";
        internal const string NoRightToAnalyzeMessage =
            "Explain Analyze reads what each step did from two of Oracle's views, and this user may not read them. An administrator can allow it, as SYS:\n"
            + "GRANT SELECT ON SYS.V_$SESSION TO <user>;\nGRANT SELECT ON SYS.V_$SQL_PLAN_STATISTICS_ALL TO <user>;\n"
            + "The role SELECT_CATALOG_ROLE has both. The query was not run. Explain needs no such right.";
        internal const string NoPlanTableMessage =
            "Oracle keeps a plan in its temporary table SYS.PLAN_TABLE$, and this user may not use it. Every user may unless an administrator took that away. To give it back, as SYS:\n"
            + "GRANT SELECT, INSERT, UPDATE, DELETE ON SYS.PLAN_TABLE$ TO PUBLIC;";
        internal const string NoStatisticsMessage = "The query ran, but the server no longer has its plan. Run Explain Analyze again.";

        internal const int NoRightUnderneath = 1039;
        internal const int NotExplained = 900;
        internal const string NotExplainedHint =
            "Of the statements that begin with CREATE or ALTER, Oracle explains only CREATE TABLE … AS SELECT, CREATE INDEX and ALTER INDEX … REBUILD. Nothing was run.";
        internal const string UnderlyingHint =
            "To explain a query on a view, Oracle asks for the right to read the tables behind it too. Explain Analyze doesn't need that.";
        internal const string ReadOnlyHint = "Explain Analyze runs the query in a read-only transaction. Leave FOR UPDATE out, or use Explain.";
        internal const string JustChangedHint =
            "In a read-only transaction Oracle doesn't read a table that was created or changed a moment ago. Run Explain Analyze again.";

        // ORA-01456: what would write, or lock rows. ORA-01466: for about a second after a CREATE TABLE (tried).
        internal static string? AnalyzeHint(int number) => number switch
        {
            1456 => ReadOnlyHint,
            1466 => JustChangedHint,
            _ => null
        };

        // The full name: a schema can have an old PLAN_TABLE of its own, which plain EXPLAIN PLAN would take. The rows are seen only by this
        // session, which has no others, and are rolled back with the run.
        internal const string Prefix = "explain plan set statement_id = 'MDBNavigator' into sys.plan_table$ for ";

        // With the numbers as doubles: Oracle gives some of them up to 38 digits. No names with a ":"; the driver would take them for parameters.
        private const string Columns = """
            id, parent_id, operation, options, object_owner, object_name, object_alias, object_type, to_binary_double(cost), to_binary_double(cardinality),
            to_binary_double(bytes), to_binary_double(temp_space), partition_start, partition_stop, distribution, access_predicates, filter_predicates, other_xml
            """;

        internal const int EstimateColumns = 18;

        internal const string EstimateQuery = $"select {Columns} from sys.plan_table$ where statement_id = 'MDBNavigator' order by id";

        // Both views, before the query runs: afterwards it would be too late to say that the right is missing.
        internal const string RightsQuery = "select count(*) from sys.v_$session where sid = :sid and not exists (select 1 from sys.v_$sql_plan_statistics_all where 1 = 0)";

        // Only for this connection, which is closed after the run.
        internal const string Setup = "begin execute immediate 'alter session set statistics_level = all'; set transaction read only; end;";

        // The statement that this session ran before this one.
        internal const string LastQuery = "select prev_sql_id, prev_child_number, rawtohex(prev_sql_addr) from sys.v_$session where sid = :sid and audsid = :audsid";

        // LAST_: of this run. Without it the numbers of all runs of the same text are added up.
        internal const string MeasuredQuery = $"""
            select {Columns},
                to_binary_double(last_starts), to_binary_double(last_output_rows), to_binary_double(last_elapsed_time) / 1000,
                to_binary_double(last_cr_buffer_gets + last_cu_buffer_gets), to_binary_double(last_disk_reads), to_binary_double(last_disk_writes),
                to_binary_double(last_memory_used), to_binary_double(last_tempseg_size)
            from sys.v_$sql_plan_statistics_all
            where sql_id = :id and child_number = :child and address = hextoraw(:address)
            order by id
            """;

        // What a view or a table says that the user may not read: unknown, or no right; 41900 is the newer servers'.
        internal static bool IsNoRight(int number) => number is 942 or 1031 or 41900;

        // The plan's table is missing, for this user, or has another form.
        internal static bool IsNoPlanTable(int number) => number is 2402 or 2403 or 2404;

        // The statement as it is sent: Explain puts its words before the user's.
        internal static OracleStatement Check(IReadOnlyList<OracleStatement> statements, bool analyze)
        {
            if (statements.Count == 0)
            {
                throw new InvalidScriptException(NoStatementMessage);
            }
            if (statements.Count > 1)
            {
                throw new InvalidScriptException(SeveralStatementsMessage);
            }
            var statement = statements[0];
            var first = OracleUnit.Tokens(statement.Text).FirstOrDefault(token => !token.Is("("));
            var word = first.IsQuoted ? "" : first.Text;
            if (word == "EXPLAIN")
            {
                throw new InvalidScriptException(AlreadyExplainMessage);
            }
            var isQuery = word is "SELECT" or "WITH";
            if (!isQuery && word is not ("INSERT" or "UPDATE" or "DELETE" or "MERGE" or "CREATE" or "ALTER"))
            {
                throw new InvalidScriptException(NotExplainableMessage);
            }
            if (analyze)
            {
                return isQuery ? statement : throw new InvalidScriptException(NotForAnalyzeMessage);
            }
            // Query: nothing in it could be lost.
            return statement with { Text = Prefix + statement.Text, Kind = OracleStatementKind.Query, PrefixLength = Prefix.Length };
        }

        private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            // For people who read it: 'x' > 5 stays as it is. It never goes into a page as markup.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private sealed record Plan(double? ElapsedMs, IReadOnlyDictionary<string, string>? Notes, IReadOnlyList<OraclePlanStep> Steps);

        // elapsedMs: the app's own clock for the whole query; null for Explain. otherXml: of the step that has one.
        internal static string ToJson(IReadOnlyList<OraclePlanStep> steps, string? otherXml, double? elapsedMs)
        {
            var other = Read(otherXml);
            var notes = NotesOf(other);
            return JsonSerializer.Serialize(new Plan(elapsedMs, notes.Count > 0 ? notes : null, InUse(steps, other)), Options);
        }

        private static XElement? Read(string? xml)
        {
            if (string.IsNullOrEmpty(xml))
            {
                return null;
            }
            try
            {
                using var reader = XmlReader.Create(new StringReader(xml));
                return XElement.Load(reader);
            }
            catch (XmlException)
            {
                // Only notes, and which steps to leave out: the plan is still one without them.
                return null;
            }
        }

        // What Oracle itself marks as worth telling (note="y": adaptive_plan, dynamic_sampling, sql_profile, …), and has_plsql, because the time of
        // a function in the select list is in no step.
        private static Dictionary<string, string> NotesOf(XElement? other)
        {
            var notes = new Dictionary<string, string>();
            foreach (var info in other?.Elements("info") ?? [])
            {
                if (info.Attribute("type")?.Value is { Length: > 0 } type && (info.Attribute("note")?.Value == "y" || type == "has_plsql"))
                {
                    notes[type] = info.Value;
                }
            }
            return notes;
        }

        // An adaptive plan's rows are those of all its variants. The display map says which are in use, and their numbers and parents then; it
        // doesn't have step 0. When it doesn't fit the steps, all of them stay.
        private static IReadOnlyList<OraclePlanStep> InUse(IReadOnlyList<OraclePlanStep> steps, XElement? other)
        {
            var rows = other?.Element("display_map")?.Elements("row").ToList();
            if (rows is null || rows.Count == 0)
            {
                return steps;
            }
            var map = new Dictionary<int, (int Id, int Parent, bool Skip)>();
            foreach (var row in rows)
            {
                if (Number(row, "op") is not { } step || Number(row, "dis") is not { } id || Number(row, "par") is not { } parent || Number(row, "skp") is not { } skip)
                {
                    return steps;
                }
                map[step] = (id, parent, skip != 0);
            }
            var used = new List<OraclePlanStep>();
            var ids = new HashSet<int>();
            foreach (var step in steps)
            {
                if (step.Parent is null)
                {
                    used.Add(step);
                    ids.Add(step.Id);
                }
                else if (!map.TryGetValue(step.Id, out var place))
                {
                    return steps;
                }
                else if (!place.Skip)
                {
                    if (!ids.Contains(place.Parent) || !ids.Add(place.Id))
                    {
                        return steps;
                    }
                    used.Add(step with { Id = place.Id, Parent = place.Parent });
                }
            }
            return used;
        }

        private static int? Number(XElement row, string name)
            => int.TryParse(row.Attribute(name)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
    }
}

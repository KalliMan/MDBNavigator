using MDBNavigator.Providers.Abstractions;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.SqlServer
{
    // What a plan request may hold, and the plans SQL Server answers with, joined into one document. Pure, so it has unit
    // tests; SqlServerQueryRunner.StreamPlan talks to the server.
    // Rules, mirroring PostgresExplain:
    // - The script must be exactly one batch, beginning with a statement that has a plan, or with DECLARE: a statement with
    //   a variable can't be explained without the line that declares it.
    // - Explain takes any other statement after the first, because nothing runs. Explain Analyze runs the batch and undoes
    //   it, so it refuses a batch with a word of a statement that a rollback can't undo, that would end the transaction, or
    //   that can hide one that does (EXEC, OPENQUERY): SqlServerScriptSplitter.NotForAnalyzeWords.
    internal static partial class SqlServerShowplan
    {
        // What SQL Server calls the column of a plan, in every version.
        public const string ColumnName = "Microsoft SQL Server 2005 XML Showplan";

        // SQL Server sends one plan for each statement that ran, so a loop sends one per turn. More than this is no plan
        // anyone can read, and without a limit a long loop would fill the server's memory.
        public const int MaxPlans = 100;

        public const string NoStatementMessage = "There is no statement to explain.";
        public const string SeveralBatchesMessage = "Explain works on one batch at a time. Select the batch you want to explain, without GO.";
        public const string NotExplainableMessage =
            "Explain works on a batch that begins with SELECT, WITH, INSERT, UPDATE, DELETE, MERGE or DECLARE. Select the statement you want to explain, or use Run for this one.";
        public const string NoPlanMessage = "SQL Server has no plan for this batch: no statement in it that ran reads or changes a table.";
        public const string CommittedMessage =
            "A trigger committed the transaction, so Explain Analyze could not undo the changes made before that: they are permanent.";
        public const string RolledBackInsideMessage =
            "A trigger ended the transaction with ROLLBACK. What the trigger did after its ROLLBACK may be permanent.";
        public const string EndedEarlyMessage =
            "The transaction ended before the batch did. If a trigger ended it with ROLLBACK, what the trigger did after that may be permanent.";
        public const string NotConfirmedMessage =
            "Couldn't confirm that the changes were undone. SQL Server undoes them when the connection closes, which can take a while, unless a trigger committed them.";
        public static readonly string TooManyPlansMessage =
            $"The batch ran more than {MaxPlans} statements with a plan, so it was stopped. Select one statement, or the body of the loop without the loop.";

        public static string NotForAnalyzeMessage(string word) =>
            $"Explain Analyze runs the batch and rolls it back, and with {word} in it that isn't safe. It takes SELECT, INSERT, UPDATE, DELETE and MERGE, also with variables, IF and WHILE. Use Explain, which runs nothing.";

        public static SqlServerBatch Check(string script, bool analyze)
        {
            var batches = SqlServerScriptSplitter.Split(script);
            if (batches.Count == 0)
            {
                throw new InvalidScriptException(NoStatementMessage);
            }
            if (batches.Count > 1)
            {
                throw new InvalidScriptException(SeveralBatchesMessage);
            }

            var batch = batches[0];
            if (batch.LeadingWord is not ("SELECT" or "WITH" or "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "DECLARE"))
            {
                throw new InvalidScriptException(NotExplainableMessage);
            }
            if (analyze && batch.NotForAnalyzeWord is { } word)
            {
                throw new InvalidScriptException(NotForAnalyzeMessage(word));
            }
            return batch;
        }

        // Only a statement that changes rows fires a trigger. A word in a text or a comment counts too: that only adds a
        // sentence. Whole words only, so that a name such as updated_at or last_update doesn't.
        public static bool MayFireTrigger(SqlServerBatch batch) => ChangingWord().IsMatch(batch.Text);

        [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|MERGE)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ChangingWord();

        // The value a parameter had when the plan was compiled. With a plan from SQL Server's cache, that is a value of
        // someone else's query. The value of this run (ParameterRuntimeValue) stays.
        [GeneratedRegex(" ParameterCompiledValue=\"[^\"]*\"")]
        private static partial Regex CompiledValue();

        // The plans of one run as one showplan document: the first one's, with the others' <Batch> elements added to it, as
        // the showplan format allows. Cut out as text, which is safe because '<' is always escaped inside an XML value, and needs no
        // XML reader: a plan can be nested more than 1,000 levels deep.
        public sealed class Plans
        {
            private const string Start = "<BatchSequence>";
            private const string End = "</BatchSequence>";

            private readonly StringBuilder _xml = new();
            private string _end = "";
            private bool _hasPlan;

            public void Add(string plan)
            {
                var start = plan.IndexOf(Start, StringComparison.Ordinal);
                var end = plan.LastIndexOf(End, StringComparison.Ordinal);
                // Not a plan: a result set of the user's own, named like one.
                if (start < 0 || end < start)
                {
                    return;
                }
                if (Count == MaxPlans)
                {
                    throw new InvalidScriptException(TooManyPlansMessage);
                }
                if (Count++ == 0)
                {
                    _xml.Append(plan, 0, start + Start.Length);
                    _end = plan[end..];
                }
                _xml.Append(plan, start + Start.Length, end - start - Start.Length);
                _hasPlan |= plan.Contains("<QueryPlan", StringComparison.Ordinal);
            }

            public int Count { get; private set; }

            // Explain answers for statements without a plan too (SELECT 1, PRINT), just without a <QueryPlan>.
            public override string ToString()
                => _hasPlan
                    ? CompiledValue().Replace(_xml.ToString() + _end, "")
                    : throw new InvalidScriptException(NoPlanMessage);
        }
    }
}

using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;
using System.Data;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // What a run prints with DBMS_OUTPUT. Every session has it switched on from its start (OracleConnections); the server keeps the lines until they
    // are asked for, so a long block's come at its end. SYS. everywhere: a schema can have a package of that name too.
    internal sealed class OracleOutput
    {
        internal const string Severity = "DBMS_OUTPUT";
        internal const int MaxLines = 10_000;
        internal const int MaxCharacters = 500_000;
        internal const string CutNote = "Only the beginning of what this run printed is shown: at most 10,000 lines and 500,000 characters.";

        // The longest text of a variable in PL/SQL, which is also the longest line.
        private const int PieceBytes = 32767;

        // Joins the lines until the next one doesn't fit any more, and gives that one apart: a round trip brings up to 64 KB (100,000 short lines
        // took 0.4 s). is_cut: there was a line beyond max_lines.
        private const string Fetch = """
            declare
              line varchar2(32767); piece varchar2(32767); status integer; lines pls_integer := 0;
            begin
              :is_cut := 0;
              loop
                sys.dbms_output.get_line(line, status);
                exit when status <> 0;
                if lines >= :max_lines then
                  :is_cut := 1;
                  exit;
                end if;
                lines := lines + 1;
                if nvl(lengthb(piece), 0) + nvl(lengthb(line), 0) + 1 > 32767 then
                  :last_line := line;
                  :has_last := 1;
                  exit;
                end if;
                piece := piece || line || chr(10);
              end loop;
              :piece := piece;
              :line_count := lines;
              :is_over := case when status <> 0 or :is_cut = 1 then 1 else 0 end;
            end;
            """;

        // Whoever runs into the limit prints a lot, and the server would keep all of it for nobody.
        private const string Disable = "begin sys.dbms_output.disable; end;";

        private int _linesLeft = MaxLines;
        private int _charactersLeft = MaxCharacters;
        private bool _isClosed;

        internal bool IsPending { get; private set; }

        // A statement is about to run that can print: any but a COMMIT and the like, since a query or an INSERT can call a function or a trigger.
        internal void Expect(OracleStatementKind kind) => IsPending |= !_isClosed && kind != OracleStatementKind.Transaction;

        // Reading is a statement too, and these ask the server for the last one: DBMS_XPLAN.DISPLAY_CURSOR without a number shows the plan of the
        // statement before it (tried). The lines then come after that one.
        internal static bool MayRead(OracleStatement? next) => next is null
            || !(next.Text.Contains("DISPLAY_CURSOR", StringComparison.OrdinalIgnoreCase) || next.Text.Contains("PREV_SQL_ID", StringComparison.OrdinalIgnoreCase)
                || next.Text.Contains("PREV_CHILD_NUMBER", StringComparison.OrdinalIgnoreCase));

        // Everything printed since the last time. On a thread of its own, as every call of the driver.
        internal IReadOnlyList<OracleMessage> Read(OracleConnection connection)
        {
            if (!IsPending)
            {
                return [];
            }
            var text = new StringBuilder();
            var lines = 0;
            var isCut = false;
            for (var isOver = false; !isOver && !isCut;)
            {
                using var command = new OracleCommand(Fetch, connection) { BindByName = true, CommandTimeout = OracleCommands.TimeoutSeconds };
                command.Parameters.Add("max_lines", OracleDbType.Int32, _linesLeft, ParameterDirection.Input);
                var piece = command.Parameters.Add("piece", OracleDbType.Varchar2, PieceBytes, null, ParameterDirection.Output);
                var last = command.Parameters.Add("last_line", OracleDbType.Varchar2, PieceBytes, null, ParameterDirection.Output);
                var hasLast = command.Parameters.Add("has_last", OracleDbType.Int32, ParameterDirection.Output);
                var count = command.Parameters.Add("line_count", OracleDbType.Int32, ParameterDirection.Output);
                var over = command.Parameters.Add("is_over", OracleDbType.Int32, ParameterDirection.Output);
                var cut = command.Parameters.Add("is_cut", OracleDbType.Int32, ParameterDirection.Output);
                command.ExecuteNonQuery();

                text.Append(TextOf(piece));
                if (NumberOf(hasLast) == 1)
                {
                    text.Append(TextOf(last)).Append('\n');
                }
                lines += NumberOf(count);
                _linesLeft -= NumberOf(count);
                isOver = NumberOf(over) == 1;
                // Without the last line break, which isn't shown.
                isCut = NumberOf(cut) == 1 || text.Length - 1 > _charactersLeft;
            }
            IsPending = false;
            if (isCut)
            {
                _isClosed = true;
                using var disable = new OracleCommand(Disable, connection) { CommandTimeout = OracleCommands.TimeoutSeconds };
                disable.ExecuteNonQuery();
            }
            if (text.Length > _charactersLeft)
            {
                text.Length = _charactersLeft > 0 && char.IsHighSurrogate(text[_charactersLeft - 1]) ? _charactersLeft - 1 : _charactersLeft;
            }
            else if (lines > 0)
            {
                // The last line break.
                text.Length--;
            }
            _charactersLeft -= text.Length;
            var messages = new List<OracleMessage>();
            if (lines > 0)
            {
                messages.Add(new OracleMessage(Severity, text.ToString()));
            }
            if (isCut)
            {
                messages.Add(new OracleMessage(OracleScriptSplitter.Note, CutNote));
            }
            return messages;
        }

        // An empty text is NULL, which the driver's own type writes as "null".
        private static string TextOf(OracleParameter parameter) => parameter.Value is OracleString { IsNull: false } text ? text.Value : "";

        private static int NumberOf(OracleParameter parameter) => parameter.Value is OracleDecimal { IsNull: false } number ? number.ToInt32() : 0;
    }
}

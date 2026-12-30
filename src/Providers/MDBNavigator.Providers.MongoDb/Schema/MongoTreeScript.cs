using MongoDB.Bson;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.MongoDb
{
    // A script of the tree, put together command by command. Every command is read by the reader of commands before it goes into the
    // script. One that it refuses, or would read as something else, is there as a comment with the reason: people can still see how the
    // view or the index is made, and take it to mongosh.
    internal sealed class MongoTreeScript
    {
        private const string MeansSomethingElse = "a field in it has a name that means something else in a command, such as $date";
        private const string TooLong = "// The rest is too long for a script here.\n";

        private readonly StringBuilder _text = new();
        private bool _isFull;

        internal MongoTreeScript Comment(string comment)
        {
            Add($"// {InOneLine(comment)}\n");
            return this;
        }

        // start: db.films.createIndex, without the bracket. arguments: as the server has them.
        internal MongoTreeScript Command(string start, params BsonValue[] arguments)
        {
            // A server can list any number of indexes.
            if (_isFull)
            {
                return this;
            }
            var text = Call(start, arguments);
            return Add(text, Problem(text) ?? (IsReadAs(arguments, text, start.Length) ? null : MeansSomethingElse));
        }

        // A template: any reading will do.
        internal MongoTreeScript Template(string command) => Add(command, Problem(command));

        // A command that isn't for now, such as the drop before a view is made again.
        internal MongoTreeScript CommentedCommand(string start, params BsonValue[] arguments)
        {
            Add(AsComment(Call(start, arguments)));
            return this;
        }

        private MongoTreeScript Add(string command, string? problem)
        {
            Add(problem is null ? command + "\n" : $"// This can't be run here: {InOneLine(problem).TrimEnd('.')}.\n{AsComment(command)}");
            return this;
        }

        // Without a line end after the last command, as the other scripts.
        public override string ToString() => _text.ToString().TrimEnd('\n');

        // Together not longer than what is run at once.
        private void Add(string lines)
        {
            if (_isFull)
            {
                return;
            }
            _isFull = _text.Length + lines.Length > MongoScriptLimits.MaxScriptLength - TooLong.Length;
            _text.Append(_isFull ? TooLong : lines);
        }

        // A list, which only a view has, with a stage in each line.
        internal static string Call(string start, BsonValue[] arguments)
        {
            var text = new StringBuilder(start).Append('(');
            var line = 0;
            for (var i = 0; i < arguments.Length; i++)
            {
                text.Append(i == 0 ? "" : ", ");
                if (arguments[i] is BsonArray { Count: > 0 } items)
                {
                    MongoLiterals.WriteLines('[', ']', items.Count, item => ("", items[item]), text, indent: 0);
                }
                else
                {
                    MongoLiterals.Write(arguments[i], text, indent: 0, used: text.Length - line);
                }
                line = text.ToString().LastIndexOf('\n') + 1;
            }
            return text.Append(')').ToString();
        }

        private static string? Problem(string command) => MongoScript.Read(command).Failure?.Error.Message;

        // Byte by byte: a long is no int. start: where the bracket is.
        private static bool IsReadAs(BsonValue[] arguments, string text, int start)
        {
            var read = new MongoValueReader(new MongoTokens(text, new MongoStatementPlace(start, text.Length, 1))).ReadArguments();
            return Bytes(arguments).AsSpan().SequenceEqual(Bytes(read.Select(argument => argument.Value)));

            static byte[] Bytes(IEnumerable<BsonValue> values) => new BsonDocument("values", new BsonArray(values)).ToBson();
        }

        private static string AsComment(string text) => $"// {text.Replace("\n", "\n// ", StringComparison.Ordinal)}\n";

        // A comment ends with its line.
        private static string InOneLine(string text)
            => string.Concat(text.Select(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : c));
    }
}

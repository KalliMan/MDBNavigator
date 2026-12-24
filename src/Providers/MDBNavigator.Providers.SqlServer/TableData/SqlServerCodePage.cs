using System.Collections.Concurrent;
using System.Text;

namespace MDBNavigator.Providers.SqlServer
{
    // The characters of a varchar's bytes, as SQL Server reads them (tried with every byte of its code pages, and every pair of
    // bytes of the four that have such pairs).
    internal sealed class SqlServerCodePage
    {
        // Stands for bytes that .NET doesn't call a character. No code page but UTF-8 has it, and there it stands for itself.
        private const char Mark = (char)0xFFFF;

        private static readonly ConcurrentDictionary<int, SqlServerCodePage> Known = new();

        private readonly Encoding _marking;
        private readonly Encoding _plain;

        private SqlServerCodePage(int codePage)
        {
            _marking = Get(codePage, new DecoderReplacementFallback(Mark.ToString()));
            _plain = Get(codePage, null);
        }

        internal static SqlServerCodePage Of(int codePage) => Known.GetOrAdd(codePage, number => new SqlServerCodePage(number));

        // IsWhole: every byte belongs to a character. When not, Text has the server's own replacement for those that don't
        // (? or U+30FB, in UTF-8 U+FFFD).
        internal (string Text, bool IsWhole) Decode(ReadOnlySpan<byte> bytes)
        {
            var marked = _marking.GetString(bytes);
            if (!marked.Contains(Mark))
            {
                return (marked, true);
            }
            // Japanese (932) has a second code for some 400 characters. .NET reads those only without a fallback of ours.
            var text = _plain.GetString(bytes);
            var isWhole = text.Length == marked.Length;
            for (var i = 0; isWhole && i < text.Length; i++)
            {
                isWhole = marked[i] != Mark || text[i] is not ('?' or (char)0x30FB or (char)0xFFFD);
            }
            return (text, isWhole);
        }

        // Not registered for the whole process: that would change what others get for the same number. UTF-8 is not in it.
        private static Encoding Get(int codePage, DecoderFallback? fallback)
            => fallback is null
                ? CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage)
                : CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ExceptionFallback, fallback)
                    ?? Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, fallback);
    }
}

using Oracle.ManagedDataAccess.Client;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    internal static class OracleCharacters
    {
        // Which of these characters the server's character set doesn't have: it makes another one of them, without an error. The server is asked, because only it
        // has the tables of all its sets. No round trip without characters. ask: runs a query with one parameter, and returns its only value.
        internal static async Task<IReadOnlySet<Rune>> LostAsync(IReadOnlyList<Rune> characters, Func<string, OracleParameter, Task<string?>> ask)
        {
            var lost = new HashSet<Rune>();
            // A text has room for 4,000 bytes, and a character with its line break takes 6 at most.
            foreach (var some in characters.Chunk(500))
            {
                var kept = (await ask("SELECT TO_NCHAR(TO_CHAR(:p)) FROM SYS.DUAL", new OracleParameter("p", OracleDbType.NVarchar2) { Value = string.Join('\n', some) }) ?? "").Split('\n');
                lost.UnionWith(some.Where((rune, i) => i >= kept.Length || kept[i] != rune.ToString()));
            }
            return lost;
        }
    }
}

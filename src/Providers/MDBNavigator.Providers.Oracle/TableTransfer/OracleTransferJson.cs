using System.Text;
using System.Text.Json;

namespace MDBNavigator.Providers.Oracle
{
    // What Oracle's JSON doesn't take and other servers do, beyond what Edit Data finds (OracleEditValue).
    internal static class OracleTransferJson
    {
        // A name that comes twice in an object: the server refuses it too, but without naming the column. Null for a text that isn't JSON, which OracleEditValue says.
        internal static string? Problem(string text)
        {
            var open = new Stack<HashSet<string>?>();
            try
            {
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = int.MaxValue });
                while (reader.Read())
                {
                    switch (reader.TokenType)
                    {
                        case JsonTokenType.StartObject:
                            open.Push(new HashSet<string>(StringComparer.Ordinal));
                            break;
                        case JsonTokenType.StartArray:
                            open.Push(null);
                            break;
                        case JsonTokenType.EndObject or JsonTokenType.EndArray:
                            open.Pop();
                            break;
                        case JsonTokenType.PropertyName when !open.Peek()!.Add(reader.GetString()!):
                            return "a name comes twice in an object of it, which Oracle's JSON doesn't take";
                    }
                }
                return null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return null;
            }
        }
    }
}

using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.Workbench.Application.ObjectConversion
{
    // What the definition uses, the new script still uses and the target doesn't have. The app's own look, not the AI's.
    public static class ConversionMissing
    {
        public static IReadOnlyList<string> Of(CompletionSchema source, CompletionSchema target, string definition, string statement, string ownName)
        {
            // Of a cut list nobody can say what isn't in it.
            if (source.Truncated || target.Truncated)
            {
                return [];
            }

            var relations = new HashSet<string>(target.Relations.Select(relation => relation.Name), StringComparer.OrdinalIgnoreCase);
            var routines = new HashSet<string>(target.Functions.Select(function => function.Name), StringComparer.OrdinalIgnoreCase);
            var used = source.Relations
                .Select(relation => (Kind: relation.Kind == "table" && relation.Written is not null ? "collection" : relation.Kind, relation.Name, Has: relations))
                .Concat(source.Functions.Select(function => (function.Kind, function.Name, Has: routines)));

            return used
                .Where(item => !string.Equals(item.Name, ownName, StringComparison.OrdinalIgnoreCase) && !item.Has.Contains(item.Name)
                    && AssistantSchemaText.IsNamedIn(definition, item.Name) && AssistantSchemaText.IsNamedIn(statement, item.Name))
                .Select(item => $"The {item.Kind} \"{item.Name}\" isn't in the target database.")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}

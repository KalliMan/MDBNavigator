using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Workbench.Application.TableData
{
    // The same shape as the provider's TableChange, so the API's request types don't reach into the provider.
    public record CellChangeInput(string Column, string? Value, string? Original);

    public record TableChangeInput(TableChangeKind Kind, IReadOnlyList<string>? Key, IReadOnlyList<CellChangeInput> Cells)
    {
        internal TableChange ToChange() => new()
        {
            Kind = Kind,
            Key = Key,
            Cells = Cells.Select(c => new CellChange { Column = c.Column, Value = c.Value, Original = c.Original }).ToList()
        };
    }

    internal static class TableChangeInputs
    {
        internal static IReadOnlyList<TableChange> ToChanges(this IReadOnlyList<TableChangeInput> inputs)
            => inputs.Select(i => i.ToChange()).ToList();
    }
}

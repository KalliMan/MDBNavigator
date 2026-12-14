using FluentValidation;
using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    // The shape of the options. Whether the table exists and the columns fit it is the provider's to find out.
    public class CsvImportOptionsValidator : AbstractValidator<CsvImportOptions>
    {
        public CsvImportOptionsValidator()
        {
            RuleFor(x => x.Schema).NotEmpty().WithMessage("Schema is required.");
            RuleFor(x => x.Table).NotEmpty().WithMessage("Table is required.");
            RuleFor(x => x.Table).MaximumLength(CsvImportLimits.NameMaxLength)
                .WithMessage($"The table name can be at most {CsvImportLimits.NameMaxLength} characters.");
            RuleFor(x => x.Mode).IsInEnum();
            RuleFor(x => x.Delimiter).IsInEnum();
            RuleFor(x => x.Columns).NotEmpty().WithMessage("Choose at least one column to import.");
            RuleFor(x => x.Columns.Count).LessThanOrEqualTo(CsvImportLimits.MaxColumns)
                .WithMessage($"At most {CsvImportLimits.MaxColumns.ToString("N0", CultureInfo.InvariantCulture)} columns can be imported.");

            // Per column rules in one place, because the type rule depends on the options' mode.
            RuleFor(x => x.Columns).Custom((columns, context) =>
            {
                if (columns.Count > CsvImportLimits.MaxColumns)
                {
                    return;
                }

                var create = context.InstanceToValidate.Mode == TableImportMode.Create;
                foreach (var column in columns)
                {
                    if (column.Source < 0)
                    {
                        context.AddFailure("A column's source must be 0 or more.");
                    }
                    if (string.IsNullOrWhiteSpace(column.Name))
                    {
                        context.AddFailure("Every column needs a name.");
                        continue;
                    }
                    if (column.Name.Length > CsvImportLimits.NameMaxLength)
                    {
                        context.AddFailure($"Column name {column.Name} is longer than {CsvImportLimits.NameMaxLength} characters.");
                    }
                    if (column.Name.Contains('\0'))
                    {
                        context.AddFailure("A column name can't contain a NUL character.");
                    }
                    if (create && (column.Type is not { } type || !Enum.IsDefined(type)))
                    {
                        context.AddFailure($"Column {column.Name} needs a type.");
                    }
                }

                if (columns.Select(c => c.Source).Distinct().Count() != columns.Count)
                {
                    context.AddFailure("A file column is chosen twice.");
                }

                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var column in columns)
                {
                    if (!string.IsNullOrWhiteSpace(column.Name) && !seen.Add(column.Name))
                    {
                        context.AddFailure($"Column {column.Name} is named twice.");
                    }
                }
            });
        }
    }
}

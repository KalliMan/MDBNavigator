using FluentValidation;
using MDBNavigator.Connections.Contracts;

namespace MDBNavigator.Workbench.Application.TableCopy.StartTableCopy
{
    // Only the shape of the request. Whether the tables exist and the columns fit is found out when the copy runs, with
    // both databases open, and reported as the copy's outcome.
    public class StartTableCopyCommandValidator : AbstractValidator<StartTableCopyCommand>
    {
        public StartTableCopyCommandValidator(IDatabaseConnector connector)
        {
            RuleFor(x => x.CopyId).NotEmpty().WithMessage("CopyId is required.");
            RuleFor(x => x.SourceConnectionId).NotEmpty().WithMessage("SourceConnectionId is required.");
            RuleFor(x => x.SourceDatabase).NotEmpty().WithMessage("SourceDatabase is required.");
            RuleFor(x => x.SourceSchema).NotEmpty().WithMessage("SourceSchema is required.");
            RuleFor(x => x.SourceTable).NotEmpty().WithMessage("SourceTable is required.");
            RuleFor(x => x.TargetConnectionId).NotEmpty().WithMessage("TargetConnectionId is required.");
            RuleFor(x => x.TargetDatabase).NotEmpty().WithMessage("TargetDatabase is required.");
            RuleFor(x => x.TargetSchema).NotEmpty().WithMessage("TargetSchema is required.");
            RuleFor(x => x.TargetTable).NotEmpty().WithMessage("TargetTable is required.");
            // By the target's server type. A connection that is gone is no bad request: the copy reports it (NotConnected).
            RuleFor(x => x.TargetTable)
                .Must((x, name) => name is null || name.Length <= NameLimit(connector, x))
                .WithMessage(x => $"The table name can be at most {NameLimit(connector, x)} characters.");
            RuleFor(x => x.Mode).IsInEnum().WithMessage("Mode must be Create or Append.");

            // Only within one connection. Whether two connections reach the same table is for the provider to find out when the
            // copy runs: SQL Server's and MySQL's do, PostgreSQL's doesn't, and adding to the same table then doubles its rows (documented).
            RuleFor(x => x).Must(x => !(string.Equals(x.SourceConnectionId, x.TargetConnectionId, StringComparison.Ordinal)
                    && string.Equals(x.SourceDatabase, x.TargetDatabase, StringComparison.Ordinal)
                    && string.Equals(x.SourceSchema, x.TargetSchema, StringComparison.Ordinal)
                    && string.Equals(x.SourceTable, x.TargetTable, StringComparison.Ordinal)))
                .WithMessage("A table can't be copied into itself.");
        }

        private static int NameLimit(IDatabaseConnector connector, StartTableCopyCommand command)
            => TableCopyLimits.NameMaxLengthOf(connector.ServerTypeOf(command.SessionId, command.TargetConnectionId));
    }
}

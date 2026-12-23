using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Text;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // The review's own words: what is the same for every pair of database types.
    public static class TableCopyReviewText
    {
        // The non-goals of docs/specs/copy-across-types.md. It says nothing of the primary key: a remark does when there is none.
        public const string NotInNewTable = "The new table doesn't get the source's defaults, indexes, unique constraints, foreign keys, checks, "
            + "triggers, collations, comments and partitions; a column that the source computes becomes a plain column with its values.";

        // The statement with everything that the review says of the new table above it. Not which values can stop a copy: the script
        // copies none. Null when there is no statement to run: for an existing table, or without a single column.
        // source: the table's name; sourceProduct, targetProduct: IDatabaseClient.ProductName.
        public static string? Script(TransferReview review, string source, string sourceProduct, string targetProduct)
        {
            if (review.CreateTable is not { } statement || review.Columns.All(column => column.TargetName is null))
            {
                return null;
            }

            var script = new StringBuilder();
            void Comment(string text) => script.Append("-- ").Append(InComment(text)).Append('\n');
            void Remark(TransferRemark remark, string about) => Comment($"{(remark.Weight == TransferRemarkWeight.Blocks ? "Copy Table can't do this. " : "")}{about}{remark.Text}");

            Comment($"The table {source} of {sourceProduct}, made for {targetProduct}. This makes the table without its rows.");
            Comment(NotInNewTable);
            foreach (var remark in review.Remarks)
            {
                Remark(remark, "");
            }
            foreach (var column in review.Columns)
            {
                foreach (var remark in column.Remarks)
                {
                    Remark(remark, $"Column {column.Name}: ");
                }
            }
            return script.Append(statement).Append('\n').ToString();
        }

        // A name can have a line break in it, and what follows would then be run. Which characters end a line differs by server, so
        // none of the possible ones stays. As InComment of the providers, which is their own.
        private static string InComment(string text)
            => string.Create(text.Length, text, static (span, source) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = char.IsControl(source[i]) || source[i] is (char)0x2028 or (char)0x2029 ? ' ' : source[i];
                }
            });
    }
}

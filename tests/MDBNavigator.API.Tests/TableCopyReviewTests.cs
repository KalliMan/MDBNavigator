using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Workbench.Application.TableCopy;

namespace MDBNavigator.API.Tests
{
    // The review of a copy to another database type, without a server: the script.
    public class TableCopyReviewTests
    {
        private static readonly SharedColumn Id = new() { Name = "id", SourceType = "integer", Type = SharedType.Int32, IsNullable = false };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "public", Name = "t", Columns = columns };

        private static TransferRemark Remark(TransferRemarkWeight weight, string text) => new(weight, text);

        private static string? Script(TransferReview review) => TableCopyReviewText.Script(review, "public.t", "PostgreSQL", "MariaDB 11.8");

        [Fact]
        public void The_script_has_every_remark_as_a_comment_above_the_statement()
        {
            var note = new SharedColumn { Name = "note", SourceType = "mood", Type = SharedType.Text(63), IsNullable = true, IsAsText = true };
            var review = TransferReview.Of(Table(Id, note),
                [
                    TransferColumnReview.Of(Id, "id", "int", [], "a number is odd"),
                    TransferColumnReview.Of(note, "note", "text", [Remark(TransferRemarkWeight.Blocks, "The name is too long.")])
                ],
                [Remark(TransferRemarkWeight.Fact, "A fact."), Remark(TransferRemarkWeight.Blocks, "The name is taken.")], "CREATE TABLE t (\n    id int\n);");

            Assert.Equal($"""
                -- The table public.t of PostgreSQL, made for MariaDB 11.8. This makes the table without its rows.
                -- {TableCopyReviewText.NotInNewTable}
                -- A fact.
                -- Copy Table can't do this. The name is taken.
                -- Column note: Copied as text.
                -- Copy Table can't do this. Column note: The name is too long.
                CREATE TABLE t (
                    id int
                );

                """.ReplaceLineEndings("\n"), Script(review));
        }

        [Fact]
        public void A_name_cannot_end_a_comment()
        {
            var name = $"a\r\nb\nc\rd{(char)0x85}e{(char)0x2028}f{(char)0x2029}g\vh\fi";
            var column = new SharedColumn { Name = name, SourceType = "integer", Type = SharedType.Int32, IsNullable = true, Remarks = [Remark(TransferRemarkWeight.Loss, "Lost.")] };
            var review = TransferReview.Of(Table(column), [TransferColumnReview.Of(column, name, "int", [])], [], "CREATE TABLE");

            var lines = TableCopyReviewText.Script(review, name, name, name)!.Split('\n');

            Assert.Equal(5, lines.Length);
            Assert.All(lines[..3], line => Assert.StartsWith("-- ", line));
            Assert.Equal("-- Column a  b c d e f g h i: Lost.", lines[2]);
            Assert.Equal(["CREATE TABLE", ""], lines[3..]);
        }

        [Fact]
        public void There_is_no_script_without_a_statement_or_a_column()
        {
            var existing = TransferReview.Of(Table(Id), [TransferColumnReview.Of(Id, "id", "int", [])], [], null);
            var empty = TransferReview.Of(Table(), [], [], "CREATE TABLE t (\n);");

            Assert.Null(Script(existing));
            Assert.Null(Script(empty));
        }
    }
}

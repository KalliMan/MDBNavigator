using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Abstractions.Tests
{
    public class TransferReviewTests
    {
        private const string NoColumn = "No column of the table can be copied.";

        private static readonly TransferRemark Fact_ = new(TransferRemarkWeight.Fact, "A fact.");
        private static readonly TransferRemark Loss = new(TransferRemarkWeight.Loss, "A loss.");

        private static TransferRemark Blocks(string text) => new(TransferRemarkWeight.Blocks, text);

        private static SharedColumn Column(string name, bool asText = false, string? stopsIf = null, params TransferRemark[] remarks) => new()
        {
            Name = name, Type = SharedType.Text(), SourceType = "text", IsNullable = true, IsAsText = asText, StopsIf = stopsIf, Remarks = remarks
        };

        private static SharedTable Table(SharedColumn[] columns, LeftOutColumn[]? leftOut = null, params TransferRemark[] remarks)
            => new() { Schema = "s", Name = "t", Columns = columns, LeftOut = leftOut ?? [], Remarks = remarks };

        private static TransferColumnReview Copied(SharedColumn column, params TransferRemark[] remarks)
            => TransferColumnReview.Of(column, column.Name, "text", remarks);

        private static TransferReview Review(SharedTable table, string? createTable, params TransferColumnReview[] columns)
            => TransferReview.Of(table, columns, [], createTable);

        [Fact]
        public void Remarks_are_the_sources_then_as_text_then_the_targets()
        {
            var column = Column("a", asText: true, remarks: Loss);

            var review = Copied(column, Fact_);

            Assert.Equal([Loss, new TransferRemark(TransferRemarkWeight.Fact, "Copied as text."), Fact_], review.Remarks);
            Assert.Equal(("a", "text", "a", "text"), (review.Name, review.SourceType, review.TargetName, review.TargetType));
            Assert.False(review.IsSkipped);
        }

        [Fact]
        public void A_skipped_column_has_one_remark_and_no_target()
        {
            var review = TransferColumnReview.Skipped(Column("a", asText: true, stopsIf: "a date is infinity", remarks: Loss));

            Assert.True(review.IsSkipped);
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Not copied: the target has no column of that name.")], review.Remarks);
            Assert.Null(review.TargetName);
            Assert.Null(review.TargetType);
            Assert.Null(review.StopsIf);
        }

        [Fact]
        public void A_column_that_the_target_fills_is_not_skipped()
        {
            var review = TransferColumnReview.NotWritten(Column("a", stopsIf: "a date is infinity", remarks: Fact_), "the target computes it");

            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Not copied: the target computes it.")], review.Remarks);
            Assert.False(review.IsSkipped);
            Assert.Null(review.TargetName);
            Assert.Null(review.TargetType);
            Assert.Null(review.StopsIf);
        }

        [Theory]
        [InlineData("a date is infinity", null, "a date is infinity")]
        [InlineData(null, "a date is before 1753-01-01", "a date is before 1753-01-01")]
        [InlineData("a date is infinity", "a date is before 1753-01-01", "a date is infinity, or if a date is before 1753-01-01")]
        [InlineData(null, null, null)]
        public void The_copy_stops_for_the_source_and_for_the_target(string? source, string? target, string? expected)
        {
            var review = TransferColumnReview.Of(Column("a", stopsIf: source), "a", "date", [], target);

            Assert.Equal(expected, review.StopsIf);
        }

        [Fact]
        public void A_review_without_a_column_to_copy_is_blocked()
        {
            var allLeftOut = Review(Table([], [new LeftOutColumn("a", "geometry", "it has no text form", false)]), "CREATE TABLE t ()");
            var allSkipped = Review(Table([Column("a")]), null, TransferColumnReview.Skipped(Column("a")));
            var noColumns = Review(Table([]), "CREATE TABLE t ()");

            foreach (var review in new[] { allLeftOut, allSkipped, noColumns })
            {
                Assert.Contains(Blocks(NoColumn), review.Remarks);
                Assert.Equal(NoColumn, review.Blocker);
            }
        }

        [Fact]
        public void A_review_with_one_column_is_not_blocked()
        {
            var table = Table([Column("a"), Column("b")]);

            var review = Review(table, null, Copied(Column("a")), TransferColumnReview.Skipped(Column("b")));

            Assert.Empty(review.Remarks);
            Assert.Null(review.Blocker);
        }

        [Fact]
        public void Columns_left_out_come_last_with_their_reason()
        {
            var table = Table([Column("a")], [new LeftOutColumn("b", "geometry", "it has no text form", false)]);

            var review = Review(table, null, Copied(Column("a")));

            Assert.Equal(["a", "b"], review.Columns.Select(column => column.Name));
            var leftOut = review.Columns[1];
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Not copied: it has no text form.")], leftOut.Remarks);
            Assert.Equal("geometry", leftOut.SourceType);
            Assert.False(leftOut.IsSkipped);
            Assert.Null(leftOut.TargetName);
            Assert.Null(leftOut.TargetType);
        }

        [Fact]
        public void A_new_table_without_its_whole_key_says_so()
        {
            var table = Table([Column("a")],
                [new LeftOutColumn("b", "geometry", "it has no text form", true), new LeftOutColumn("c", "geometry", "it has no text form", true)]);

            var review = Review(table, "CREATE TABLE t ()", Copied(Column("a")));

            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "The new table gets no primary key: column b of the key isn't copied.")],
                review.Remarks);
            Assert.Equal("CREATE TABLE t ()", review.CreateTable);
        }

        [Fact]
        public void An_existing_table_says_nothing_of_the_key()
        {
            var table = Table([Column("a")], [new LeftOutColumn("b", "geometry", "it has no text form", true)]);

            var review = Review(table, null, Copied(Column("a")));

            Assert.Empty(review.Remarks);
            Assert.Null(review.CreateTable);
        }

        [Fact]
        public void Every_source_column_needs_an_answer()
        {
            var table = Table([Column("a"), Column("b")]);
            var a = Copied(Column("a"));
            var b = Copied(Column("b"));

            Assert.Throws<ArgumentException>(() => Review(table, null, a));
            Assert.Throws<ArgumentException>(() => Review(table, null, a, b, b));
            Assert.Throws<ArgumentException>(() => Review(table, null, b, a));
        }

        [Fact]
        public void The_first_blocking_remark_is_the_blocker()
        {
            var table = Table([Column("a")]);
            var column = Copied(Column("a"), Loss, Blocks("It can't go."));

            var both = TransferReview.Of(table, [column], [Fact_, Blocks("The table exists.")], "CREATE TABLE t ()");
            var columnOnly = TransferReview.Of(table, [column], [Loss], null);
            var none = TransferReview.Of(table, [Copied(Column("a"), Loss, Fact_)], [Loss, Fact_], null);

            Assert.Equal("The table exists.", both.Blocker);
            Assert.Equal("Column a: It can't go.", columnOnly.Blocker);
            Assert.Null(none.Blocker);
        }

        [Fact]
        public void Notes_have_every_remark_but_those_of_skipped_columns()
        {
            var table = Table(
                [Column("a", remarks: new TransferRemark(TransferRemarkWeight.Loss, "Source of a.")), Column("b"), Column("c")],
                [new LeftOutColumn("d", "geometry", "it has no text form", false)],
                new TransferRemark(TransferRemarkWeight.Fact, "Source of the table."));

            var review = TransferReview.Of(table,
                [
                    Copied(table.Columns[0], new TransferRemark(TransferRemarkWeight.Fact, "Target of a.")),
                    TransferColumnReview.Skipped(table.Columns[1]),
                    TransferColumnReview.NotWritten(table.Columns[2], "the target computes it")
                ],
                [new TransferRemark(TransferRemarkWeight.Fact, "Target of the table.")], null);

            Assert.Equal(
                [
                    "Source of the table.", "Target of the table.", "Column a: Source of a.", "Column a: Target of a.",
                    "Column c: Not copied: the target computes it.", "Column d: Not copied: it has no text form.", "From the rows."
                ],
                review.Notes(new TransferRemark(TransferRemarkWeight.Fact, "From the rows.")));
        }

        [Fact]
        public void Skipped_columns_are_named()
        {
            var table = Table([Column("a"), Column("b"), Column("c")], [new LeftOutColumn("d", "geometry", "it has no text form", false)]);

            var review = Review(table, null, Copied(table.Columns[0]), TransferColumnReview.Skipped(table.Columns[1]),
                TransferColumnReview.NotWritten(table.Columns[2], "the target computes it"));

            Assert.Equal(["b"], review.SkippedColumns);
        }
    }
}

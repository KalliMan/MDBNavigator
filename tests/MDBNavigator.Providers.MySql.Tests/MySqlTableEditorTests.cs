using MDBNavigator.Providers.Abstractions.TableData;
using System.Net.Sockets;

namespace MDBNavigator.Providers.MySql.Tests
{
    // What the user learns when Apply fails, and the load's SELECT. A MySqlException can't be made
    // outside the driver: the server's errors are in the API tests (MySqlTableDataTests).
    public class MySqlTableEditorTests
    {
        [Fact]
        public void A_row_that_changed_says_that_nothing_was_saved()
        {
            var failure = MySqlTableEditor.Failure(2, new MySqlTableEditor.NotDoneException(MySqlTableEditor.RowChanged), committing: false, notAllUndone: false);

            Assert.Equal(2, failure.ChangeIndex);
            Assert.Equal("The row was changed or deleted since it was loaded. Nothing was saved; reload and try again.", failure.Message);
            Assert.False(failure.MayBeSaved);
        }

        [Fact]
        public void Running_out_of_time_says_so()
        {
            var failure = MySqlTableEditor.Failure(0, new TimeoutException(), committing: false, notAllUndone: false);

            Assert.Equal("The changes took longer than 45 seconds and were stopped; another session may have locked the row.", failure.Message);
            Assert.False(failure.MayBeSaved);
        }

        [Fact]
        public void A_connection_lost_before_the_commit_saved_nothing()
        {
            var failure = MySqlTableEditor.Failure(1, new IOException("gone", new SocketException()), committing: false, notAllUndone: false);

            Assert.Equal(MySqlConnectionLostException.Text, failure.Message);
            Assert.Null(failure.InnerException);
            Assert.False(failure.MayBeSaved);
        }

        [Fact]
        public void A_commit_without_an_answer_may_have_saved_everything()
        {
            var failure = MySqlTableEditor.Failure(null, new IOException("gone"), committing: true, notAllUndone: false);

            Assert.Null(failure.ChangeIndex);
            Assert.True(failure.MayBeSaved);
            Assert.Equal(MySqlTableEditor.NotConfirmed, failure.Message);
            Assert.Null(failure.InnerException);
        }

        [Fact]
        public void A_triggers_write_to_a_table_without_transactions_is_reported()
        {
            var failure = MySqlTableEditor.Failure(0, new MySqlTableEditor.NotDoneException(MySqlTableEditor.RowChanged), committing: false, notAllUndone: true);

            Assert.Equal("The row was changed or deleted since it was loaded.\n" + MySqlTableEditor.NotAllUndone, failure.Message);
            Assert.Null(failure.InnerException);
        }

        [Fact]
        public void Another_failure_keeps_its_exception_for_the_describer()
        {
            var error = new InvalidOperationException("x");
            Assert.Same(error, MySqlTableEditor.Failure(0, error, committing: false, notAllUndone: false).InnerException);
            Assert.False(MySqlTableEditor.IsRefusal(error));
        }

        private static MySqlEditTable Table(string keyType, string? characterSet = null) => new("t",
            new MySqlEditTableRow { SqlMode = "", MaxAllowedPacket = 1 << 24, Engine = "InnoDB", Transactions = "YES" },
            [new MySqlEditColumnRow { Name = "k", DataType = keyType, ColumnType = keyType, CharacterSet = characterSet },
             new MySqlEditColumnRow { Name = "f", DataType = "float", ColumnType = "float" },
             new MySqlEditColumnRow { Name = "b", DataType = "blob", ColumnType = "blob" }],
            [new MySqlEditKeyRow { Name = "k", Position = 1 }], isMariaDb: false);

        [Fact]
        public void The_load_reads_one_row_more_than_it_shows_and_cuts_long_values_in_the_server()
            => Assert.Equal("""
                SELECT LEFT(`k`, 101), CAST(`f` AS DOUBLE), LEFT(CAST(`b` AS BINARY), 50), CASE WHEN CAST(`k` AS BINARY) = CAST(CONVERT(CONVERT(`k` USING utf8mb4) USING sjis) AS BINARY) THEN 0 ELSE 1 END
                FROM `t`
                WHERE (
                k > 'a' -- the end
                )
                ORDER BY `k`
                LIMIT 1001
                """.ReplaceLineEndings("\n"), MySqlTableEditor.SelectSql(Table("varchar", "sjis"), "k > 'a' -- the end", 1000, 100));

        [Fact]
        public void A_key_without_text_needs_no_check()
            => Assert.StartsWith("SELECT `k`, CAST(`f` AS DOUBLE), LEFT(CAST(`b` AS BINARY), 50), 0\nFROM `t`\nORDER BY `k`\nLIMIT 11",
                MySqlTableEditor.SelectSql(Table("int"), null, 10, 100));
    }
}

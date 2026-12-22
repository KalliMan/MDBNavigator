namespace MDBNavigator.Providers.MySql.Tests
{
    // What the version text of each server says. The texts are those the servers send when a connection opens.
    public class MySqlServerInfoTests
    {
        [Theory]
        [InlineData("8.4.13", "8.4.13")]
        [InlineData("8.0.39-0ubuntu0.22.04.1", "8.0.39")]
        // A host's own text where the patch number would be: what isn't a number is 0.
        [InlineData("8.0.mysql_aurora.3.05.2", "8.0.0")]
        [InlineData("5.5.5-old", "5.5.5")]
        [InlineData("8", "8.0.0")]
        [InlineData("", "0.0.0")]
        [InlineData("x", "0.0.0")]
        // Too big for an int: no version at all, not an exception.
        [InlineData("99999999999.1", "0.0.0")]
        public void A_MySQL_version_text_is_read_as_far_as_it_has_numbers(string text, string expected)
        {
            var info = MySqlServerInfo.Parse(text);

            Assert.False(info.IsMariaDb);
            Assert.Equal(Version.Parse(expected), info.Version);
        }

        [Theory]
        [InlineData("11.8.10-MariaDB-ubu2404", "11.8.10")]
        // MariaDB 10 and older: the prefix is not part of the version.
        [InlineData("5.5.5-10.11.6-MariaDB-log", "10.11.6")]
        public void A_MariaDB_version_text_is_recognised_and_its_prefix_dropped(string text, string expected)
        {
            var info = MySqlServerInfo.Parse(text);

            Assert.True(info.IsMariaDb);
            Assert.Equal(Version.Parse(expected), info.Version);
        }

        // MySQL's EXPLAIN has the JSON the plan viewer reads from 8.3 (explain_json_format_version 2); MariaDB's always. A version
        // that couldn't be read is let through: the server answers for itself.
        [Theory]
        [InlineData("8.4.13", true)]
        [InlineData("8.3.0", true)]
        [InlineData("9.7.4", true)]
        [InlineData("8.2.0", false)]
        [InlineData("8.0.39-0ubuntu0.22.04.1", false)]
        [InlineData("5.7.44", false)]
        [InlineData("", true)]
        [InlineData("11.8.10-MariaDB-ubu2404", true)]
        [InlineData("5.5.5-10.6.20-MariaDB", true)]
        public void The_plan_format_is_there_from_MySQL_8_3_and_on_MariaDB(string text, bool expected)
            => Assert.Equal(expected, MySqlServerInfo.Parse(text).HasPlanFormat);

        [Fact]
        public void The_plan_column_names_the_server_s_format()
        {
            Assert.Equal("mysql-json", MySqlServerInfo.Parse("8.4.13").PlanFormat);
            Assert.Equal("mariadb-json", MySqlServerInfo.Parse("11.8.10-MariaDB").PlanFormat);
        }

        // The name the assistant's prompt uses: which server, and its major and minor version only.
        [Theory]
        [InlineData("8.4.13", "MySQL 8.4")]
        [InlineData("9.7.4", "MySQL 9.7")]
        [InlineData("8.0.mysql_aurora.3.05.2", "MySQL 8.0")]
        [InlineData("11.8.10-MariaDB-ubu2404", "MariaDB 11.8")]
        [InlineData("5.5.5-10.11.6-MariaDB-log", "MariaDB 10.11")]
        // No number in the text: the name alone, never the text itself.
        [InlineData("", "MySQL")]
        [InlineData("x", "MySQL")]
        [InlineData("MariaDB", "MariaDB")]
        public void The_product_name_is_the_server_and_its_major_and_minor_version(string text, string expected)
            => Assert.Equal(expected, MySqlServerInfo.Parse(text).ProductName);
    }
}

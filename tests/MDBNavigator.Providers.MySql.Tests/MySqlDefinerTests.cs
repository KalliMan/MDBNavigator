namespace MDBNavigator.Providers.MySql.Tests
{
    public class MySqlDefinerTests
    {
        [Theory]
        [InlineData("CREATE DEFINER=`app`@`%` PROCEDURE `p`()\nselect 1", "CREATE PROCEDURE `p`()\nselect 1")]
        [InlineData("CREATE DEFINER=`app`@`localhost` FUNCTION `f`() RETURNS int\nRETURN 1", "CREATE FUNCTION `f`() RETURNS int\nRETURN 1")]
        [InlineData("CREATE ALGORITHM=UNDEFINED DEFINER=`root`@`%` SQL SECURITY DEFINER VIEW `v` AS select 1",
            "CREATE ALGORITHM=UNDEFINED SQL SECURITY DEFINER VIEW `v` AS select 1")]
        [InlineData("CREATE OR REPLACE DEFINER=\"app\"@\"%\" PROCEDURE \"p\"()\nselect 1", "CREATE OR REPLACE PROCEDURE \"p\"()\nselect 1")]
        [InlineData("CREATE DEFINER=`a@b c`@`10.0.0.%` PROCEDURE `p`() select 1", "CREATE PROCEDURE `p`() select 1")]
        [InlineData("CREATE DEFINER=`o'hara``x`@`%` PROCEDURE `p`() select 1", "CREATE PROCEDURE `p`() select 1")]
        [InlineData("CREATE DEFINER=\"q\"\"r\"@\"%\" VIEW \"v\" AS select 1", "CREATE VIEW \"v\" AS select 1")]
        [InlineData("CREATE DEFINER=`role` PROCEDURE `p`() select 1", "CREATE PROCEDURE `p`() select 1")]
        [InlineData("CREATE DEFINER=`app`@`%` AGGREGATE FUNCTION `f`() RETURNS int RETURN 1", "CREATE AGGREGATE FUNCTION `f`() RETURNS int RETURN 1")]
        public void The_clause_of_the_header_is_taken_out(string text, string expected) => Assert.Equal(expected, MySqlDefiner.Remove(text));

        [Theory]
        [InlineData("CREATE PROCEDURE `p`() select 1")]
        [InlineData("CREATE VIEW `v` AS select 1")]
        [InlineData("CREATE ALGORITHM=UNDEFINED SQL SECURITY INVOKER VIEW `v` AS select 1")]
        [InlineData("CREATE PROCEDURE `p`() /* DEFINER=`a`@`b` */ select 'DEFINER=x@y'")]
        [InlineData("CREATE PROCEDURE `p`(IN `DEFINER=` int) select 1")]
        public void A_definer_elsewhere_stays_and_a_text_without_the_clause_is_as_it_is(string text) => Assert.Equal(text, MySqlDefiner.Remove(text));

        [Theory]
        [InlineData("CREATE DEFINER=app@% PROCEDURE `p`() select 1")]
        [InlineData("CREATE DEFINER = `app`@`%` PROCEDURE `p`() select 1")]
        [InlineData("CREATE DEFINER=`app`@% PROCEDURE `p`() select 1")]
        [InlineData("CREATE DEFINER=`app`@`% PROCEDURE p() select 1")]
        [InlineData("CREATE DEFINER=CURRENT_USER PROCEDURE `p`() select 1")]
        [InlineData("CREATE DEFINER=`app`@`%`PROCEDURE `p`() select 1")]
        [InlineData("CREATE /* x */ DEFINER=`app`@`%` PROCEDURE `p`() select 1")]
        [InlineData("/*!50001 CREATE DEFINER=`app`@`%` VIEW v AS select 1 */")]
        [InlineData("CREATE ALGORITHM DEFINER=`app`@`%` VIEW `v` AS select 1")]
        public void A_header_that_cannot_be_read_gives_nothing(string text) => Assert.Null(MySqlDefiner.Remove(text));
    }
}

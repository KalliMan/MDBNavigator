using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleObjectHeaderTests
    {
        [Theory]
        [InlineData("CREATE VIEW v AS SELECT 1 FROM dual", ObjectKind.View, "V")]
        [InlineData("create or replace noneditionable function \"My f\" return number is", ObjectKind.Function, "My f")]
        [InlineData("/* a */ CREATE -- b\n EDITIONABLE PROCEDURE shop . p# (a NUMBER) IS", ObjectKind.Procedure, "P#")]
        [InlineData("CREATE VIEW \"SHOP\".\"v.w\" (a) AS", ObjectKind.View, "v.w")]
        public void The_kind_and_the_name_are_read(string text, ObjectKind kind, string name)
        {
            var header = OracleObjectHeader.Read(text)!;

            Assert.Equal((kind, name, text.Contains("noneditionable")), (header.Kind, header.Name, header.IsNonEditionable));
        }

        [Theory]
        [InlineData("")]
        [InlineData("SELECT 1 FROM dual")]
        [InlineData("DROP VIEW v")]
        [InlineData("CREATE")]
        [InlineData("CREATE VIEW")]
        [InlineData("CREATE VIEW s.")]
        [InlineData("CREATE OR VIEW v AS")]
        [InlineData("CREATE FORCE VIEW v AS")]
        [InlineData("CREATE VIEW IF NOT EXISTS v AS")]
        [InlineData("CREATE MATERIALIZED VIEW v AS")]
        [InlineData("CREATE EDITIONING VIEW v AS")]
        [InlineData("CREATE PACKAGE p IS")]
        [InlineData("CREATE TABLE t (id NUMBER)")]
        // The name goes on, and only its start would be replaced.
        [InlineData("CREATE VIEW a.b.c AS SELECT 1 AS x FROM dual")]
        [InlineData("CREATE VIEW b@link AS SELECT 1 AS x FROM dual")]
        [InlineData("CREATE VIEW s.b @ link AS SELECT 1 AS x FROM dual")]
        [InlineData("CREATE VIEW \"a\"\"b\" AS SELECT 1 AS x FROM dual")]
        [InlineData("CREATE VIEW s.\"a\"\"b\" AS SELECT 1 AS x FROM dual")]
        [InlineData("CREATE VIEW \"a\"\"b\".v AS SELECT 1 AS x FROM dual")]
        public void Anything_else_isnt_one(string text) => Assert.Null(OracleObjectHeader.Read(text));

        private static string Named(string text, string name, string words = "") => OracleObjectHeader.Read(text)!.Named(text, name, words);

        [Fact]
        public void A_new_name_goes_wherever_the_routine_says_its_own()
            => Assert.Equal("""
                -- f counts
                CREATE FUNCTION "New" (n NUMBER) RETURN NUMBER IS
                  x NUMBER := 'f' || "New".n;
                BEGIN
                  IF n > 0 THEN RETURN "New"(n - 1) + other.f(2); END IF; -- f(1)
                  RETURN x;
                END "New";
                """, Named("""
                -- f counts
                create or replace function shop.f (n NUMBER) RETURN NUMBER IS
                  x NUMBER := 'f' || F.n;
                BEGIN
                  IF n > 0 THEN RETURN f(n - 1) + other.f(2); END IF; -- f(1)
                  RETURN x;
                END f;
                """, "New"));

        // Where the name stands alone it is something else: an alias, a variable, a type. A name and a dot, or a bracket, can then mean that one.
        [Theory]
        [InlineData("IS n NUMBER; BEGIN SELECT SUM(total.amount) INTO n FROM orders total; RETURN n; END")]
        [InlineData("IS TYPE total IS TABLE OF NUMBER; x total := total(1, 2); BEGIN RETURN x(1); END")]
        [InlineData("IS BEGIN INSERT INTO orders (amount, total) VALUES (1, 2); RETURN 1; END")]
        public void A_name_with_another_meaning_stays(string body)
            => Assert.Equal($"CREATE FUNCTION SUMS RETURN NUMBER {body} SUMS;", Named($"CREATE FUNCTION total RETURN NUMBER {body} total;", "SUMS"));

        [Fact]
        public void A_view_and_a_routine_of_the_same_name_stay_as_they_are()
        {
            Assert.Equal("CREATE OR REPLACE VIEW W AS SELECT v.a FROM v", Named("CREATE VIEW v AS SELECT v.a FROM v", "W", "OR REPLACE "));
            Assert.Equal("CREATE PROCEDURE P IS BEGIN p(1); END p;", Named("CREATE PROCEDURE p IS BEGIN p(1); END p;", "P"));
        }
    }
}

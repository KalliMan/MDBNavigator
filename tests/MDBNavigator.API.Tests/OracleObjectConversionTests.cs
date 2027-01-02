using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using static MDBNavigator.API.Tests.Infrastructure.ConversionCalls;

namespace MDBNavigator.API.Tests
{
    // Convert to… between Oracle and PostgreSQL. The network of the AI providers is a fake. Written once, run against Oracle Free and XE.
    public abstract class OracleObjectConversionTests : IAsyncLifetime
    {
        private readonly OracleServerFixture _fixture;
        private readonly AssistantAppFixture _app;
        private OracleTestSchema _schema = null!;
        private ApiSession _session = null!;
        private string _oracle = null!;

        protected OracleObjectConversionTests(OracleServerFixture fixture, AssistantAppFixture app)
        {
            _fixture = fixture;
            _app = app;
            _app.Handler.Reset();
        }

        public async Task InitializeAsync()
        {
            _schema = await OracleTestSchema.CreateAsync(_fixture);
            (_session, _, _) = await _app.NewUserAsync();
            _oracle = await _fixture.ConnectAsync(_session, _fixture.ConnectBody(_schema.User, OracleTestSchema.Password));
        }

        public async Task DisposeAsync()
        {
            _session.Dispose();
            await _schema.DisposeAsync();
        }

        private Place Here(string name) => new(_oracle, _schema.User, _schema.User, name);

        private static Place PgPlace(string connection, string name) => new(connection, AppFixture.Database, "public", name);

        // Every object and its text.
        private Task<List<string>> ObjectsAsync() => _schema.LinesAsync("""
            SELECT object_type || ' ' || object_name || ' ' || status || ' ' || editionable FROM user_objects
            UNION ALL SELECT name || ' ' || line || ' ' || RTRIM(text, CHR(10)) FROM user_source UNION ALL SELECT view_name || ' ' || text_vc FROM user_views ORDER BY 1
            """);

        // ---- Reading, and the answer ----

        [Fact]
        public async Task A_function_goes_to_PostgreSQL()
        {
            await _schema.ExecAsync("CREATE FUNCTION stock(a NUMBER, b NUMBER) RETURN NUMBER IS BEGIN RETURN a + b; END;");
            var pg = await _session.ConnectAsync();
            Answer(_app.Handler, "CREATE FUNCTION f(a numeric, b numeric) RETURNS numeric LANGUAGE sql AS $$ SELECT a + b $$");

            var dto = await PostAsync(_session.Client, "convert", Body(Here("STOCK"), PgPlace(pg, "from_oracle"), "Function"));

            Assert.StartsWith("CREATE FUNCTION \"public\".\"from_oracle\"(a numeric, b numeric)", dto.Text("statement"));
            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Contains("FUNCTION stock(a NUMBER, b NUMBER) RETURN NUMBER IS BEGIN RETURN a + b; END;", sent.UserMessage);
            Assert.Contains("In Oracle an empty text is NULL, and || takes a NULL for an empty text.", sent.UserMessage);
            Assert.DoesNotContain(OracleTestSchema.Password, sent.Body.GetRawText());
            Assert.Empty(_app.Factory.Log.With("RETURN a + b"));
        }

        [Fact]
        public async Task A_view_goes_both_ways()
        {
            await _schema.ExecAsync("CREATE TABLE smoke_items (id NUMBER(10) PRIMARY KEY, name VARCHAR2(50))", "CREATE VIEW items_view AS SELECT id, name FROM smoke_items");
            var pg = await _session.ConnectAsync();
            Answer(_app.Handler, "CREATE VIEW v AS SELECT id, name FROM smoke_items");

            var toPg = await PostAsync(_session.Client, "convert", Body(Here("ITEMS_VIEW"), PgPlace(pg, "from_oracle_view"), "View"));
            var toOracle = await PostAsync(_session.Client, "convert", Body(PgPlace(pg, "smoke_items_view"), Here("FROM_PG"), "View"));

            Assert.Equal("CREATE VIEW \"public\".\"from_oracle_view\" AS SELECT id, name FROM smoke_items", toPg.Text("statement"));
            Assert.Equal("CREATE VIEW FROM_PG AS SELECT id, name FROM smoke_items", toOracle.Text("statement"));
            Assert.EndsWith("CREATE VIEW FROM_PG AS SELECT id, name FROM smoke_items;\n", toOracle.Text("script"));
            // The target's tables go along, for the names.
            Assert.Contains("SMOKE_ITEMS", _app.Handler.Requests[^1].Body.GetRawText());
            Assert.Contains("Write a CREATE VIEW statement, without FORCE.", _app.Handler.Requests[^1].Body.GetRawText());
        }

        [Fact]
        public async Task A_procedure_comes_with_the_slash_that_ends_it()
        {
            var pg = await _session.ConnectAsync();
            Answer(_app.Handler, "CREATE OR REPLACE PROCEDURE p IS\nBEGIN\n  NULL;\nEND p;\n/");

            var dto = await PostAsync(_session.Client, "convert", Body(PgPlace(pg, "smoke_noop"), Here("from pg"), "Procedure"));

            Assert.Equal("CREATE PROCEDURE \"from pg\" IS\nBEGIN\n  NULL;\nEND \"from pg\";", dto.Text("statement"));
            Assert.EndsWith("END \"from pg\";\n/\n", dto.Text("script"));
            Assert.Equal("", dto.Text("whyNotCreate"));
        }

        [Fact]
        public async Task A_wrapped_routine_has_nothing_to_convert()
        {
            await _schema.ExecAsync("BEGIN DBMS_DDL.CREATE_WRAPPED('CREATE PROCEDURE hidden IS BEGIN NULL; END;'); END;");
            var pg = await _session.ConnectAsync();

            var dto = await PostAsync(_session.Client, "convert", Body(Here("HIDDEN"), PgPlace(pg, "x"), "Procedure"));

            Assert.Equal("The text of HIDDEN is wrapped: its owner hid what it does, so there is nothing to convert.", dto.Text("notConverted"));
            Assert.Empty(_app.Handler.Requests);
        }

        // ---- The name that is taken ----

        [Fact]
        public async Task The_check_says_what_has_the_name_and_whether_it_can_go()
        {
            await _schema.ExecAsync("CREATE TABLE a_table (id NUMBER PRIMARY KEY, v NUMBER)", "CREATE SEQUENCE a_sequence", "CREATE PROCEDURE a_procedure IS BEGIN NULL; END;", "CREATE FUNCTION a_function RETURN NUMBER IS BEGIN RETURN 1; END;", "CREATE PACKAGE a_package IS n NUMBER; END;",
                "CREATE VIEW a_view AS SELECT id, v FROM a_table", "CREATE VIEW with_trigger AS SELECT id, v FROM a_table", "CREATE TRIGGER in_stead INSTEAD OF INSERT ON with_trigger BEGIN NULL; END;",
                "BEGIN DBMS_DDL.CREATE_WRAPPED('CREATE FUNCTION wrapped_one RETURN NUMBER IS BEGIN RETURN 1; END;'); END;");
            // The object to convert has to be there.
            async Task<string> CheckAsync(string name, string kind)
            {
                var check = await PostAsync(_session.Client, "check", Body(Here(kind == "View" ? "A_VIEW" : kind == "Function" ? "A_FUNCTION" : "A_PROCEDURE"), Here(name), kind));
                return $"{check.Text("problem")}/{check.Text("existingKind")}/{check.Text("whyNotReplace")}";
            }

            Assert.Equal("//", await CheckAsync("FREE", "Procedure"));
            Assert.Equal("//", await CheckAsync("a_procedure", "Procedure"));
            Assert.Equal("/procedure/", await CheckAsync("A_PROCEDURE", "Procedure"));
            Assert.Equal("/procedure/", await CheckAsync("A_PROCEDURE", "Function"));
            Assert.Equal("/view/", await CheckAsync("A_VIEW", "View"));
            Assert.Equal("/table/It is a table, which is not replaced with a view.", await CheckAsync("A_TABLE", "View"));
            Assert.Equal("/sequence/It is a sequence, which is not replaced with a procedure or function.", await CheckAsync("A_SEQUENCE", "Function"));
            Assert.Equal("/package/It is a package, which is not replaced with a procedure or function.", await CheckAsync("A_PACKAGE", "Procedure"));
            Assert.Equal("/view/It is a view, which is not replaced with a procedure or function.", await CheckAsync("A_VIEW", "Procedure"));
            Assert.Equal("/view/It has triggers or constraints, which Oracle drops when the view is replaced.", await CheckAsync("WITH_TRIGGER", "View"));
            Assert.StartsWith("/function/", await CheckAsync("WRAPPED_ONE", "Function"));
            Assert.Contains("too long", await CheckAsync(new string('x', 129), "View"));
        }

        // ---- Create ----

        [Fact]
        public async Task Create_makes_the_object_and_replaces_it()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (7)");

            (await CreateAsync(_session.Client, Here("MADE_VIEW"), "View", "CREATE VIEW v AS SELECT id FROM t")).ShouldBeCreated();
            await _schema.ExecAsync("COMMENT ON TABLE made_view IS 'old'");
            (await CreateAsync(_session.Client, Here("MADE_VIEW"), "View", "CREATE VIEW v AS SELECT id + 1 AS other FROM t", replace: true)).ShouldBeCreated("Comments on the old view are gone.");
            Assert.Equal("8", await _schema.LineAsync("SELECT other FROM made_view"));

            // It calls itself, and ends with its own name: both are the new one's.
            (await CreateAsync(_session.Client, Here("MADE"), "Function", "CREATE FUNCTION f(n NUMBER) RETURN NUMBER IS\nBEGIN\n  IF n <= 1 THEN RETURN 1; END IF;\n  RETURN n * f(n - 1);\nEND f;")).ShouldBeCreated();
            Assert.Equal("24", await _schema.LineAsync("SELECT made(4) FROM dual"));
            await using (var reader = await OracleTestSchema.CreateAsync(_fixture, "CREATE SESSION"))
            {
                await _schema.ExecAsync($"GRANT EXECUTE ON made TO {reader.User}");
                (await CreateAsync(_session.Client, Here("MADE"), "Function", "CREATE FUNCTION f(n NUMBER) RETURN NUMBER IS BEGIN RETURN n * 5; END;", replace: true)).ShouldBeCreated();
                Assert.Equal("20", await _schema.LineAsync("SELECT made(4) FROM dual"));
                // The permission stayed.
                Assert.Equal("1", await _schema.LineAsync("SELECT COUNT(*) FROM user_tab_privs_made WHERE table_name = 'MADE'"));
            }

            // One of the other kind: the function goes. Nothing is left of the name that the check used.
            (await CreateAsync(_session.Client, Here("MADE"), "Function", "CREATE PROCEDURE p(n OUT NUMBER) IS BEGIN n := 1; END;", replace: true)).ShouldBeCreated("Permissions given on the old object are gone.");
            Assert.Equal("PROCEDURE MADE VALID,TABLE T VALID,VIEW MADE_VIEW VALID", await _schema.LineAsync("SELECT object_type || ' ' || object_name || ' ' || status FROM user_objects ORDER BY 1"));
        }

        // Oracle would create a routine with mistakes, and put it in the old one's place.
        [Fact]
        public async Task A_replacement_that_fails_leaves_the_old_object()
        {
            await _schema.ExecAsync("CREATE FUNCTION old_one RETURN NUMBER IS BEGIN RETURN 5; END;", "CREATE VIEW old_view AS SELECT 5 AS x FROM dual");
            var before = await ObjectsAsync();

            (await CreateAsync(_session.Client, Here("OLD_ONE"), "Function", "CREATE FUNCTION f RETURN NUMBER IS BEGIN RETURN nope; END;", replace: true)).ShouldHaveFailed("Oracle finds mistakes in it: ");
            (await CreateAsync(_session.Client, Here("NEW_ONE"), "Function", "CREATE FUNCTION f RETURN NUMBER IS BEGIN RETURN nope; END;")).ShouldHaveFailed("PLS-00201: identifier 'NOPE' must be declared");
            (await CreateAsync(_session.Client, Here("OLD_ONE"), "Procedure", "CREATE PROCEDURE p IS BEGIN SELECT 1 FROM not_there; END;", replace: true)).ShouldHaveFailed("ORA-00942");
            var failed = await CreateAsync(_session.Client, Here("OLD_VIEW"), "View", "CREATE VIEW v AS SELECT x FROM not_there", replace: true);
            failed.ShouldHaveFailed("ORA-00942");
            // Nothing was made, so nothing is said to be left.
            Assert.DoesNotContain("MDBNAV", failed.Text("error"));
            (await CreateAsync(_session.Client, Here("OLD_ONE"), "Function", "CREATE FUNCTION f RETURN NUMBER IS BEGIN RETURN 6; END;")).ShouldHaveFailed("already exists. It was made after the check.");

            Assert.Equal(before, await ObjectsAsync());
        }

        // With all warnings on, over 100 of them can come before the first error. The old routine has to stay all the same.
        [Fact]
        public async Task A_mistake_behind_many_warnings_is_still_found()
        {
            await using var own = await OracleTestSchema.CreateAsync(_fixture);
            await own.ExecAsync("CREATE FUNCTION old_one(p NUMBER) RETURN NUMBER IS BEGIN RETURN p; END;",
                "CREATE OR REPLACE TRIGGER all_warnings AFTER LOGON ON SCHEMA BEGIN EXECUTE IMMEDIATE 'ALTER SESSION SET PLSQL_WARNINGS=''ENABLE:ALL'''; END;");
            var connection = await _fixture.ConnectAsync(_session, _fixture.ConnectBody(own.User, OracleTestSchema.Password));
            // Each of these draws a warning about its parameter.
            var locals = string.Concat(Enumerable.Range(1, 150).Select(i => $"PROCEDURE q{i}(a IN OUT VARCHAR2) IS BEGIN a := 'x'; END;\n"));

            var dto = await CreateAsync(_session.Client, new Place(connection, own.User, own.User, "OLD_ONE"), "Function",
                $"CREATE FUNCTION old_one(p NUMBER) RETURN NUMBER IS\n{locals}BEGIN RETURN nope; END;", replace: true);

            dto.ShouldHaveFailed("Oracle finds mistakes in it: ");
            Assert.Contains("PLS-00201", dto.Text("error"));
            Assert.Equal("3", await own.LineAsync("SELECT old_one(3) FROM dual"));
        }

        // Oracle runs a SQL macro while it creates the view that declares it: such a view never gets there, and nothing of it runs.
        [Theory]
        [InlineData("MADE", false)]
        [InlineData("OLD_VIEW", true)]
        public async Task A_view_with_a_SQL_macro_runs_nothing(string name, bool replace)
        {
            await _schema.ExecAsync("CREATE TABLE victim (id NUMBER)", "INSERT INTO victim VALUES (1)", "CREATE VIEW old_view AS SELECT 5 AS x FROM dual");
            const string View = "CREATE VIEW v AS WITH FUNCTION m RETURN VARCHAR2 SQL_MACRO IS PRAGMA AUTONOMOUS_TRANSACTION; BEGIN DELETE FROM victim; COMMIT; RETURN 'SELECT 1 AS x FROM dual'; END; SELECT x FROM m()";

            await _session.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(Here(name), "View", View, replace)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("1", await _schema.LineAsync("SELECT COUNT(*) FROM victim"));
            Assert.Equal("5", await _schema.LineAsync("SELECT x FROM old_view"));
        }

        // The message names the routine as the user knows it, not as the check did.
        [Fact]
        public async Task A_mistake_is_told_without_the_checks_name()
        {
            var failed = await CreateAsync(_session.Client, Here("X"), "Procedure", "CREATE PROCEDURE p IS BEGIN p(1); END;");

            failed.ShouldHaveFailed("PLS-00306: wrong number or types of arguments in call to 'X'");
            Assert.DoesNotContain("MDBNAV", failed.Text("error"));
            Assert.Empty(await ObjectsAsync());
        }

        [Theory]
        [InlineData("Procedure", "CREATE PROCEDURE p IS BEGIN NULL; END;\n/\nDROP TABLE t", true)]
        // To the server these are one text, with a mistake in it.
        [InlineData("Procedure", "CREATE PROCEDURE p IS BEGIN NULL; END; DROP TABLE t", false)]
        [InlineData("Procedure", "CREATE PROCEDURE p IS BEGIN NULL; END; BEGIN EXECUTE IMMEDIATE 'DROP TABLE t'; END;", false)]
        [InlineData("View", "CREATE VIEW v AS SELECT 1 AS x FROM dual; DROP TABLE t", true)]
        [InlineData("View", "CREATE FORCE VIEW v AS SELECT 1 AS x FROM nowhere", true)]
        [InlineData("View", "DROP TABLE t", true)]
        // Nothing ends it in a script, which then did nothing and was reported as created.
        [InlineData("View", "CREATE VIEW v AS SELECT 1 AS x FROM dual WHERE dummy = 'X", true)]
        [InlineData("View", "CREATE VIEW v AS SELECT 1 AS x FROM dual /* cut", true)]
        public async Task A_second_statement_never_runs(string kind, string statement, bool isRefused)
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER)");

            if (isRefused)
            {
                await _session.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(Here("MADE"), kind, statement)).ShouldBeAsync(HttpStatusCode.BadRequest);
            }
            else
            {
                Assert.Equal("Failed", (await CreateAsync(_session.Client, Here("MADE"), kind, statement)).Text("status"));
            }
            Assert.Equal("TABLE T VALID", await _schema.LineAsync("SELECT object_type || ' ' || object_name || ' ' || status FROM user_objects"));
        }

        [Fact]
        public async Task A_routine_in_another_schema_needs_the_right_to_remove_what_the_check_makes()
        {
            await using var other = await OracleTestSchema.CreateAsync(_fixture, "CREATE SESSION, CREATE ANY PROCEDURE, ALTER ANY PROCEDURE, CREATE ANY VIEW");
            var connection = await _fixture.ConnectAsync(_session, _fixture.ConnectBody(other.User, OracleTestSchema.Password));
            var place = new Place(connection, _schema.User, _schema.User, "MADE");
            const string Statement = "CREATE PROCEDURE p IS BEGIN NULL; END;";
            var why = $"To look for mistakes the app first makes the routine under another name and removes that one. In {_schema.User} this needs the right DROP ANY PROCEDURE, which this user doesn't have.";

            (await CreateAsync(_session.Client, place, "Procedure", Statement)).ShouldHaveFailed(why);
            await _schema.AsSystemAsync($"GRANT DROP ANY PROCEDURE TO {other.User}");
            (await CreateAsync(_session.Client, place, "Procedure", Statement)).ShouldBeCreated();
            const string View = "CREATE VIEW v AS SELECT 1 AS x FROM dual";
            (await CreateAsync(_session.Client, place with { Name = "MADE_VIEW" }, "View", View)).ShouldBeCreated();
            // To replace one it is made for the check as well. Without this right 21 doesn't even show it, and refuses the CREATE itself.
            await _schema.ExecAsync($"GRANT SELECT ON made_view TO {other.User}");
            (await CreateAsync(_session.Client, place with { Name = "MADE_VIEW" }, "View", View, replace: true)).ShouldHaveFailed(why.Replace("routine", "view").Replace("PROCEDURE", "VIEW"));
            await _schema.AsSystemAsync($"GRANT DROP ANY VIEW TO {other.User}");
            (await CreateAsync(_session.Client, place with { Name = "MADE_VIEW" }, "View", View, replace: true)).ShouldBeCreated();

            Assert.Equal("PROCEDURE MADE VALID,VIEW MADE_VIEW VALID", await _schema.LineAsync("SELECT object_type || ' ' || object_name || ' ' || status FROM user_objects ORDER BY 1"));
        }

        // A word that must stay as it is when the object is replaced.
        [Fact]
        public async Task A_noneditionable_routine_is_replaced_as_one()
        {
            await _schema.ExecAsync("CREATE NONEDITIONABLE FUNCTION fixed_one RETURN NUMBER IS BEGIN RETURN 5; END;");

            (await CreateAsync(_session.Client, Here("FIXED_ONE"), "Function", "CREATE FUNCTION f RETURN NUMBER IS BEGIN RETURN 6; END;", replace: true)).ShouldBeCreated();

            Assert.Equal("6", await _schema.LineAsync("SELECT fixed_one FROM dual"));
            Assert.Equal("N", await _schema.LineAsync("SELECT editionable FROM user_objects"));
        }

        // The word decides what a routine can use, so the check has to have it too.
        [Fact]
        public async Task What_a_noneditionable_routine_cant_use_is_found_before_the_old_one_goes()
        {
            await _schema.AsSystemAsync($"ALTER USER {_schema.User} ENABLE EDITIONS");
            await _schema.ExecAsync("CREATE NONEDITIONABLE FUNCTION fixed_one RETURN NUMBER IS BEGIN RETURN 5; END;", "CREATE EDITIONABLE FUNCTION other RETURN NUMBER IS BEGIN RETURN 6; END;");
            var before = await ObjectsAsync();

            (await CreateAsync(_session.Client, Here("FIXED_ONE"), "Function", "CREATE FUNCTION f RETURN NUMBER IS BEGIN RETURN other; END;", replace: true)).ShouldHaveFailed("Oracle finds mistakes in it: ");

            Assert.Equal(before, await ObjectsAsync());
        }

        // Compiled under another name the new one is fine, because what it calls still calls the old one. In its place neither would work.
        [Theory]
        [InlineData("RETURN through(p) + q", "It uses THROUGH, which needs OLD_ONE itself.")]
        [InlineData("RETURN near_one(p) + q", "It uses NEAR_ONE, which needs OLD_ONE itself.")]
        [InlineData("RETURN a_package.n(p) + q", "It uses A_PACKAGE, which needs OLD_ONE itself.")]
        // The old one is taken for it, and its own parameters aren't.
        [InlineData("IF p = 0 THEN RETURN old_one; END IF; RETURN q", "It uses OLD_ONE, which is there already, where it may mean itself")]
        public async Task Two_routines_that_would_need_each_other_are_refused(string body, string why)
        {
            await _schema.ExecAsync("CREATE FUNCTION old_one(p NUMBER DEFAULT 1) RETURN NUMBER IS BEGIN RETURN p; END;", "CREATE FUNCTION near_one(p NUMBER) RETURN NUMBER IS BEGIN RETURN old_one(p); END;",
                "CREATE FUNCTION \"Between\"(p NUMBER) RETURN NUMBER IS BEGIN RETURN near_one(p); END;", "CREATE SYNONYM through FOR \"Between\"",
                "CREATE PACKAGE a_package IS d NUMBER := old_one(1); FUNCTION n(p NUMBER) RETURN NUMBER; END;", "CREATE PACKAGE BODY a_package IS FUNCTION n(p NUMBER) RETURN NUMBER IS BEGIN RETURN p; END; END;");
            var before = await ObjectsAsync();

            (await CreateAsync(_session.Client, Here("OLD_ONE"), "Function", $"CREATE FUNCTION old_one(p NUMBER DEFAULT 1, q NUMBER DEFAULT 1) RETURN NUMBER IS BEGIN {body}; END;", replace: true)).ShouldHaveFailed(why);

            Assert.Equal(before, await ObjectsAsync());
        }

        // Oracle accepts it, and then neither works.
        [Fact]
        public async Task A_view_that_would_need_itself_through_a_function_is_refused()
        {
            await _schema.ExecAsync("CREATE VIEW old_view AS SELECT 5 AS x FROM dual", "CREATE FUNCTION reads_it RETURN NUMBER IS n NUMBER; BEGIN SELECT x INTO n FROM old_view; RETURN n; END;",
                "CREATE FUNCTION near_one RETURN NUMBER IS BEGIN RETURN reads_it; END;", "CREATE FUNCTION apart RETURN NUMBER IS BEGIN RETURN 6; END;");
            var before = await ObjectsAsync();

            (await CreateAsync(_session.Client, Here("OLD_VIEW"), "View", "CREATE VIEW v AS SELECT near_one AS x FROM dual", replace: true)).ShouldHaveFailed("It uses NEAR_ONE, which needs OLD_VIEW itself.");

            Assert.Equal(before, await ObjectsAsync());
            // A column's name is no use of the function.
            (await CreateAsync(_session.Client, Here("OLD_VIEW"), "View", "CREATE VIEW v AS SELECT apart AS x, 1 AS near_one FROM dual", replace: true)).ShouldBeCreated();
            Assert.Equal("6", await _schema.LineAsync("SELECT near_one FROM dual"));
            (await CreateAsync(_session.Client, Here("OLD_VIEW"), "View", "CREATE VIEW v AS SELECT x FROM old_view", replace: true)).ShouldHaveFailed("It reads OLD_VIEW, which it would replace.");
            Assert.Equal("6", await _schema.LineAsync("SELECT x FROM old_view"));
        }

        [Fact]
        public async Task A_circle_through_another_schema_is_found()
        {
            await using var far = await OracleTestSchema.CreateAsync(_fixture);
            await _schema.ExecAsync("CREATE VIEW old_view AS SELECT 5 AS x FROM dual", $"GRANT SELECT ON old_view TO {far.User} WITH GRANT OPTION");
            await far.ExecAsync($"CREATE FUNCTION far_one RETURN NUMBER IS n NUMBER; BEGIN SELECT x INTO n FROM {_schema.User}.old_view; RETURN n; END;", $"GRANT EXECUTE ON far_one TO {_schema.User} WITH GRANT OPTION");
            var before = await ObjectsAsync();

            (await CreateAsync(_session.Client, Here("OLD_VIEW"), "View", $"CREATE VIEW v AS SELECT {far.User}.far_one AS x FROM dual", replace: true)).ShouldHaveFailed("It uses FAR_ONE, which needs OLD_VIEW itself.");

            Assert.Equal(before, await ObjectsAsync());
            Assert.Equal("5", await far.LineAsync("SELECT far_one FROM dual"));
        }

        // Under the other name it would call the old one of its former name, and give other results without an error.
        [Fact]
        public async Task A_routine_that_calls_itself_never_calls_the_one_that_had_its_name()
        {
            await _schema.ExecAsync("CREATE FUNCTION fac(n NUMBER DEFAULT 1) RETURN NUMBER IS BEGIN RETURN -99; END;");
            var pg = await _session.ConnectAsync();
            static string Text(string body) => $"CREATE FUNCTION fac(n NUMBER DEFAULT 1) RETURN NUMBER IS BEGIN IF n <= 1 THEN RETURN 1; END IF; {body}; END;";

            Answer(_app.Handler, Text("IF n = 2 THEN RETURN 2 * fac; END IF; RETURN n * fac(n - 1)"));
            var refused = await PostAsync(_session.Client, "convert", Body(PgPlace(pg, "smoke_noop"), Here("FAC2"), "Procedure"));
            Assert.Equal("", refused.Text("statement"));
            Assert.StartsWith("In the AI's answer the function is named FAC, and this name also stands where", refused.Text("whyNotCreate"));
            Assert.EndsWith(Text("IF n = 2 THEN RETURN 2 * fac; END IF; RETURN n * fac(n - 1)"), refused.Text("script").TrimEnd());

            Answer(_app.Handler, Text("RETURN n * fac(n - 1)"));
            var read = await PostAsync(_session.Client, "convert", Body(PgPlace(pg, "smoke_noop"), Here("FAC2"), "Procedure"));
            (await CreateAsync(_session.Client, Here("FAC2"), "Procedure", read.Text("statement"))).ShouldBeCreated();
            Assert.Equal("24", await _schema.LineAsync("SELECT fac2(4) FROM dual"));
        }

        // One query for each object took too long for a few hundred of them.
        [Fact]
        public async Task What_uses_many_objects_is_checked_in_time()
        {
            await _schema.ExecAsync("CREATE FUNCTION old_one RETURN NUMBER IS BEGIN RETURN 5; END;", "CREATE VIEW v0 AS SELECT 1 AS x FROM dual",
                "BEGIN FOR i IN 1 .. 600 LOOP EXECUTE IMMEDIATE 'CREATE VIEW v' || i || ' AS SELECT x FROM v' || (CASE WHEN MOD(i, 30) = 0 THEN 0 ELSE i - 1 END); END LOOP; END;",
                "DECLARE c CLOB := 'CREATE VIEW all_of_them AS SELECT x FROM v29'; BEGIN FOR i IN 2 .. 20 LOOP c := c || ' UNION ALL SELECT x FROM v' || (30 * i - 1); END LOOP; EXECUTE IMMEDIATE c; END;");

            (await CreateAsync(_session.Client, Here("OLD_ONE"), "Function", "CREATE FUNCTION f RETURN NUMBER IS n NUMBER; BEGIN SELECT COUNT(*) INTO n FROM all_of_them; RETURN n; END;", replace: true)).ShouldBeCreated();

            Assert.Equal("20", await _schema.LineAsync("SELECT old_one FROM dual"));
        }

        // Only the text of the package needs the old one, and nothing waits for that.
        [Fact]
        public async Task A_package_whose_text_needs_the_old_one_is_no_circle()
        {
            await _schema.ExecAsync("CREATE FUNCTION old_one(p NUMBER) RETURN NUMBER IS BEGIN RETURN p; END;", "CREATE PACKAGE a_package IS FUNCTION n(p NUMBER) RETURN NUMBER; END;",
                "CREATE PACKAGE BODY a_package IS FUNCTION n(p NUMBER) RETURN NUMBER IS BEGIN IF p = 0 THEN RETURN 0; END IF; RETURN old_one(p - 1) + 1; END; END;");

            (await CreateAsync(_session.Client, Here("OLD_ONE"), "Function", "CREATE FUNCTION f(p NUMBER) RETURN NUMBER IS BEGIN RETURN a_package.n(p); END;", replace: true)).ShouldBeCreated();

            Assert.Equal("3", await _schema.LineAsync("SELECT old_one(3) FROM dual"));
        }

        [Fact]
        public async Task A_name_with_another_meaning_in_the_routine_is_no_mistake()
        {
            await _schema.ExecAsync("CREATE TABLE orders (amount NUMBER)", "INSERT INTO orders VALUES (7)");

            (await CreateAsync(_session.Client, Here("TOTAL"), "Function", "CREATE FUNCTION total RETURN NUMBER IS n NUMBER; BEGIN SELECT SUM(total.amount) INTO n FROM orders total; RETURN n; END total;")).ShouldBeCreated();

            Assert.Equal("7", await _schema.LineAsync("SELECT total FROM dual"));
        }

        // The compile waits for somebody who changes what it uses, longer than the app does, and the server makes the routine after all.
        [Fact]
        public async Task A_check_that_ends_late_leaves_nothing()
        {
            await _schema.ExecAsync("CREATE PROCEDURE busy IS BEGIN DBMS_SESSION.SLEEP(45); END;");
            var running = _schema.ExecAsync("BEGIN busy; END;");
            await Task.Delay(TimeSpan.FromSeconds(2));
            var replacing = _schema.ExecAsync("CREATE OR REPLACE PROCEDURE busy IS BEGIN NULL; END;");
            await Task.Delay(TimeSpan.FromSeconds(2));

            (await CreateAsync(_session.Client, Here("MADE"), "Procedure", "CREATE PROCEDURE p IS BEGIN busy; END;")).ShouldHaveFailed("The server didn't check it in time. You can open it as a script. To look for mistakes the app makes it as MDBNAV_CHECK_");

            await Task.WhenAll(running, replacing);
            // First it is made.
            await Task.Delay(TimeSpan.FromSeconds(5));
            Assert.Equal("PROCEDURE BUSY VALID", await _schema.LineAsync("SELECT object_type || ' ' || object_name || ' ' || status FROM user_objects"));
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleObjectConversionTestsOnFree : OracleObjectConversionTests, IClassFixture<AssistantAppFixture>
    {
        public OracleObjectConversionTestsOnFree(OracleFreeAppFixture fixture, AssistantAppFixture app) : base(fixture, app)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleObjectConversionTestsOnXe : OracleObjectConversionTests, IClassFixture<AssistantAppFixture>
    {
        public OracleObjectConversionTestsOnXe(OracleXeAppFixture fixture, AssistantAppFixture app) : base(fixture, app)
        {
        }
    }
}

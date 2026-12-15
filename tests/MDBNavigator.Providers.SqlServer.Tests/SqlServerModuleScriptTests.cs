namespace MDBNavigator.Providers.SqlServer.Tests
{
    public class SqlServerModuleScriptTests
    {
        private static SqlServerModuleInfo Module(string? definition, string schema = "dbo", string name = "p", bool isEncrypted = false,
            bool usesQuotedIdentifier = true, bool usesAnsiNulls = true, bool hasNumberedProcedures = false, bool isSigned = false, string? assemblyName = null) => new()
        {
            Schema = schema,
            Name = name,
            Definition = definition,
            IsEncrypted = isEncrypted,
            UsesQuotedIdentifier = usesQuotedIdentifier,
            UsesAnsiNulls = usesAnsiNulls,
            HasNumberedProcedures = hasNumberedProcedures,
            IsSigned = isSigned,
            AssemblyName = assemblyName,
            AssemblyMember = "Ns.Math.Add"
        };

        private static string Script(SqlServerModuleInfo module, params string[] indexes) => SqlServerModuleScript.Definition(module, indexes, []);

        [Fact]
        public void The_definition_is_the_stored_text_with_CREATE_OR_ALTER_and_GO()
        {
            Assert.Equal(
                "-- why\r\ncreate or alter procedure dbo.p as select 1 -- one\nGO\n",
                Script(Module("-- why\r\ncreate procedure dbo.p as select 1 -- one\r\n\r\n")));
        }

        [Theory]
        // As written, with the case of the CREATE.
        [InlineData("CREATE VIEW dbo.p AS SELECT 1", "CREATE OR ALTER VIEW dbo.p AS SELECT 1")]
        [InlineData("Create View [dbo].[p] as select 1", "Create or alter View [dbo].[p] as select 1")]
        [InlineData("create /* c */ proc -- d\n \"dbo\".\"p\" as select 1", "create or alter /* c */ proc -- d\n \"dbo\".\"p\" as select 1")]
        // What SQL Server stores for CREATE OR ALTER: the spaces don't add up over the edits.
        [InlineData("CREATE   PROCEDURE dbo.p as select 1", "CREATE OR ALTER PROCEDURE dbo.p as select 1")]
        // An old name or schema, or no schema.
        [InlineData("create procedure dbo.old_name as exec dbo.old_name", "create or alter procedure [dbo].[p] as exec dbo.old_name")]
        [InlineData("create procedure other.p as select 1", "create or alter procedure [dbo].[p] as select 1")]
        [InlineData("create procedure p;1 as select 1", "create or alter procedure [dbo].[p];1 as select 1")]
        [InlineData("create procedure DBO.p as select 1", "create or alter procedure [dbo].[p] as select 1")]
        // What SQL Server accepts before and between the words.
        [InlineData(";create procedure dbo.old as select 1", ";create or alter procedure [dbo].[p] as select 1")]
        [InlineData("\u0001create\u200Bprocedure\u0002dbo.old as select 1", "\u0001create or alter\u200Bprocedure\u0002[dbo].[p] as select 1")]
        [InlineData("-- create proc fake '\rcreate procedure dbo.old as select 1", "-- create proc fake '\rcreate or alter procedure [dbo].[p] as select 1")]
        // A text whose start can't be read stays as it is.
        [InlineData("something else", "something else")]
        // An empty schema part (the login's default schema) is replaced by the object's.
        [InlineData("create procedure .p as select 1", "create or alter procedure [dbo].[p] as select 1")]
        // A NUL is no blank (the readers may use it as an end marker): before or inside the header the text isn't read, and is
        // shown as stored.
        [InlineData("\0create procedure dbo.old as select 1", "\0create procedure dbo.old as select 1")]
        [InlineData("create\0procedure dbo.old as select 1", "create\0procedure dbo.old as select 1")]
        [InlineData("create procedure dbo.old\0as select 1", "create or alter procedure [dbo].[p]\0as select 1")]
        public void The_header_is_made_to_run_again(string definition, string expected)
        {
            Assert.Equal(expected, SqlServerModuleScript.Runnable(definition, "dbo", "p"));
        }

        [Fact]
        public void A_new_name_is_quoted()
        {
            Assert.Equal("create or alter view [My]] schema].[My View] as select 1", SqlServerModuleScript.Runnable("create view dbo.v as select 1", "My] schema", "My View"));
        }

        [Fact]
        public void Options_that_were_off_are_off_around_the_definition()
        {
            Assert.Equal(
                "SET QUOTED_IDENTIFIER OFF;\nSET ANSI_NULLS OFF;\nGO\n"
                + "create or alter procedure dbo.p as select \"it's\"\nGO\n"
                + "SET QUOTED_IDENTIFIER ON;\nSET ANSI_NULLS ON;\nGO\n",
                Script(Module("create procedure dbo.p as select \"it's\"", usesQuotedIdentifier: false, usesAnsiNulls: false)));
            Assert.StartsWith("SET ANSI_NULLS OFF;\nGO\ncreate or alter",
                Script(Module("create procedure dbo.p as select 1", usesAnsiNulls: false)));
        }

        [Fact]
        public void An_indexed_views_indexes_follow_it()
        {
            Assert.Equal(
                "-- Running this drops the view's indexes and makes them again. If the script is stopped or fails in between, the indexes stay gone until the part that makes them is run.\nGO\n"
                + "create or alter view dbo.p with schemabinding as select 1\nGO\nCREATE INDEX a;\nCREATE INDEX b;\nGO\n",
                Script(Module("create view dbo.p with schemabinding as select 1"), "CREATE INDEX a;", "CREATE INDEX b;"));
        }

        // Compression, statistics and the like go with the indexes, and the script doesn't make them again.
        [Fact]
        public void What_an_indexed_view_loses_is_named()
        {
            Assert.StartsWith(
                "-- Running this drops the view's indexes and makes them again. Not made again: statistics [s DROP TABLE t--], [s2]; compression. If the script is stopped or fails in between, the indexes stay gone until the part that makes them is run.\nGO\ncreate or alter view",
                SqlServerModuleScript.Definition(Module("create view dbo.p as select 1"), ["CREATE INDEX a;"],
                [
                    new() { What = "statistics", Name = "s\nDROP TABLE t--" },
                    new() { What = "statistics", Name = "s2" },
                    new() { What = "compression" }
                ]));
        }

        // An indexed view is altered in two parts; a script that stops in between leaves it without them.
        [Fact]
        public void The_indexed_views_comment_says_what_a_stop_in_between_leaves()
        {
            Assert.StartsWith("-- Running this drops the view's indexes and makes them again. "
                + "If the script is stopped or fails in between, the indexes stay gone until the part that makes them is run.\nGO\n",
                Script(Module("create view dbo.p with schemabinding as select 1"), "CREATE INDEX a;"));
        }

        // SELF becomes whoever runs the ALTER, so a text run by someone else changes whose rights its code uses. The catalog
        // keeps only the user it was resolved to; the stored text says SELF.
        [Theory]
        [InlineData("create procedure dbo.p with execute as self as select 1")]
        [InlineData("create procedure dbo.p @a int = 5, @b nvarchar(9) = N'x' with recompile, execute as self as select 1")]
        [InlineData("create procedure dbo.p with exec as /* c */ SELF as select 1")]
        [InlineData("create procedure dbo.p with encryption, EXECUTE -- c\n AS Self as select 1")]
        [InlineData("create function dbo.p (@a int) returns @t table (a int default (0)) with execute as self as begin return end")]
        [InlineData("create function dbo.p () returns int with schemabinding, execute as self as begin return 1 end")]
        public void A_module_that_executes_as_self_says_so(string stored)
        {
            Assert.StartsWith("-- Running this makes the module run as you (EXECUTE AS SELF).\nGO\ncreate or alter", Script(Module(stored)));
            Assert.StartsWith("-- Running this drops the module's signature.\n-- Running this makes the module run as you (EXECUTE AS SELF).\nGO\ncreate or alter",
                Script(Module(stored, isSigned: true)));
        }

        // A word in a comment, a string, a name, a parameter list or the body is no EXECUTE AS SELF: a note that isn't true
        // would be worse than none.
        [Theory]
        [InlineData("create procedure dbo.p as select 1")]
        [InlineData("create procedure dbo.p with execute as caller as select 1")]
        [InlineData("create procedure dbo.p with execute as owner as select 1")]
        [InlineData("create procedure dbo.p with execute as 'self' as select 1")]
        [InlineData("create procedure dbo.p with execute as 'dbo' as select 1")]
        [InlineData("create procedure dbo.p -- with execute as self\n as select 1")]
        [InlineData("create procedure dbo.p /* with execute as self */ as select 1")]
        [InlineData("create procedure dbo.p @a nvarchar(30) = 'with execute as self' as select 1")]
        [InlineData("create procedure dbo.p @a nvarchar(30) = 'it''s', @b int = 1 as select 1")]
        [InlineData("create procedure dbo.[execute as self] as select 1")]
        [InlineData("create function dbo.p (@execute int, @a nvarchar(9) = 'x) execute as self') returns int as begin return 1 end")]
        [InlineData("create procedure dbo.p as execute as self; select 1")]
        [InlineData("create procedure dbo.p as exec ('x'); revert; execute as user = 'u'")]
        [InlineData("create view dbo.p as select 'execute as self' as a")]
        [InlineData("create procedure dbo.p with execute as")]
        [InlineData("create procedure dbo.p with execute as 'unclosed")]
        public void Other_texts_do_not_say_it(string stored)
        {
            Assert.False(SqlServerModuleHeader.ExecutesAsSelf(stored));
            Assert.DoesNotContain("EXECUTE AS SELF", Script(Module(stored)));
        }

        [Fact]
        public void A_signed_module_says_that_its_signature_goes()
        {
            Assert.Equal("-- Running this drops the module's signature.\nGO\ncreate or alter procedure dbo.p as select 1\nGO\n",
                Script(Module("create procedure dbo.p as select 1", isSigned: true)));
        }

        // Whatever is stored, running the script sends the module as one batch: a line with only GO would end it there and
        // run the rest on its own. Here "GO" is a table alias, the name of a procedure, ...
        [Theory]
        [InlineData("create procedure dbo.p as\nselect * from dbo.t\nGO\n delete from dbo.t", "select * from dbo.t\n[GO]\n delete from dbo.t")]
        [InlineData("create view dbo.p as select 1 as\r\n  go  \r\n", "select 1 as\r\n  [go]")]
        [InlineData("create procedure dbo.p as select 1 as\nGo -- GO\n, 2", "select 1 as\n[Go] -- GO\n, 2")]
        [InlineData("create procedure dbo.p as exec\nGO 5", "exec\n[GO] 5")]
        [InlineData("create procedure dbo.p as select 1 as\nGO\n, 2 as\nGO\n", "select 1 as\n[GO]\n, 2 as\n[GO]")]
        [InlineData("create procedure\nGO\nas select 1", "create or alter procedure\n[dbo].[p]\nas select 1")]
        // A label can't be bracketed.
        [InlineData("create procedure dbo.p as goto -- x\nGO\nselect 1 GO: return", "goto -- x\n/**/GO\nselect 1 GO: return")]
        // The editor turns a lone \r into a line break.
        [InlineData("create procedure dbo.p as select 1 as\rGO\r, 2", "select 1 as\r[GO]\r, 2")]
        [InlineData("create procedure dbo.p as select 1 -- one\rGO --\r delete from dbo.t", "-- one\r[GO] --\r delete from dbo.t")]
        // Not a GO line to the splitter.
        [InlineData("create procedure dbo.p as select '\nGO\n', [\nGO\n] /*\nGO\n*/ from t", "select '\nGO\n', [\nGO\n] /*\nGO\n*/ from t")]
        public void A_definition_is_one_batch(string stored, string expected)
        {
            var script = Script(Module(stored));

            Assert.EndsWith(expected + "\nGO\n", script);
            Assert.Equal(script[..^4], Assert.Single(SqlServerScriptSplitter.Split(script)).Text);
            Assert.Single(SqlServerScriptSplitter.Split(script.Replace("\r\n", "\n").Replace('\r', '\n')));
        }

        // The same for texts put together at random from the pieces the splitter's rules know.
        [Fact]
        public void A_definition_is_one_batch_whatever_the_text()
        {
            string[] pieces = ["\n", "\r", "\r\n", "GO", "go", " ", "\t", "--", "/*", "*/", "'", "''", "\"", "[", "]", "5", ";", "goto", "select", "GOTO1", ":", "\u200B", "\u0001"];
            var random = new Random(28);
            for (var n = 0; n < 20_000; n++)
            {
                var tail = string.Concat(Enumerable.Range(0, random.Next(1, 25)).Select(_ => pieces[random.Next(pieces.Length)]));
                var text = ("create procedure dbo.p as select 1 " + tail).TrimEnd();
                var bracketed = SqlServerScriptSplitter.BracketGoLines(text);

                Assert.Equal(bracketed, Assert.Single(SqlServerScriptSplitter.Split(bracketed)).Text);
                Assert.Single(SqlServerScriptSplitter.Split(bracketed.Replace("\r\n", "\n").Replace('\r', '\n')));
            }
        }

        // The note is a batch of its own (one the splitter drops), so it doesn't become part of the procedure's text.
        [Fact]
        public void Numbered_procedures_are_named_as_left_out()
        {
            var script = Script(Module("create procedure dbo.p;1 as select 1", hasNumberedProcedures: true));

            Assert.Equal("-- Not in this script: the other procedures of this name ([p];2 and so on).\nGO\ncreate or alter procedure dbo.p;1 as select 1\nGO\n", script);
            Assert.Equal("create or alter procedure dbo.p;1 as select 1", Assert.Single(SqlServerScriptSplitter.Split(script)).Text);
        }

        [Fact]
        public void A_module_without_a_text_says_why()
        {
            Assert.Equal("-- The definition of [dbo].[p] is encrypted.", Script(Module(null, isEncrypted: true)));
            Assert.Equal("-- The definition of [dbo].[p] is not shown: this login needs the VIEW DEFINITION permission for it.",
                Script(Module(null)));
            Assert.Equal("-- [dbo].[p] is a CLR module: its code is Ns.Math.Add in the assembly [my asm], not T-SQL.",
                Script(Module(null, assemblyName: "my asm")));
            Assert.Equal("-- The definition of [dbo].[a DROP TABLE t--] is encrypted.",
                Script(Module(null, name: "a\nDROP TABLE t--", isEncrypted: true)));
        }
    }
}

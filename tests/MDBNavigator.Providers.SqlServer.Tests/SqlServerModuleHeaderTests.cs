namespace MDBNavigator.Providers.SqlServer.Tests
{
    // Which batches have a module's header, and the name's last part, are tested in SqlServerErrorPlaceTests
    // (CreatedModuleName reads the same header); here the rest of it.
    public class SqlServerModuleHeaderTests
    {
        [Theory]
        [InlineData("create procedure p as select 1", "p", null, "p")]
        [InlineData("create view [a]] b] . \"c\"\"d\" as select 1", "[a]] b] . \"c\"\"d\"", "a] b", "c\"d")]
        [InlineData("/* x */ CREATE FUNCTION dbo.f(@a int) returns int", "dbo.f", "dbo", "f")]
        [InlineData("create proc db.dbo.p;1 as select 1", "db.dbo.p", "dbo", "p")]
        [InlineData(" ; /* x */ ;create proc dbo.p as select 1", "dbo.p", "dbo", "p")]
        [InlineData("\u0001create proc\u001Fp\u200Bas select 1", "p", null, "p")]
        [InlineData("-- create proc x '\rcreate proc dbo.p as select 1", "dbo.p", "dbo", "p")]
        public void The_name_is_found_with_its_schema(string text, string nameText, string? schema, string name)
        {
            var header = SqlServerModuleHeader.Read(text)!;

            Assert.Equal(nameText, text[header.NameStart..header.NameEnd]);
            Assert.Equal(schema, header.Schema);
            Assert.Equal(name, header.Name);
        }

        // CREATE PROCEDURE .p works: the empty schema part stands for the login's default schema.
        [Theory]
        [InlineData("create procedure .p as select 1", ".p", "", "p")]
        [InlineData("create procedure . /* x */ [p] as select 1", ". /* x */ [p]", "", "p")]
        public void An_empty_schema_part_is_read(string text, string nameText, string schema, string name)
        {
            var header = SqlServerModuleHeader.Read(text)!;

            Assert.Equal(nameText, text[header.NameStart..header.NameEnd]);
            Assert.Equal(schema, header.Schema);
            Assert.Equal(name, header.Name);
            Assert.Null(SqlServerModuleHeader.Read("create procedure ."));
        }

        // A NUL is no blank: the readers may use '\0' as an end marker, so a header with one in it isn't read.
        [Theory]
        [InlineData("\0create proc p as select 1")]
        [InlineData("create\0proc p as select 1")]
        [InlineData("create proc\0p as select 1")]
        public void A_NUL_is_not_a_blank(string text)
        {
            Assert.Null(SqlServerModuleHeader.Read(text));
        }

        [Theory]
        [InlineData("-- c\ncreate view v as select 1", true, "-- c\ncreate")]
        [InlineData("CREATE   PROCEDURE p as select 1", true, "CREATE")]
        [InlineData("create or alter view v as select 1", false, "create")]
        [InlineData("alter view v as select 1", false, "alter")]
        public void CREATE_alone_is_told_from_CREATE_OR_ALTER_and_ALTER(string text, bool isPlainCreate, string upToVerb)
        {
            var header = SqlServerModuleHeader.Read(text)!;

            Assert.Equal(isPlainCreate, header.IsPlainCreate);
            Assert.Equal(upToVerb, text[..header.VerbEnd]);
        }
    }
}

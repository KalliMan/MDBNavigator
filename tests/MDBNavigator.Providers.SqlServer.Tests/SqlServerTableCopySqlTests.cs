namespace MDBNavigator.Providers.SqlServer.Tests
{
    // What a table copy makes, refuses and says, from catalog rows. That values survive it is tested against a real SQL Server
    // (API tests, SqlServerTableCopyTests).
    public class SqlServerTableCopySqlTests
    {
        private static SqlServerColumnInfo Column(string name, string type = "int", short maxLength = 4, byte precision = 0, byte scale = 0, string? collation = null, int? codePage = null)
            => new()
            {
                Name = name, TypeName = type, TypeSchema = "sys", BaseTypeName = type, MaxLength = maxLength, Precision = precision, Scale = scale, IsNullable = true, IsRowVersion = type == "timestamp",
                ColumnCollation = collation ?? (type.Contains("char") || type.Contains("text") ? "Polish_CI_AS" : null), CodePage = codePage ?? 1250
            };

        private static SqlServerTableParts Table(params SqlServerColumnInfo[] columns)
            => new() { Table = new() { Schema = "dbo", Name = "t" }, Columns = columns };

        private static SqlServerCopyPlan Create(SqlServerTableParts source, bool sameDatabase = false, params SqlServerUserType[] types)
            => SqlServerTableCopySql.Create(source, "My] s", "copy", sameDatabase, types);

        private static SqlServerCopyPlan Append(SqlServerTableParts source, SqlServerTableParts target, bool sameDatabase = false)
            => SqlServerTableCopySql.Append(source, target, sameDatabase);

        private static bool Fits(SqlServerColumnInfo source, SqlServerColumnInfo target, bool sameDatabase = false)
            => SqlServerTableCopySql.Fits(source, target, sameDatabase);

        // ---- A new table ----

        [Fact]
        public void A_new_table_has_unnamed_rules_and_its_key_comes_after_the_rows()
        {
            var plan = Create(new()
            {
                Table = new() { Schema = "dbo", Name = "t" },
                Columns =
                [
                    new() { Name = "a]b", TypeName = "int", BaseTypeName = "int", IsIdentity = true, IdentitySeed = "5", IdentityIncrement = "-2" },
                    new() { Name = "n", TypeName = "varchar", BaseTypeName = "varchar", MaxLength = 10, ColumnCollation = "Greek_CI_AS", IsNullable = true, HasDefault = true, DefaultName = "DF_n", DefaultDefinition = "('x')" },
                    new() { Name = "c", TypeName = "int", BaseTypeName = "int", IsComputed = true, ComputedDefinition = "([a]]b]*(2))" },
                    new() { Name = "r", TypeName = "timestamp", BaseTypeName = "timestamp", MaxLength = 8, IsRowVersion = true }
                ],
                Indexes = [new() { Id = 1, Name = "PK_t", Type = 1, IsPrimaryKey = true }, new() { Id = 2, Name = "IX", Type = 2 }],
                IndexColumns = [new() { IndexId = 1, Name = "a]b", KeyOrdinal = 1 }]
            });

            Assert.Null(plan.Problem);
            Assert.Equal("""
                CREATE TABLE [My]] s].[copy]
                (
                    [a]]b] int IDENTITY(5,-2) NOT NULL,
                    [n] varchar(10) COLLATE Greek_CI_AS NULL DEFAULT ('x'),
                    [c] AS ([a]]b]*(2)),
                    [r] rowversion NOT NULL
                );
                """.ReplaceLineEndings("\n"), plan.CreateTable);
            Assert.Equal("ALTER TABLE [My]] s].[copy] ADD PRIMARY KEY CLUSTERED ([a]]b]);", plan.AddPrimaryKey);
            Assert.Equal("SELECT NULL, [a]]b], [n] FROM [dbo].[t]", plan.Select);
            Assert.Equal(["a]b", "n"], plan.Writes.Select(w => w.Target));
            Assert.True(plan.WritesIdentity);
            Assert.Equal(["The new table doesn't have these of the source's: indexes [IX].", "SQL Server gives the rowversion column [r] new values."], plan.Notes);
        }

        [Fact]
        public void A_users_type_is_kept_only_when_the_target_has_the_same_one()
        {
            var column = new SqlServerColumnInfo { Name = "p", TypeName = "phone", TypeSchema = "dbo", IsUserDefinedType = true, BaseTypeName = "nvarchar", MaxLength = 50, ColumnCollation = "Polish_CI_AS", IsNullable = true };
            var same = new SqlServerUserType { Schema = "dbo", Name = "phone", BaseTypeName = "nvarchar", MaxLength = 50, Collation = "Polish_CI_AS" };

            Assert.Contains("[p] [dbo].[phone] NULL", Create(Table(column), types: same).CreateTable);
            foreach (var other in new SqlServerUserType[]
            {
                new() { Schema = "dbo", Name = "phone", BaseTypeName = "nvarchar", MaxLength = 40, Collation = "Polish_CI_AS" },
                new() { Schema = "dbo", Name = "phone", BaseTypeName = "varchar", MaxLength = 50, Collation = "Polish_CI_AS" },
                new() { Schema = "dbo", Name = "phone", BaseTypeName = "nvarchar", MaxLength = 50, Collation = "Greek_CI_AS" }
            })
            {
                var plan = Create(Table(column), types: other);
                Assert.Contains("[p] nvarchar(25) COLLATE Polish_CI_AS NULL", plan.CreateTable);
                Assert.Equal(["Column [p] has the type nvarchar(25): the target database has no type [dbo].[phone] like the source's."], plan.Notes);
            }

            // A CLR type can't be replaced.
            var clr = new SqlServerColumnInfo { Name = "p", TypeName = "point", TypeSchema = "dbo", IsUserDefinedType = true };
            Assert.Equal("The target database has no type [dbo].[point], which column [p] needs. Create the type there first.", Create(Table(clr)).Problem);
            Assert.Null(Create(Table(clr), types: new SqlServerUserType { Schema = "dbo", Name = "point" }).Problem);
        }

        [Fact]
        public void An_xml_collection_belongs_to_its_database()
        {
            var column = new SqlServerColumnInfo { Name = "x", TypeName = "xml", BaseTypeName = "xml", MaxLength = -1, XmlCollectionSchema = "dbo", XmlCollection = "xc", IsNullable = true };

            Assert.Contains("[x] xml(CONTENT [dbo].[xc])", Create(Table(column), sameDatabase: true).CreateTable);
            var other = Create(Table(column));
            Assert.Contains("[x] xml NULL", other.CreateTable);
            Assert.Equal(["Column [x] is xml without its XML schema collection."], other.Notes);
        }

        [Fact]
        public void What_the_login_may_not_see_is_said()
        {
            var plan = Create(new()
            {
                Table = new() { Schema = "dbo", Name = "t" },
                Columns = [
                    new() { Name = "a", TypeName = "int", BaseTypeName = "int", HasDefault = true },
                    new() { Name = "c", TypeName = "int", BaseTypeName = "int", IsComputed = true },
                    new() { Name = "h", IsTypeHidden = true, BaseTypeName = "int", MaxLength = 4 }],
                Indexes = [new() { Id = 1, IsPrimaryKey = true }],
                IndexColumns = [new() { IndexId = 1, Name = "c", KeyOrdinal = 1 }]
            });

            Assert.Null(plan.AddPrimaryKey);
            Assert.DoesNotContain("[c]", plan.CreateTable);
            Assert.Equal([
                "Column [h] has the type int: the source login may not see the type it really has.",
                "Not copied, because this login may not see how the source defines it: the default of [a], computed column [c], the primary key."], plan.Notes);
        }

        [Fact]
        public void A_disabled_primary_key_is_left_out()
        {
            var plan = Create(new()
            {
                Table = new() { Schema = "dbo", Name = "t" },
                Columns = [Column("a")],
                Indexes = [new() { Id = 2, IsPrimaryKey = true, IsDisabled = true }],
                IndexColumns = [new() { IndexId = 2, Name = "a", KeyOrdinal = 1 }]
            });

            Assert.Null(plan.AddPrimaryKey);
            Assert.Equal(["The primary key is not copied: it is disabled in the source."], plan.Notes);
        }

        [Fact]
        public void Sources_that_cannot_be_copied()
        {
            Assert.StartsWith("The source is a graph table.", Create(new() { Table = new() { Schema = "dbo", Name = "t", IsNode = true }, Columns = [Column("a")] }).Problem);
            Assert.Equal("Column [v] is encrypted (Always Encrypted), and the app doesn't have its key.",
                Create(Table(Column("a"), new() { Name = "v", TypeName = "int", BaseTypeName = "int", IsEncrypted = true })).Problem);
            Assert.StartsWith("Column [v] is masked for the source login",
                Create(Table(new SqlServerColumnInfo { Name = "v", TypeName = "int", BaseTypeName = "int", IsMasked = true, IsMaskedForLogin = true, MaskingFunction = "default()" })).Problem);
            Assert.StartsWith("Column [c] is computed, and the table has columns that are masked for the source login",
                Create(Table(Column("a"), new() { Name = "c", TypeName = "int", BaseTypeName = "int", IsComputed = true, ComputedDefinition = "([b])", IsMaskedForLogin = true })).Problem);
            Assert.Equal("Column [v] has the type vector, which the app can't copy yet.", Create(Table(Column("v", "vector", 20))).Problem);
            Assert.Equal("The table has no column whose values can be copied.", Create(Table(Column("r", "timestamp", 8))).Problem);
        }

        // ---- The rows ----

        [Theory]
        [InlineData("int", "[c]")]
        [InlineData("hierarchyid", "CONVERT(varbinary(max), [c])")]
        [InlineData("geography", "CONVERT(varbinary(max), [c])")]
        [InlineData("xml", "CONVERT(nvarchar(max), [c], 1)")]
        // The same collation on both sides.
        [InlineData("varchar", "[c]")]
        public void How_a_value_travels(string type, string expected)
        {
            Assert.EndsWith($", {expected} FROM [dbo].[t]", Create(Table(Column("c", type, 20))).Select);
        }

        [Theory]
        // Into Unicode first, or the other code page would lose characters.
        [InlineData("varchar", "nvarchar", "CONVERT(nvarchar(20), [c]) COLLATE Greek_CI_AS")]
        [InlineData("text", "ntext", "CONVERT(nvarchar(max), [c]) COLLATE Greek_CI_AS")]
        [InlineData("nvarchar", "nvarchar", "[c] COLLATE Greek_CI_AS")]
        [InlineData("varchar", "varchar", "[c] COLLATE Greek_CI_AS")]
        public void Text_gets_the_target_columns_collation(string from, string to, string expected)
        {
            var plan = Append(Table(Column("c", from, 20)), Table(Column("c", to, 40, collation: "Greek_CI_AS")));

            Assert.Null(plan.Problem);
            Assert.EndsWith($", {expected} FROM [dbo].[t]", plan.Select);
        }

        [Fact]
        public void Values_that_would_change_are_checked_by_the_source()
        {
            var plan = Create(Table(Column("a"), Column("n", "nvarchar", 20), Column("x", "xml", -1), Column("j", "varchar", 20, codePage: 932), Column("v", "sql_variant", 8016), Column("u", "varchar", 20, codePage: 65001)));

            Assert.StartsWith("SELECT CASE WHEN (", plan.Select);
            Assert.Contains("THEN CONVERT(int, N'MDBNavigator column 1') WHEN ", plan.Select);
            Assert.Contains("THEN CONVERT(int, N'MDBNavigator column 2') WHEN ", plan.Select);
            Assert.Contains("THEN CONVERT(int, N'MDBNavigator column 3') WHEN ", plan.Select);
            Assert.Contains("THEN CONVERT(int, N'MDBNavigator column 4') WHEN ", plan.Select);
            Assert.Contains("THEN CONVERT(int, N'MDBNavigator variant 4') WHEN ", plan.Select);
            Assert.Contains("THEN CONVERT(int, N'MDBNavigator column 5') END, [a], ", plan.Select);

            string? Meaning(string marker) => SqlServerTableCopySql.CheckProblem($"Conversion failed when converting the nvarchar value 'MDBNavigator {marker}' to data type int.", plan.Writes);
            Assert.StartsWith("Column [n] has text with half a character", Meaning("column 1"));
            Assert.StartsWith("Column [x] has XML", Meaning("column 2"));
            Assert.StartsWith("Column [j] has text with bytes that are no character of its code page (932)", Meaning("column 3"));
            Assert.StartsWith("Column [v] has text with half a character", Meaning("column 4"));
            Assert.StartsWith("The sql_variant column [v] has a varchar text of more than 4,000 bytes.", Meaning("variant 4"));
            Assert.StartsWith("Column [u] has text with bytes that are no character of its code page (65001)", Meaning("column 5"));
            Assert.Null(Meaning("column 6"));
            Assert.Null(SqlServerTableCopySql.CheckProblem("Conversion failed when converting the varchar value 'x' to data type int.", plan.Writes));
        }

        [Theory]
        [InlineData(5L, 5L, 5L, null)]
        // Without rows the last count is a trigger's.
        [InlineData(0L, 0L, 1L, null)]
        [InlineData(5L, 5L, 4L, "only 4 of 5 rows")]
        [InlineData(5L, 4L, 4L, "sent 5 rows, but 4 arrived")]
        [InlineData(5L, 0L, 0L, "sent 5 rows, but 0 arrived")]
        [InlineData(null, 4L, 4L, "sent an unknown number of rows, but 4 arrived")]
        public void All_counts_have_to_agree(long? sent, long received, long inserted, string? expected)
        {
            var problem = SqlServerTableCopySql.CountProblem(sent, received, inserted);

            Assert.Equal(expected is null, problem is null);
            Assert.Contains(expected ?? "", problem ?? "");
        }

        // ---- An existing table ----

        [Fact]
        public void Columns_are_matched_by_name_then_by_the_only_one_that_differs_in_case()
        {
            var plan = Append(
                Table(Column("Id"), Column("a"), Column("A"), Column("b"), Column("only")),
                Table(Column("ID"), Column("A"), Column("B"), Column("b"), Column("r", "timestamp", 8)));

            Assert.Equal(["Id>ID", "A>A", "b>b"], plan.Writes.Select(w => $"{w.Source.Name}>{w.Target}"));
            Assert.Equal(["a", "only"], plan.Skipped);
            Assert.False(plan.WritesIdentity);
        }

        [Fact]
        public void Columns_that_SQL_Server_fills_are_never_written()
        {
            var plan = Append(Table(Column("a"), Column("b"), Column("c"), Column("d")), Table(
                Column("a"),
                // The exact name counts, not the one that could be written.
                Column("B"),
                new() { Name = "b", TypeName = "int", BaseTypeName = "int", IsComputed = true },
                Column("c", "timestamp", 8),
                new() { Name = "d", TypeName = "datetime2", BaseTypeName = "datetime2", IsGeneratedAlways = true }));

            Assert.Equal(["a"], plan.Writes.Select(w => w.Target));
            Assert.Empty(plan.Skipped);
            Assert.Equal(["SQL Server fills these columns of the target itself, so their values were not copied: [b], [c], [d]."], plan.Notes);
        }

        [Fact]
        public void Triggers_are_named_and_an_INSTEAD_OF_trigger_is_refused()
        {
            SqlServerTableParts With(bool isInsteadOf) => new() { Table = new() { Name = "t" }, Columns = [Column("a")], InsertTriggers = [new() { Name = "tr", IsInsteadOf = isInsteadOf }] };

            Assert.Equal(["The target has triggers, which run for the rows that are added and may change or remove them or add others: [tr]."], Append(Table(Column("a")), With(false)).Notes);
            Assert.StartsWith("The target has the INSTEAD OF trigger [tr]", Append(Table(Column("a")), With(true)).Problem);
        }

        // What would be rounded, cut or replaced without an error (checked against SQL Server 2022 and SqlClient 8).
        [Theory]
        [InlineData("decimal", 4, "decimal", 2)]
        [InlineData("decimal", 1, "int", 0)]
        [InlineData("decimal", 5, "money", 4)]
        [InlineData("decimal", 2, "float", 0)]
        [InlineData("money", 4, "decimal", 3)]
        [InlineData("int", 0, "real", 0)]
        [InlineData("int", 0, "bit", 0)]
        [InlineData("bigint", 0, "float", 0)]
        [InlineData("float", 0, "real", 0)]
        [InlineData("float", 0, "decimal", 10)]
        [InlineData("datetime2", 7, "datetime", 3)]
        [InlineData("datetime2", 7, "datetime2", 6)]
        [InlineData("datetime2", 0, "date", 0)]
        [InlineData("datetime2", 0, "datetimeoffset", 7)]
        [InlineData("datetimeoffset", 0, "datetime2", 7)]
        [InlineData("datetime", 3, "smalldatetime", 0)]
        [InlineData("time", 7, "time", 0)]
        [InlineData("nvarchar", 0, "varchar", 0)]
        [InlineData("int", 0, "nvarchar", 0)]
        [InlineData("nvarchar", 0, "int", 0)]
        [InlineData("varchar", 0, "date", 0)]
        [InlineData("xml", 0, "nvarchar", 0)]
        [InlineData("nvarchar", 0, "xml", 0)]
        [InlineData("varbinary", 0, "binary", 0)]
        [InlineData("uniqueidentifier", 0, "nvarchar", 0)]
        [InlineData("int", 0, "sql_variant", 0)]
        [InlineData("geometry", 0, "geography", 0)]
        public void What_could_change_a_value_does_not_fit(string from, byte fromScale, string to, byte toScale)
        {
            Assert.False(Fits(Column("a", from, 20, 38, fromScale), Column("a", to, 40, 38, toScale)));
            Assert.Contains("Some values could change on the way", Append(Table(Column("a", from, 20, 38, fromScale)), Table(Column("a", to, 40, 38, toScale))).Problem
                ?? "");
        }

        [Fact]
        public void Text_of_another_code_page_and_cut_blanks_do_not_fit()
        {
            Assert.True(Fits(Column("a", "varchar", 20, collation: "Polish_CI_AS", codePage: 1250), Column("a", "varchar", 20, collation: "Czech_CI_AS", codePage: 1250)));
            Assert.False(Fits(Column("a", "varchar", 20, codePage: 1250), Column("a", "varchar", 20, codePage: 1252)));
            Assert.True(Fits(Column("a", "varchar", 20, codePage: 1250), Column("a", "nvarchar", 40, codePage: 1252)));
            // Made with ANSI_PADDING OFF.
            var cut = new SqlServerColumnInfo { Name = "a", TypeName = "varbinary", BaseTypeName = "varbinary", MaxLength = 20, IsAnsiPadded = false };
            Assert.False(Fits(Column("a", "varbinary", 20), cut));
            Assert.True(Fits(cut, cut));
        }

        // A collection rewrites values: an xs:decimal 1.50 becomes 1.5.
        [Fact]
        public void Xml_fits_only_without_a_schema_collection_or_into_the_same_one()
        {
            static SqlServerColumnInfo Xml(string? collection = null, bool isDocument = false, bool isHidden = false)
                => new() { Name = "x", TypeName = "xml", BaseTypeName = "xml", MaxLength = -1, XmlCollectionSchema = collection is null ? null : "dbo", XmlCollection = collection, IsXmlDocument = isDocument, IsXmlCollectionHidden = isHidden };

            Assert.True(Fits(Xml(), Xml()));
            Assert.True(Fits(Xml("xc"), Xml()));
            Assert.True(Fits(Xml("xc"), Xml("xc"), sameDatabase: true));
            Assert.False(Fits(Xml("xc"), Xml("xc")));
            Assert.False(Fits(Xml("xc"), Xml("other"), sameDatabase: true));
            Assert.False(Fits(Xml("xc"), Xml("xc", isDocument: true), sameDatabase: true));
            Assert.False(Fits(Xml(), Xml("xc"), sameDatabase: true));
            Assert.False(Fits(Xml(), Xml(isHidden: true)));
            Assert.Equal("Some values could change on the way: [x] xml into xml with the XML schema collection [dbo].[xc], which can rewrite values. Change the target's columns, or copy into a new table.",
                Append(Table(Xml()), Table(Xml("xc"))).Problem);
        }

        [Theory]
        [InlineData("t", null)]
        [InlineData(" x]'\"🙂", null)]
        [InlineData("#t", "temporary table")]
        [InlineData("a\0b", "doesn't take in a name")]
        public void Names(string name, string? expected)
        {
            Assert.Contains(expected ?? "", SqlServerTableCopySql.NameProblem(name) ?? "");
            Assert.Equal(expected is null, SqlServerTableCopySql.NameProblem(name) is null);
        }

        [Fact]
        public void A_name_has_at_most_128_characters()
        {
            Assert.Null(SqlServerTableCopySql.NameProblem(new string('x', 128)));
            Assert.Equal("The table name is longer than SQL Server's limit of 128 characters.", SqlServerTableCopySql.NameProblem(new string('x', 129)));
        }
    }
}

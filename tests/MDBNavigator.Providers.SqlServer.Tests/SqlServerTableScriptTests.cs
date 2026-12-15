namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The text built from a table's catalog rows. That the scripts run, and make the same table, is tested against a real
    // SQL Server (API tests, SqlServerScriptRoundTripTests).
    public class SqlServerTableScriptTests
    {
        private static SqlServerColumnInfo Column(string name, string type = "int", short maxLength = 4, byte precision = 0, byte scale = 0)
            => new() { Name = name, TypeName = type, TypeSchema = "sys", MaxLength = maxLength, Precision = precision, Scale = scale, IsNullable = true };

        private static string Create(SqlServerTableParts parts) => SqlServerTableScript.Create(parts);

        private static SqlServerTableInfo Table(string name = "t") => new() { Schema = "dbo", Name = name };

        [Theory]
        [InlineData("int", 4, 10, 0, "int")]
        [InlineData("char", 10, 0, 0, "char(10)")]
        [InlineData("varchar", 8000, 0, 0, "varchar(8000)")]
        [InlineData("varchar", -1, 0, 0, "varchar(max)")]
        // Two bytes a character.
        [InlineData("nchar", 14, 0, 0, "nchar(7)")]
        [InlineData("nvarchar", 8000, 0, 0, "nvarchar(4000)")]
        [InlineData("nvarchar", -1, 0, 0, "nvarchar(max)")]
        [InlineData("binary", 5, 0, 0, "binary(5)")]
        [InlineData("varbinary", -1, 0, 0, "varbinary(max)")]
        [InlineData("decimal", 9, 10, 2, "decimal(10,2)")]
        [InlineData("numeric", 17, 38, 0, "numeric(38,0)")]
        [InlineData("time", 3, 8, 0, "time(0)")]
        [InlineData("datetime2", 8, 27, 7, "datetime2(7)")]
        [InlineData("datetimeoffset", 8, 29, 2, "datetimeoffset(2)")]
        [InlineData("datetime", 8, 23, 3, "datetime")]
        [InlineData("float", 8, 53, 0, "float")]
        [InlineData("text", 16, 0, 0, "text")]
        [InlineData("sysname", 256, 0, 0, "sysname")]
        [InlineData("hierarchyid", 892, 0, 0, "hierarchyid")]
        [InlineData("timestamp", 8, 0, 0, "rowversion")]
        [InlineData("xml", -1, 0, 0, "xml")]
        [InlineData("json", -1, 0, 0, "json")]
        // SQL Server 2025: 8 bytes, then 4 for each dimension.
        [InlineData("vector", 20, 0, 0, "vector(3)")]
        public void A_type_is_written_as_a_column_definition_takes_it(string type, short maxLength, byte precision, byte scale, string expected)
        {
            Assert.Equal(expected, SqlServerTableScript.TypeText(Column("c", type, maxLength, precision, scale)));
        }

        [Fact]
        public void A_users_type_and_an_xml_collection_are_named_with_their_schema()
        {
            Assert.Equal("[My]] s].[phone no]", SqlServerTableScript.TypeText(new() { TypeName = "phone no", TypeSchema = "My] s", IsUserDefinedType = true, MaxLength = 50 }));
            Assert.Equal("xml(CONTENT [dbo].[x]]c])", SqlServerTableScript.TypeText(new() { TypeName = "xml", XmlCollectionSchema = "dbo", XmlCollection = "x]c" }));
            Assert.Equal("xml(DOCUMENT [dbo].[xc])",
                SqlServerTableScript.TypeText(new() { TypeName = "xml", XmlCollectionSchema = "dbo", XmlCollection = "xc", IsXmlDocument = true }));
        }

        [Fact]
        public void A_table_is_written_with_its_columns_and_constraints()
        {
            var script = Create(new()
            {
                Table = Table("My]table"),
                Columns =
                [
                    new() { Name = "id", TypeName = "bigint", IsIdentity = true, IdentitySeed = "-5", IdentityIncrement = "3", IsIdentityNotForReplication = true },
                    new() { Name = "a b", TypeName = "varchar", MaxLength = 10, Collation = "Latin1_General_BIN2", HasDefault = true, DefaultName = "DF_a", DefaultDefinition = "('x')" },
                    new() { Name = "s", TypeName = "int", IsNullable = true, IsSparse = true, HasDefault = true, DefaultName = "DF__t__s__1", IsDefaultSystemNamed = true, DefaultDefinition = "((1))" },
                    new() { Name = "g", TypeName = "uniqueidentifier", IsRowGuidCol = true },
                    new() { Name = "m", TypeName = "nvarchar", MaxLength = 20, IsNullable = true, MaskingFunction = "partial(1, \"x''x\", 1)" },
                    new() { Name = "cs", TypeName = "xml", IsNullable = true, IsColumnSet = true },
                    new() { Name = "c1", TypeName = "int", IsNullable = true, IsComputed = true, ComputedDefinition = "([id]*(2))" },
                    new() { Name = "c2", TypeName = "int", IsComputed = true, ComputedDefinition = "(isnull([s],(0)))" },
                    new() { Name = "c3", TypeName = "int", IsComputed = true, IsPersisted = true, ComputedDefinition = "(isnull([s],(0)))" }
                ],
                Indexes =
                [
                    new() { Id = 1, Name = "UQ_a", Type = 1, IsUnique = true, IsUniqueConstraint = true, IgnoreDupKey = true, FillFactor = 70 },
                    new() { Id = 2, Name = "PK__t__1", Type = 2, IsUnique = true, IsPrimaryKey = true, IsSystemNamed = true }
                ],
                IndexColumns =
                [
                    new() { IndexId = 1, Name = "a b", KeyOrdinal = 2 },
                    new() { IndexId = 1, Name = "s", KeyOrdinal = 1, IsDescending = true },
                    new() { IndexId = 2, Name = "id", KeyOrdinal = 1 }
                ],
                Checks =
                [
                    new() { Name = "CK_s", Definition = "([s]>(0))" },
                    new() { Name = "CK__t__2", IsSystemNamed = true, IsNotForReplication = true, Definition = "([s]<(9))" }
                ]
            });

            Assert.Equal("""
                CREATE TABLE [dbo].[My]]table]
                (
                    [id] bigint IDENTITY(-5,3) NOT FOR REPLICATION NOT NULL,
                    [a b] varchar(10) COLLATE Latin1_General_BIN2 NOT NULL CONSTRAINT [DF_a] DEFAULT ('x'),
                    [s] int SPARSE NULL DEFAULT ((1)),
                    [g] uniqueidentifier NOT NULL ROWGUIDCOL,
                    [m] nvarchar(10) MASKED WITH (FUNCTION = 'partial(1, "x''x", 1)') NULL,
                    [cs] xml COLUMN_SET FOR ALL_SPARSE_COLUMNS,
                    [c1] AS ([id]*(2)),
                    [c2] AS (isnull([s],(0))),
                    [c3] AS (isnull([s],(0))) PERSISTED NOT NULL,
                    PRIMARY KEY NONCLUSTERED ([id]),
                    CONSTRAINT [UQ_a] UNIQUE CLUSTERED ([s] DESC, [a b]) WITH (FILLFACTOR = 70, IGNORE_DUP_KEY = ON),
                    CONSTRAINT [CK_s] CHECK ([s]>(0)),
                    CHECK NOT FOR REPLICATION ([s]<(9))
                );
                """.ReplaceLineEndings("\n"), script);
        }

        [Fact]
        public void Indexes_come_after_the_table_in_a_batch_of_their_own()
        {
            var script = Create(new()
            {
                Table = Table(),
                Columns = [Column("a"), Column("b"), Column("c")],
                Indexes =
                [
                    new() { Id = 2, Name = "UX", Type = 2, IsUnique = true, HasFilter = true, Filter = "([a]>(1))" },
                    new()
                    {
                        Id = 3, Name = "IX", Type = 2, FillFactor = 80, IsPadded = true, NoRecompute = true, AllowRowLocks = false, AllowPageLocks = false,
                        OptimizeForSequentialKey = true, IsDisabled = true
                    },
                    new() { Id = 4, Name = "NCCI", Type = 6, CompressionDelay = 10, HasFilter = true, Filter = "([a]>(1))" },
                    // A memory-optimized table's hash index; on disk, an ordinary one.
                    new() { Id = 5, Name = "HX", Type = 7 },
                    new() { Id = 6, Name = "CX", Type = 5 }
                ],
                IndexColumns =
                [
                    new() { IndexId = 2, Name = "a", KeyOrdinal = 1, IsDescending = true },
                    new() { IndexId = 2, Name = "b", KeyOrdinal = 2 },
                    new() { IndexId = 2, Name = "c", IsIncluded = true },
                    new() { IndexId = 3, Name = "b", KeyOrdinal = 1 },
                    // The partitioning column of a partitioned index: neither key nor included.
                    new() { IndexId = 3, Name = "a" },
                    new() { IndexId = 4, Name = "a", IsIncluded = true },
                    new() { IndexId = 4, Name = "b", IsIncluded = true },
                    new() { IndexId = 5, Name = "c", KeyOrdinal = 1 },
                    new() { IndexId = 6, Name = "a", IsIncluded = true, OrderOrdinal = 2 },
                    new() { IndexId = 6, Name = "b", IsIncluded = true, OrderOrdinal = 1 }
                ]
            });

            var batches = SqlServerScriptSplitter.Split(script);
            Assert.Equal(3, batches.Count);
            Assert.Equal("""
                CREATE UNIQUE NONCLUSTERED INDEX [UX] ON [dbo].[t] ([a] DESC, [b]) INCLUDE ([c]) WHERE ([a]>(1));
                CREATE NONCLUSTERED INDEX [IX] ON [dbo].[t] ([b]) WITH (FILLFACTOR = 80, PAD_INDEX = ON, STATISTICS_NORECOMPUTE = ON, ALLOW_ROW_LOCKS = OFF, ALLOW_PAGE_LOCKS = OFF, OPTIMIZE_FOR_SEQUENTIAL_KEY = ON);
                CREATE NONCLUSTERED COLUMNSTORE INDEX [NCCI] ON [dbo].[t] ([a], [b]) WHERE ([a]>(1)) WITH (COMPRESSION_DELAY = 10);
                CREATE NONCLUSTERED INDEX [HX] ON [dbo].[t] ([c]);
                CREATE CLUSTERED COLUMNSTORE INDEX [CX] ON [dbo].[t] ORDER ([b], [a]);
                """.ReplaceLineEndings("\n"), batches[1].Text);
            Assert.Equal("ALTER INDEX [IX] ON [dbo].[t] DISABLE;", batches[2].Text);
        }

        [Fact]
        public void Foreign_keys_come_last_and_disabled_constraints_are_switched_off()
        {
            var script = Create(new()
            {
                Table = Table(),
                Columns = [Column("a"), Column("b")],
                Checks = [new() { Name = "CK__t__1", IsSystemNamed = true, IsDisabled = true, Definition = "([a]>(0))" }],
                ForeignKeys =
                [
                    new() { Id = 7, Name = "FK_x", ReferencedSchema = "o]", ReferencedTable = "p", OnDelete = "SET_NULL", OnUpdate = "CASCADE", IsDisabled = true },
                    new() { Id = 8, Name = "FK__t__2", IsSystemNamed = true, ReferencedSchema = "dbo", ReferencedTable = "t", OnDelete = "SET_DEFAULT", IsNotForReplication = true }
                ],
                ForeignKeyColumns =
                [
                    new() { ForeignKeyId = 7, Name = "a", ReferencedName = "x" },
                    new() { ForeignKeyId = 7, Name = "b", ReferencedName = "y" },
                    new() { ForeignKeyId = 8, Name = "b", ReferencedName = "a" }
                ]
            });

            // A disabled constraint keeps the name SQL Server gave it: the statement that switches it off needs one.
            Assert.Equal("""
                CREATE TABLE [dbo].[t]
                (
                    [a] int NULL,
                    [b] int NULL,
                    CONSTRAINT [CK__t__1] CHECK ([a]>(0))
                );
                GO

                ALTER TABLE [dbo].[t] ADD CONSTRAINT [FK_x] FOREIGN KEY ([a], [b]) REFERENCES [o]]].[p] ([x], [y]) ON DELETE SET NULL ON UPDATE CASCADE;
                ALTER TABLE [dbo].[t] ADD FOREIGN KEY ([b]) REFERENCES [dbo].[t] ([a]) ON DELETE SET DEFAULT NOT FOR REPLICATION;
                GO

                ALTER TABLE [dbo].[t] NOCHECK CONSTRAINT [CK__t__1];
                ALTER TABLE [dbo].[t] NOCHECK CONSTRAINT [FK_x];
                """.ReplaceLineEndings("\n"), script);
        }

        // With the clustered index disabled no other index can be made, and with a key disabled no foreign key to it. The
        // foreign key was disabled with its key, and NOCHECK must come before the table can't be reached any more.
        [Fact]
        public void Indexes_are_disabled_after_everything_is_made()
        {
            var script = Create(new()
            {
                Table = Table(),
                Columns = [Column("a"), Column("b")],
                Indexes =
                [
                    new() { Id = 1, Name = "PK__t__1", Type = 1, IsUnique = true, IsPrimaryKey = true, IsSystemNamed = true, IsDisabled = true },
                    new() { Id = 2, Name = "IX", Type = 2, IsDisabled = true }
                ],
                IndexColumns = [new() { IndexId = 1, Name = "a", KeyOrdinal = 1 }, new() { IndexId = 2, Name = "b", KeyOrdinal = 1 }],
                ForeignKeys = [new() { Id = 7, Name = "FK", ReferencedSchema = "dbo", ReferencedTable = "t", IsDisabled = true }],
                ForeignKeyColumns = [new() { ForeignKeyId = 7, Name = "b", ReferencedName = "a" }]
            });

            Assert.Equal(
            [
                "CREATE TABLE [dbo].[t]\n(\n    [a] int NULL,\n    [b] int NULL,\n    CONSTRAINT [PK__t__1] PRIMARY KEY CLUSTERED ([a])\n);",
                "CREATE NONCLUSTERED INDEX [IX] ON [dbo].[t] ([b]);",
                "ALTER TABLE [dbo].[t] ADD CONSTRAINT [FK] FOREIGN KEY ([b]) REFERENCES [dbo].[t] ([a]);",
                "ALTER TABLE [dbo].[t] NOCHECK CONSTRAINT [FK];\nALTER INDEX [PK__t__1] ON [dbo].[t] DISABLE;\nALTER INDEX [IX] ON [dbo].[t] DISABLE;"
            ], SqlServerScriptSplitter.Split(script).Select(batch => batch.Text));
        }

        [Fact]
        public void What_the_script_leaves_out_is_named_at_the_top()
        {
            var script = Create(new()
            {
                Table = Table(),
                Columns = [Column("a")],
                LeftOut =
                [
                    new() { What = "triggers", Name = "tr_a" },
                    new() { What = "triggers", Name = "tr\nDROP TABLE x--" },
                    new() { What = "permissions" }
                ]
            });

            Assert.StartsWith("-- The table has more than this script makes: triggers [tr_a], [tr DROP TABLE x--]; permissions.\nCREATE TABLE [dbo].[t]\n", script);
        }

        // A login without VIEW DEFINITION sees that there is a default, a check, ... but not its text. An index without its
        // filter would be another index, so it is left out as a whole.
        [Fact]
        public void What_the_login_may_not_see_is_named_at_the_top_and_left_out()
        {
            var script = Create(new()
            {
                Table = Table(),
                Columns =
                [
                    new() { Name = "a", TypeName = "int", IsNullable = true, HasDefault = true, DefaultName = "DF_a" },
                    new() { Name = "c", TypeName = "int", IsComputed = true }
                ],
                Indexes = [new() { Id = 2, Name = "UX", Type = 2, IsUnique = true, HasFilter = true }],
                IndexColumns = [new() { IndexId = 2, Name = "a", KeyOrdinal = 1 }],
                Checks = [new() { Name = "CK", IsDisabled = true }],
                ForeignKeys = [new() { Id = 7, Name = "FK", IsDisabled = true }],
                ForeignKeyColumns = [new() { ForeignKeyId = 7, Name = "a" }]
            });

            Assert.Equal("""
                -- Left out, because showing it needs the VIEW DEFINITION permission: computed column [c]; the default of [a]; index [UX]; check constraint [CK]; foreign key [FK].
                CREATE TABLE [dbo].[t]
                (
                    [a] int NULL
                );
                """.ReplaceLineEndings("\n"), script);
        }

        // A type or an XML schema collection the login may not see. An alias type has a base type to use instead, a CLR type
        // doesn't; a computed column of such a type needs none.
        [Fact]
        public void A_type_the_login_may_not_see_is_named()
        {
            SqlServerTableParts parts = new()
            {
                Table = Table(),
                Columns =
                [
                    new() { Name = "phone", TypeName = "varchar", MaxLength = 20, IsTypeHidden = true },
                    new() { Name = "place", IsTypeHidden = true },
                    new() { Name = "x", TypeName = "xml", IsXmlDocument = true, IsXmlCollectionHidden = true, IsNullable = true },
                    new() { Name = "c", TypeName = "varchar", IsTypeHidden = true, IsComputed = true, ComputedDefinition = "([phone])" }
                ]
            };

            Assert.Equal("""
                -- Left out, because showing it needs the VIEW DEFINITION permission: column [place] and its type; the type of [phone] (its base type is used); the XML schema collection of [x].
                CREATE TABLE [dbo].[t]
                (
                    [phone] varchar(20) NOT NULL,
                    [x] xml NULL,
                    [c] AS ([phone])
                );
                """.ReplaceLineEndings("\n"), Create(parts));
            // An insert only needs the names.
            Assert.Equal("INSERT INTO [dbo].[t] ([phone], [place], [x])\nVALUES (DEFAULT, DEFAULT, DEFAULT);", SqlServerTableScript.Insert(parts));
        }

        // Without the column the statement would fail, and the rest of the script with it.
        [Fact]
        public void What_uses_a_left_out_column_is_left_out_too()
        {
            var script = Create(new()
            {
                Table = Table(),
                Columns =
                [
                    new() { Name = "c1", TypeName = "int", IsComputed = true, IsPersisted = true },
                    Column("a"),
                    new() { Name = "place", IsTypeHidden = true },
                    new() { Name = "c2", TypeName = "float", IsComputed = true, ComputedDefinition = "([PLACE].[X])" }
                ],
                Indexes =
                [
                    new() { Id = 1, Name = "CX", Type = 5 },
                    new() { Id = 2, Name = "PK", Type = 2, IsUnique = true, IsPrimaryKey = true, IsDisabled = true },
                    new() { Id = 3, Name = "UQ", Type = 2, IsUnique = true, IsUniqueConstraint = true },
                    new() { Id = 4, Name = "IX", Type = 2 },
                    new() { Id = 5, Name = "IX_stays", Type = 2 }
                ],
                IndexColumns =
                [
                    // A clustered columnstore index has every column and names none.
                    new() { IndexId = 1, Name = "c1", IsIncluded = true },
                    new() { IndexId = 2, Name = "a", KeyOrdinal = 1 }, new() { IndexId = 2, Name = "c1", KeyOrdinal = 2 },
                    new() { IndexId = 3, Name = "c2", KeyOrdinal = 1 },
                    new() { IndexId = 4, Name = "a", KeyOrdinal = 1 }, new() { IndexId = 4, Name = "c1", IsIncluded = true },
                    new() { IndexId = 5, Name = "a", KeyOrdinal = 1 }, new() { IndexId = 5, Name = "c1" }
                ],
                Checks = [new() { Name = "CK", IsDisabled = true, Definition = "([place].[X]>(0))" }, new() { Name = "CK_stays", Definition = "([a]>(0))" }],
                ForeignKeys =
                [
                    new() { Id = 7, Name = "FK_from", ReferencedSchema = "dbo", ReferencedTable = "p", IsDisabled = true },
                    new() { Id = 8, Name = "FK_self", ReferencedSchema = "dbo", ReferencedTable = "t" },
                    new() { Id = 9, Name = "FK_stays", ReferencedSchema = "dbo", ReferencedTable = "p" }
                ],
                ForeignKeyColumns =
                [
                    new() { ForeignKeyId = 7, Name = "c1", ReferencedName = "x" },
                    new() { ForeignKeyId = 8, Name = "a", ReferencedName = "c1" },
                    new() { ForeignKeyId = 9, Name = "a", ReferencedName = "c1" }
                ]
            });

            Assert.Equal("""
                -- Left out, because showing it needs the VIEW DEFINITION permission: column [place] and its type; computed column [c1]; computed column [c2] (it uses [place]); primary key [PK] (it uses [c1]); unique constraint [UQ] (it uses [c2]); index [IX] (it uses [c1]); check constraint [CK] (it uses [place]); foreign key [FK_from] (it uses [c1]); foreign key [FK_self] (it uses [c1]).
                CREATE TABLE [dbo].[t]
                (
                    [a] int NULL,
                    CONSTRAINT [CK_stays] CHECK ([a]>(0))
                );
                GO

                CREATE CLUSTERED COLUMNSTORE INDEX [CX] ON [dbo].[t];
                CREATE NONCLUSTERED INDEX [IX_stays] ON [dbo].[t] ([a]);
                GO

                ALTER TABLE [dbo].[t] ADD CONSTRAINT [FK_stays] FOREIGN KEY ([a]) REFERENCES [dbo].[p] ([c1]);
                """.ReplaceLineEndings("\n"), script);
        }

        [Fact]
        public void A_graph_table_is_a_node_or_an_edge_without_its_own_columns()
        {
            SqlServerColumnInfo graphColumn = new() { Name = "$node_id_0A1B", TypeName = "nvarchar", MaxLength = 2000, IsGraphColumn = true };

            Assert.Equal("CREATE TABLE [dbo].[n]\n(\n    [a] int NULL\n) AS NODE;",
                Create(new() { Table = new() { Schema = "dbo", Name = "n", IsNode = true }, Columns = [graphColumn, Column("a")] }));
            Assert.Equal("CREATE TABLE [dbo].[e] AS EDGE;",
                Create(new() { Table = new() { Schema = "dbo", Name = "e", IsEdge = true }, Columns = [graphColumn] }));
            Assert.Equal("INSERT INTO [dbo].[e] ($from_id, $to_id, [a])\nVALUES (DEFAULT, DEFAULT, DEFAULT);",
                SqlServerTableScript.Insert(new() { Table = new() { Schema = "dbo", Name = "e", IsEdge = true }, Columns = [graphColumn, Column("a")] }));
        }

        // CREATE TABLE with no column isn't SQL: the comments are the whole script (a login that may not see the only column).
        [Fact]
        public void A_table_whose_every_column_is_left_out_has_only_the_comments()
        {
            SqlServerTableParts parts = new()
            {
                Table = Table(),
                Columns = [new() { Name = "place", IsTypeHidden = true }, new() { Name = "c", TypeName = "int", IsComputed = true }],
                Indexes = [new() { Id = 1, Name = "CX", Type = 5 }],
                Checks = [new() { Name = "CK", Definition = "(1=1)" }]
            };

            Assert.Equal("-- Left out, because showing it needs the VIEW DEFINITION permission: column [place] and its type; computed column [c].",
                Create(parts));
            Assert.Equal("-- Left out, because showing it needs the VIEW DEFINITION permission: column [place] and its type; computed column [c]. "
                + "This login may not see everything the table has, for example security policies and permissions.",
                Create(new() { Table = new() { Schema = "dbo", Name = "t", IsDefinitionHidden = true }, Columns = parts.Columns, Indexes = parts.Indexes, Checks = parts.Checks }));
        }

        // The catalog hides security policies and other people's permissions from a login without VIEW DEFINITION.
        [Fact]
        public void A_login_without_VIEW_DEFINITION_is_told_that_it_may_not_see_everything()
        {
            SqlServerTableInfo table = new() { Schema = "dbo", Name = "t", IsDefinitionHidden = true };
            var sentence = "This login may not see everything the table has, for example security policies and permissions.";

            // Also when nothing else is hidden; the script itself is the same.
            Assert.Equal($"-- {sentence}\nCREATE TABLE [dbo].[t]\n(\n    [a] int NULL\n);", Create(new() { Table = table, Columns = [Column("a")] }));
            Assert.Equal($"-- The table has more than this script makes: permissions.\n-- {sentence}\nCREATE TABLE [dbo].[t]\n(\n    [a] int NULL\n);",
                Create(new() { Table = table, Columns = [Column("a")], LeftOut = [new() { What = "permissions" }] }));
            Assert.StartsWith($"-- Left out, because showing it needs the VIEW DEFINITION permission: the default of [a]. {sentence}\nCREATE TABLE",
                Create(new() { Table = table, Columns = [new() { Name = "a", TypeName = "int", HasDefault = true, IsNullable = true }] }));
            Assert.DoesNotContain("may not see everything", Create(new() { Table = Table(), Columns = [Column("a")] }));
        }

        [Fact]
        public void An_insert_names_only_the_columns_it_can_fill()
        {
            SqlServerColumnInfo identity = new() { Name = "id", TypeName = "int", IsIdentity = true };

            Assert.Equal("INSERT INTO [dbo].[t] ([a b], [x]]y])\nVALUES (DEFAULT, DEFAULT);", SqlServerTableScript.Insert(new()
            {
                Table = Table(),
                Columns =
                [
                    identity,
                    Column("a b"),
                    new() { Name = "c", TypeName = "int", IsComputed = true },
                    new() { Name = "v", TypeName = "timestamp", IsRowVersion = true },
                    new() { Name = "p", TypeName = "datetime2", IsGeneratedAlways = true },
                    new() { Name = "cs", TypeName = "xml", IsColumnSet = true },
                    Column("x]y")
                ]
            }));
            Assert.Equal("INSERT INTO [dbo].[t] DEFAULT VALUES;", SqlServerTableScript.Insert(new() { Table = Table(), Columns = [identity] }));
        }
    }
}

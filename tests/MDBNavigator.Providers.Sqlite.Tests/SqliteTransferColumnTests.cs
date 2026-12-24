using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // What a shared type and its values become in a SQLite table, new or existing.
    public class SqliteTransferColumnTests
    {
        private static SharedColumn Shared(string name, SharedType type, bool isNullable = true, int? key = null, bool isNumbered = false)
            => new() { Name = name, Type = type, SourceType = $"source {type}", IsNullable = isNullable, KeyPosition = key, IsNumbered = isNumbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "s", Name = "t", Columns = columns };

        private static SqliteTransferPlan Create(SharedTable table, string name = "t", Func<string, string?>? whyNot = null, string? fileProblem = null, string schema = "main")
            => SqliteTransferSql.Create(table, schema, name, fileProblem, whyNot ?? (_ => null));

        private static string Said(TransferColumnReview column) => string.Join(" ", column.Remarks.Select(remark => $"{remark.Weight}: {remark.Text}"));

        private static SqliteTransferColumn Into(SharedType type, string declared, bool isStrict = false)
            => new(Shared("c", type), new SqliteEditColumn("c", declared, SqliteEditValue.AffinityOf(declared, isStrict)), isStrict);

        [Fact]
        public void A_new_table()
        {
            var plan = Create(Table(Shared("id", SharedType.Int32, false, 1, true), Shared("ok", SharedType.Boolean, false), Shared("price", SharedType.Decimal(10, 2)), Shared("any", SharedType.Decimal()),
                Shared("f", SharedType.Float32), Shared("na\"me", SharedType.Text(20)), Shared("none", SharedType.Text(0)), Shared("b", SharedType.Binary(16)), Shared("day", SharedType.Date), Shared("at", SharedType.Instant(6)), Shared("j", SharedType.Json)), "new");
            Assert.Null(plan.Review.Blocker);
            Assert.Equal("""
                CREATE TABLE "new" (
                    "id" integer NOT NULL,
                    "ok" boolean NOT NULL,
                    "price" decimal(10,2),
                    "any" numeric,
                    "f" real,
                    "na""me" varchar(20),
                    "none" text,
                    "b" blob,
                    "day" text,
                    "at" text,
                    "j" text,
                    PRIMARY KEY ("id" AUTOINCREMENT)
                );
                """, plan.Review.CreateTable, ignoreLineEndingDifferences: true);
            Assert.Equal("SQLite doesn't check the limits in a type: a varchar(20) takes longer texts, and a decimal(10,2) numbers with more digits.", Assert.Single(plan.Review.Remarks).Text);
            var columns = plan.Review.Columns.ToDictionary(column => column.Name);
            Assert.StartsWith("Fact: SQLite numbers new rows by itself", Said(columns["id"]));
            Assert.Equal("a number has more digits than SQLite keeps (about 16)", columns["any"].StopsIf);
            Assert.Null(columns["price"].StopsIf);
            Assert.Equal(("Fact: A negative zero (-0) is stored as 0.", "a number is NaN, which SQLite doesn't have"), (Said(columns["f"]), columns["f"].StopsIf));
            Assert.Equal("Loss: The limit of 16 bytes is not kept: SQLite checks none.", Said(columns["b"]));
            Assert.Equal("Fact: SQLite has no type for this: the values are texts, written as 2024-01-31.", Said(columns["day"]));
        }

        [Fact]
        public void Keys_and_numbering()
        {
            var plan = Create(Table(Shared("b", SharedType.Text(5), true, 2), Shared("a", SharedType.Int64, false, 1, true)));
            Assert.Contains("\"b\" varchar(5) NOT NULL,\n    \"a\" integer NOT NULL,\n    PRIMARY KEY (\"a\", \"b\")\n", plan.Review.CreateTable!);
            Assert.Equal("a value is NULL", plan.Review.Columns[0].StopsIf);
            Assert.StartsWith("Loss: The new column is a plain number", Said(plan.Review.Columns[1]));

            plan = Create(Table(Shared("a", SharedType.Int16, false, 1)));
            Assert.Contains("PRIMARY KEY (\"a\")", plan.Review.CreateTable!);
            Assert.Equal("Fact: SQLite gives a new row without a value here the next number by itself.", Said(plan.Review.Columns[0]));

            // MySQL's bigint unsigned.
            plan = Create(Table(Shared("a", SharedType.Decimal(20, 0), false, 1, true)));
            Assert.Contains("\"a\" decimal(20,0) NOT NULL,\n    PRIMARY KEY (\"a\")", plan.Review.CreateTable!);
            Assert.Equal("a number is beyond the whole numbers of 64 bits", plan.Review.Columns[0].StopsIf);
        }

        [Fact]
        public void What_speaks_against_a_new_table()
        {
            var table = Table(Shared("a", SharedType.Int16));
            Assert.Equal("Taken.", Create(table, whyNot: _ => "Taken.").Review.Blocker);
            Assert.Equal("Not here.", Create(table, whyNot: _ => "Taken.", fileProblem: "Not here.").Review.Blocker);
            Assert.Equal("A SQLite file has one schema: main.", Create(table, schema: "public").Review.Blocker);
            Assert.StartsWith("SQLite can't have one of the names: it has half of a character", Create(Table(Shared("a" + (char)0xD83D, SharedType.Int16))).Review.Blocker);
        }

        public static TheoryData<string, string, string?, string?, string?> Values => new()
        {
            { "Int64", "int", "9223372036854775807", "9223372036854775807", null },
            { "Int64", "real", "5", "5.0", null },
            { "Int64", "real", "9007199254740993", null, "SQLite keeps about 16 significant digits, and the value has more" },
            { "Int64", "", "5", "5", null },
            { "Int64", "text", "5", "'5'", null },
            { "Int64", "boolean", "2", null, "the target's column of the type boolean takes true or false, 1 or 0" },
            { "Boolean", "boolean", "true", "1", null },
            { "Boolean", "", "false", "0", null },
            { "Boolean", "text", "true", "'true'", null },
            { "Decimal", "decimal(5,1)", "1234.56", "1234.56", null },
            { "Decimal", "", "5", "5", null },
            { "Decimal", "", "1.5", "1.5", null },
            { "Decimal", "numeric", "12345678901234567.89", null, "SQLite keeps about 16 significant digits, and the value has more" },
            { "Decimal", "numeric", "18446744073709551615", null, "SQLite keeps whole numbers up to 9223372036854775807 exactly, larger ones with about 16 digits, and the value has more" },
            { "Decimal", "text", "18446744073709551615", "'18446744073709551615'", null },
            { "Float64", "real", "1E+300", "1E+300", null },
            { "Float64", "real", "-0", "0.0", null },
            { "Float64", "real", "-Infinity", "-9e999", null },
            { "Float64", "real", "NaN", null, "it is NaN, and SQLite has no such number" },
            { "Float64", "text", "NaN", "'NaN'", null },
            { "Float32", "", "0.1", "0.1", null },
            { "Text", "text", "007", "'007'", null },
            { "Text", "", "5", "'5'", null },
            { "Text", "string", "abc", "'abc'", null },
            { "Text", "string", "5", "5", null },
            { "Text", "string", "007", null, "SQLite makes a number of it in a column of the type string, and the number would be written in another way" },
            { "Text", "real", "5", "5.0", null },
            { "Text", "int", "1.50", null, "the text isn't written exactly as a number is, and the target's column has the type int" },
            { "Text", "int", " 5", null, "the text isn't written exactly as a number is, and the target's column has the type int" },
            { "Text", "real", "Infinity", null, "the text isn't written exactly as a number is, and the target's column has the type real" },
            { "Text", "boolean", "yes", null, "the target's column of the type boolean takes true or false, 1 or 0" },
            { "Json", "json", "{\"a\":1}", "'{\"a\":1}'", null },
            { "Json", "json", "1.50", null, "SQLite makes a number of it in a column of the type json, and the number would be written in another way" },
            { "Date", "date", "2024-01-31", "'2024-01-31'", null },
            { "Binary", "blob", "00FF", "x'00FF'", null },
            { "Binary", "", "", "x''", null },
            { "Int64", "int", null, null, null },
        };

        [Theory]
        [MemberData(nameof(Values))]
        public void A_value(string type, string declared, string? text, string? literal, string? problem)
        {
            var shared = type switch
            {
                "Int64" => SharedType.Int64, "Boolean" => SharedType.Boolean, "Decimal" => SharedType.Decimal(), "Float32" => SharedType.Float32, "Float64" => SharedType.Float64,
                "Json" => SharedType.Json, "Date" => SharedType.Date, "Binary" => SharedType.Binary(), _ => SharedType.Text()
            };
            var column = Into(shared, declared);
            var (value, why) = column.Read(text);
            Assert.Equal((literal, problem), (value?.Literal.Replace("\\\"", "\""), why));
            // What stops the copy was said beforehand.
            Assert.True(problem is null || SqliteTransferSql.StopsIf(column) is not null);
            Assert.True(SqliteTransferSql.Fits(column));
        }

        [Theory]
        [InlineData("Float64", "5", "5.0", true)]
        [InlineData("Float64", "5.5", null, true)]
        [InlineData("Float64", "9.3E+18", null, true)]
        [InlineData("Float64", "Infinity", null, true)]
        [InlineData("Decimal", "5.0", "5", true)]
        [InlineData("Decimal", "5.5", null, true)]
        [InlineData("Text", "5.5", null, true)]
        [InlineData("Text", "5", "5", true)]
        [InlineData("Int64", "5", "5", false)]
        [InlineData("Boolean", "true", "1", false)]
        public void Into_a_whole_number_of_a_STRICT_table(string type, string text, string? literal, bool canStop)
        {
            var column = Into(type switch { "Int64" => SharedType.Int64, "Boolean" => SharedType.Boolean, "Float64" => SharedType.Float64, "Decimal" => SharedType.Decimal(), _ => SharedType.Text() }, "INT", isStrict: true);
            var (value, problem) = column.Read(text);
            Assert.Equal((literal, literal is null), (value?.Literal, problem?.StartsWith("it isn't a whole number of 64 bits", StringComparison.Ordinal) == true));
            Assert.Equal(canStop, SqliteTransferSql.StopsIf(column)?.Contains("because the target is a STRICT table") == true);
        }

        [Theory]
        [InlineData("Binary", "text")]
        [InlineData("Binary", "int")]
        [InlineData("Date", "int")]
        [InlineData("Int64", "date")]
        [InlineData("Int64", "blob")]
        [InlineData("Date", "uuid")]
        public void Pairs_that_never_fit(string type, string declared)
        {
            var shared = type switch { "Binary" => SharedType.Binary(), "Date" => SharedType.Date, _ => SharedType.Int64 };
            var target = new SqliteEditTable("t", [new SqliteEditColumn("c", declared, SqliteEditValue.AffinityOf(declared, false))]);
            Assert.Equal($"Column c: Its values can't go into the target's column, which is {declared}.", SqliteTransferSql.Append(Table(Shared("c", shared)), target, false, null).Review.Blocker);
        }

        [Fact]
        public void An_existing_table()
        {
            var target = new SqliteEditTable("t",
            [
                new SqliteEditColumn("ID", "INTEGER", SqliteAffinity.Integer) { KeyPosition = 1, IsRowNumber = true }, new SqliteEditColumn("g", "int", SqliteAffinity.Integer) { IsGenerated = true },
                new SqliteEditColumn("must", "text", SqliteAffinity.Text) { IsNullable = false }
            ]);
            var review = SqliteTransferSql.Append(Table(Shared("id", SharedType.Int32), Shared("g", SharedType.Int32), Shared("more", SharedType.Int32)), target, true, null).Review;
            Assert.Equal(["more"], review.SkippedColumns);
            Assert.Equal(("ID", "INTEGER", "a value is NULL"), (review.Columns[0].TargetName, review.Columns[0].TargetType, review.Columns[0].StopsIf));
            Assert.Equal("Loss: Not copied: SQLite computes the target's column itself.", Said(review.Columns[1]));
            Assert.Equal("Column must of the target takes no NULL and has no default, and no column of the source goes into it.", review.Blocker);
            Assert.Contains(review.Remarks, remark => remark.Text.StartsWith("The target has triggers.", StringComparison.Ordinal));
            Assert.Null(review.CreateTable);
        }
    }
}

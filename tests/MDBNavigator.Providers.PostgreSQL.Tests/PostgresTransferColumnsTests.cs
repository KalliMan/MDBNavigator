using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // What a PostgreSQL column is in shared types. The catalog query itself is tested against a server (PostgresTransferReaderTests
    // in the API tests).
    public class PostgresTransferColumnsTests
    {
        private static PostgresTransferColumnRow Row(long typeId, int modifier = -1, string kind = "b") => new()
        {
            Name = "c", DataType = "its type", BaseDataType = "its type", TypeId = typeId, TypeModifier = modifier, TypeKind = kind, CanRead = true
        };

        // Modifiers as pg_attribute has them.
        [Theory]
        [InlineData(16, -1, "Boolean")]
        [InlineData(21, -1, "Int16")]
        [InlineData(23, -1, "Int32")]
        [InlineData(20, -1, "Int64")]
        [InlineData(700, -1, "Float32")]
        [InlineData(701, -1, "Float64")]
        [InlineData(1700, -1, "Decimal")]
        [InlineData(1700, 655366, "Decimal(10,2)")]
        [InlineData(1700, 524295, "Decimal(8,3)")]
        // numeric(5,-2), numeric(3,5) and numeric(1000,1000)
        [InlineData(1700, 329730, "Decimal(7,0)")]
        [InlineData(1700, 196617, "Decimal(5,5)")]
        [InlineData(1700, 65537004, "Decimal(1000,1000)")]
        [InlineData(25, -1, "Text")]
        [InlineData(1043, -1, "Text")]
        [InlineData(1043, 9, "Text(5)")]
        [InlineData(1042, -1, "Text")]
        [InlineData(1042, 7, "Text(3)")]
        [InlineData(19, -1, "Text(63)")]
        [InlineData(17, -1, "Binary")]
        [InlineData(1082, -1, "Date")]
        [InlineData(1083, -1, "Time(6)")]
        [InlineData(1083, 0, "Time(0)")]
        [InlineData(1114, -1, "DateTime(6)")]
        [InlineData(1114, 3, "DateTime(3)")]
        [InlineData(1184, -1, "Instant(6)")]
        [InlineData(1184, 2, "Instant(2)")]
        [InlineData(2950, -1, "Uuid")]
        [InlineData(114, -1, "Json")]
        [InlineData(3802, -1, "Json")]
        public void A_type_with_a_shared_one(long typeId, int modifier, string expected)
        {
            var column = PostgresTransferColumns.Column(Row(typeId, modifier));

            Assert.Equal(expected, column.Type.ToString());
            Assert.False(column.IsAsText);
        }

        // interval, timetz, money, bit(5), oid, "char", xml, inet, int4range, integer[], a composite type, an extension's type.
        [Theory]
        [InlineData(1186, -1, "b")]
        [InlineData(1266, -1, "b")]
        [InlineData(790, -1, "b")]
        [InlineData(1560, 5, "b")]
        [InlineData(26, -1, "b")]
        [InlineData(18, -1, "b")]
        [InlineData(142, -1, "b")]
        [InlineData(869, -1, "b")]
        [InlineData(3904, -1, "r")]
        [InlineData(1007, -1, "b")]
        [InlineData(16405, -1, "c")]
        [InlineData(16409, -1, "b")]
        public void Every_other_type_goes_as_text(long typeId, int modifier, string kind)
        {
            var column = PostgresTransferColumns.Column(Row(typeId, modifier, kind));

            Assert.Equal(SharedType.Text(), column.Type);
            Assert.True(column.IsAsText);
            Assert.Null(column.StopsIf);
            // "Copied as text." is the review's to say.
            Assert.Empty(column.Remarks);
        }

        [Fact]
        public void An_enum_is_a_text_as_long_as_a_label_can_be()
        {
            var column = PostgresTransferColumns.Column(Row(16398, kind: "e"));

            Assert.Equal(SharedType.Text(63), column.Type);
            Assert.True(column.IsAsText);
        }

        [Theory]
        [InlineData(1700, -1, "a number is NaN or Infinity")]
        [InlineData(1700, 655366, "a number is NaN")]
        [InlineData(1082, -1, "a date is infinity or not in the years 0001 to 9999")]
        [InlineData(1114, -1, "a date is infinity or not in the years 0001 to 9999")]
        [InlineData(1184, -1, "a date is infinity or not in the years 0001 to 9999")]
        [InlineData(1083, -1, "a time is 24:00:00")]
        [InlineData(23, -1, null)]
        [InlineData(701, -1, null)]
        [InlineData(25, -1, null)]
        [InlineData(114, -1, null)]
        public void A_type_with_values_that_stop_the_copy_says_so(long typeId, int modifier, string? expected)
            => Assert.Equal(expected, PostgresTransferColumns.Column(Row(typeId, modifier)).StopsIf);

        [Fact]
        public void Name_NULL_and_key_are_the_columns()
        {
            var row = Row(23);
            row.Name = "Order Id";
            row.DataType = "integer";
            row.NotNull = true;
            row.KeyPosition = 2;

            var column = PostgresTransferColumns.Column(row);

            Assert.Equal(("Order Id", "integer", false, 2), (column.Name, column.SourceType, column.IsNullable, column.KeyPosition));
            Assert.True(PostgresTransferColumns.Column(Row(23)).IsNullable);
        }

        [Theory]
        [InlineData(7)]
        [InlineData(-1)]
        public void A_char_says_that_its_blanks_are_left_out(int modifier)
            => Assert.Equal([new TransferRemark(TransferRemarkWeight.Fact, "The blanks that fill up a char are left out.")],
                PostgresTransferColumns.Column(Row(1042, modifier)).Remarks);

        [Fact]
        public void A_domain_is_named_with_its_base_type_and_loses_its_checks()
        {
            var row = Row(1043, 24);
            (row.IsDomain, row.DataType, row.BaseDataType, row.HasDomainChecks) = (true, "email", "character varying(20)", true);

            var column = PostgresTransferColumns.Column(row);

            Assert.Equal(SharedType.Text(20), column.Type);
            Assert.Equal("email (character varying(20))", column.SourceType);
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "The checks of its domain aren't copied.")], column.Remarks);

            row.HasDomainChecks = false;
            Assert.Empty(PostgresTransferColumns.Column(row).Remarks);
        }

        [Theory]
        [InlineData("nextval('t_id_seq'::regclass)", true)]
        [InlineData("nextval('public.\"It''s\"'::regclass)", true)]
        [InlineData("(nextval('t_id_seq'::regclass) * 2)", false)]
        [InlineData("nextval('a'::regclass) + nextval('b'::regclass)", false)]
        [InlineData("nextval('t_id_seq'::regclass)\n", false)]
        [InlineData("5", false)]
        [InlineData(null, false)]
        public void A_default_that_is_the_next_number_of_a_sequence_numbers_the_column(string? expression, bool expected)
        {
            var row = Row(23);
            row.DefaultExpression = expression;

            Assert.Equal(expected, PostgresTransferColumns.Column(row).IsNumbered);
        }

        [Fact]
        public void An_identity_numbers_the_column()
        {
            var row = Row(20);
            row.IsIdentity = true;

            Assert.True(PostgresTransferColumns.Column(row).IsNumbered);
        }

        // SharedColumn.IsNumbered is for whole numbers only.
        [Theory]
        [InlineData(25)]
        [InlineData(1700)]
        public void Only_whole_numbers_are_numbered(long typeId)
        {
            var row = Row(typeId);
            row.DefaultExpression = "nextval('s'::regclass)";
            row.Increment = 5;

            var column = PostgresTransferColumns.Column(row);

            Assert.False(column.IsNumbered);
            Assert.Empty(column.Remarks);
        }

        [Theory]
        [InlineData(1L, null)]
        [InlineData(null, null)]
        [InlineData(10L, "The source numbers this column in steps of 10, which isn't copied.")]
        [InlineData(-1L, "The source numbers this column in steps of -1, which isn't copied.")]
        public void Another_step_than_1_is_a_loss(long? increment, string? expected)
        {
            var row = Row(23);
            (row.IsIdentity, row.Increment) = (true, increment);

            Assert.Equal(expected is null ? [] : [new TransferRemark(TransferRemarkWeight.Loss, expected)], PostgresTransferColumns.Column(row).Remarks);
        }

        [Fact]
        public void A_column_that_may_not_be_read_is_left_out()
        {
            var row = Row(25);
            row.KeyPosition = 1;

            Assert.Equal(new LeftOutColumn("c", "its type", "you aren't allowed to read it", true), PostgresTransferColumns.LeftOut(row));
        }
    }
}

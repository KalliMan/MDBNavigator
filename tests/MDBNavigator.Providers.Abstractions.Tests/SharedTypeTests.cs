using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Abstractions.Tests
{
    public class SharedTypeTests
    {
        [Fact]
        public void Equal_types_are_equal()
        {
            Assert.Equal(SharedType.Decimal(10, 2), SharedType.Decimal(10, 2));
            Assert.NotEqual(SharedType.Decimal(10, 2), SharedType.Decimal(10, 3));
            Assert.NotEqual(SharedType.Decimal(10, 2), SharedType.Decimal());
            Assert.Equal(SharedType.Text(), SharedType.Text(null));
            Assert.NotEqual(SharedType.Text(), SharedType.Text(5));
        }

        [Fact]
        public void A_type_writes_its_limits()
        {
            Assert.Equal("Decimal(10,2)", SharedType.Decimal(10, 2).ToString());
            Assert.Equal("Decimal", SharedType.Decimal().ToString());
            Assert.Equal("Text(20)", SharedType.Text(20).ToString());
            Assert.Equal("Text", SharedType.Text().ToString());
            Assert.Equal("Binary(0)", SharedType.Binary(0).ToString());
            Assert.Equal("Time(6)", SharedType.Time(6).ToString());
            Assert.Equal("Uuid", SharedType.Uuid.ToString());
        }

        [Fact]
        public void Limits_out_of_range_are_refused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SharedType.Decimal(0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => SharedType.Decimal(5, 6));
            Assert.Throws<ArgumentOutOfRangeException>(() => SharedType.Decimal(5, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SharedType.Text(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SharedType.Binary(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SharedType.Time(8));
            Assert.Throws<ArgumentOutOfRangeException>(() => SharedType.DateTime(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => SharedType.Instant(8));
        }

        [Fact]
        public void Limits_at_the_edge_are_taken()
        {
            Assert.Equal(1, SharedType.Decimal(1, 0).Precision);
            Assert.Equal(5, SharedType.Decimal(5, 5).Scale);
            Assert.Equal(1000, SharedType.Decimal(1000, 1000).Scale);
            Assert.Equal(0, SharedType.Text(0).MaxLength);
            Assert.Equal(0, SharedType.Time(0).FractionDigits);
            Assert.Equal(7, SharedType.Instant(7).FractionDigits);
        }
    }
}

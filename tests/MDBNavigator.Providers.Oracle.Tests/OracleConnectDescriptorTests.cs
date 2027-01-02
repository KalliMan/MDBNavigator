using MDBNavigator.Providers.Abstractions;
using System.Net;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleConnectDescriptorTests
    {
        [Fact]
        public void The_whole_descriptor_is_written_by_the_app()
        {
            Assert.Equal(
                "(DESCRIPTION=(CONNECT_TIMEOUT=15)(TRANSPORT_CONNECT_TIMEOUT=10)(RETRY_COUNT=0)"
                + "(ADDRESS_LIST=(LOAD_BALANCE=OFF)(FAILOVER=ON)(ADDRESS=(PROTOCOL=TCP)(HOST=192.0.2.7)(PORT=1522)))(CONNECT_DATA=(SERVICE_NAME=FREEPDB1)))",
                OracleConnectDescriptor.For([IPAddress.Parse("192.0.2.7")], 1522, " FREEPDB1 ", useTls: false));
        }

        [Fact]
        public void The_addresses_are_tried_in_their_order_and_IPv6_stands_without_brackets()
        {
            var descriptor = OracleConnectDescriptor.For([IPAddress.Parse("192.0.2.7"), IPAddress.Parse("2001:db8::7")], 0, "sales.example.test", useTls: false);

            Assert.Contains("(ADDRESS=(PROTOCOL=TCP)(HOST=192.0.2.7)(PORT=1521))(ADDRESS=(PROTOCOL=TCP)(HOST=2001:db8::7)(PORT=1521))", descriptor);
        }

        // The certificate's owner is a property of the connection, never part of this text.
        [Fact]
        public void TLS_checks_the_name_and_names_no_owner_here()
        {
            var descriptor = OracleConnectDescriptor.For([IPAddress.Loopback], 2484, "XEPDB1", useTls: true);

            Assert.Contains("(PROTOCOL=TCPS)", descriptor);
            Assert.EndsWith("(SECURITY=(SSL_SERVER_DN_MATCH=YES)))", descriptor);
            Assert.DoesNotContain("SSL_SERVER_CERT_DN", descriptor);
        }

        [Theory]
        [InlineData("x)(ADDRESS=(PROTOCOL=TCP)(HOST=192.0.2.9)(PORT=1))")]
        [InlineData("FREEPDB1)")]
        [InlineData("a b")]
        [InlineData("a=b")]
        [InlineData("a/b")]
        [InlineData("Größe")]
        [InlineData("")]
        [InlineData(null)]
        public void Anything_but_a_service_name_is_refused(string? serviceName)
            => Assert.Throws<ArgumentException>(() => OracleConnectDescriptor.For([IPAddress.Loopback], 1521, serviceName, useTls: false));
    }
}

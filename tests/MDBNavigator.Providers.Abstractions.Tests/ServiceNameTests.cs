namespace MDBNavigator.Providers.Abstractions.Tests
{
    public class ServiceNameTests
    {
        [Theory]
        [InlineData("FREEPDB1")]
        [InlineData(" sales.example.test ")]
        [InlineData("a_b-c$d#e")]
        public void A_service_name_fits(string name) => Assert.Null(ServiceName.ProblemFor(ServerType.Oracle, name));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Oracle_needs_one(string? name) => Assert.Equal(ServiceName.Required, ServiceName.ProblemFor(ServerType.Oracle, name));

        [Theory]
        [InlineData("x)(ADDRESS=")]
        [InlineData("a b")]
        [InlineData("a=b")]
        [InlineData("a/b")]
        [InlineData("a\nb")]
        [InlineData("Größe")]
        public void Other_characters_are_refused(string name) => Assert.Equal(ServiceName.Invalid, ServiceName.ProblemFor(ServerType.Oracle, name));

        [Theory]
        [InlineData(ServerType.PostgreSQL)]
        [InlineData(ServerType.MSSQLServer)]
        [InlineData(ServerType.MySQL)]
        [InlineData(ServerType.SQLite)]
        [InlineData(ServerType.MongoDB)]
        public void Other_server_types_have_no_service(ServerType serverType)
        {
            Assert.False(ServerTypes.DatabaseIsService(serverType));
            Assert.Null(ServiceName.ProblemFor(serverType, "My Database (old)"));
            Assert.Null(ServiceName.ProblemFor(serverType, null));
        }

        [Fact]
        public void Oracle_is_known_by_its_name()
        {
            Assert.True(ServerTypes.TryParse("Oracle", out var serverType));
            Assert.Equal(ServerType.Oracle, serverType);
            Assert.Equal("Oracle", ServerTypes.NameOf(serverType));
            Assert.True(ServerTypes.DatabaseIsService(serverType));
            Assert.True(ServerTypes.UsesNetwork(serverType));
            Assert.False(ServerTypes.SignInIsOptional(serverType));
        }
    }
}

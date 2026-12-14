using MDBNavigator.Workbench.Domain;

namespace MDBNavigator.Domain.Tests
{
    public class SavedQueryTests
    {
        private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime T1 = T0.AddHours(1);

        [Fact]
        public void Create_trims_the_name_and_keeps_the_text_as_sent()
        {
            var query = SavedQuery.Create("local", "  Top customers ", "\n  SELECT 1;\n\n", T0);

            Assert.Equal("Top customers", query.Name);
            Assert.Equal("TOP CUSTOMERS", query.NormalizedName);
            Assert.Equal("\n  SELECT 1;\n\n", query.Text);
            Assert.Equal(T0, query.CreatedAtUtc);
            Assert.Equal(T0, query.UpdatedAtUtc);
            Assert.Equal("local", query.OwnerId);
            Assert.NotEqual(Guid.Empty, query.Id);
        }

        [Theory]
        [InlineData("blank name")]
        [InlineData("long name")]
        [InlineData("blank text")]
        [InlineData("long text")]
        public void Create_refuses_what_the_validator_refuses(string kind)
        {
            var (name, text) = Invalid(kind);

            Assert.ThrowsAny<ArgumentException>(() => SavedQuery.Create("local", name, text, T0));
        }

        [Fact]
        public void Update_changes_name_text_and_time_only()
        {
            var query = SavedQuery.Create("owner-1", "First", "SELECT 1", T0);
            var id = query.Id;

            query.Update(" Second ", "SELECT 2", T1);

            Assert.Equal(id, query.Id);
            Assert.Equal("owner-1", query.OwnerId);
            Assert.Equal(T0, query.CreatedAtUtc);
            Assert.Equal("Second", query.Name);
            Assert.Equal("SECOND", query.NormalizedName);
            Assert.Equal("SELECT 2", query.Text);
            Assert.Equal(T1, query.UpdatedAtUtc);
        }

        [Fact]
        public void A_refused_update_changes_nothing()
        {
            var query = SavedQuery.Create("local", "First", "SELECT 1", T0);

            Assert.ThrowsAny<ArgumentException>(() => query.Update("Second", new string('x', SavedQueryLimits.TextMaxLength + 1), T1));

            Assert.Equal("First", query.Name);
            Assert.Equal("FIRST", query.NormalizedName);
            Assert.Equal("SELECT 1", query.Text);
            Assert.Equal(T0, query.UpdatedAtUtc);
        }

        [Fact]
        public void Text_at_the_limit_is_accepted()
        {
            var text = new string('x', SavedQueryLimits.TextMaxLength);

            var query = SavedQuery.Create("local", "Big", text, T0);

            Assert.Equal(text, query.Text);
        }

        private static (string Name, string Text) Invalid(string kind) => kind switch
        {
            "blank name" => ("  ", "SELECT 1"),
            "long name" => (new string('a', SavedQueryLimits.NameMaxLength + 1), "SELECT 1"),
            "blank text" => ("Name", " \n "),
            "long text" => ("Name", new string('x', SavedQueryLimits.TextMaxLength + 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
    }
}

using MDBNavigator.Workbench.Application.SavedQueries;
using MDBNavigator.Workbench.Domain;
using Microsoft.EntityFrameworkCore;

namespace MDBNavigator.Workbench.Infrastructure.Persistence
{
    // Saved queries, in the app's SQLite file next to the accounts' and connections' tables, with a migrations history
    // of its own.
    public class WorkbenchDbContext : DbContext
    {
        public const string MigrationsHistoryTable = "__ef_migrations_history_workbench";

        public WorkbenchDbContext(DbContextOptions<WorkbenchDbContext> options) : base(options) { }

        public DbSet<SavedQuery> SavedQueries => Set<SavedQuery>();

        // The same options at runtime and for the EF Core tools, so migrations match what the app uses.
        public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString)
            => options.UseSqlite(connectionString, sqlite => sqlite.MigrationsHistoryTable(MigrationsHistoryTable))
                .UseSnakeCaseNamingConvention();

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            builder.Entity<SavedQuery>(query =>
            {
                query.ToTable("saved_queries");
                query.HasKey(q => q.Id);
                // GUID text for accounts, or "local".
                query.Property(q => q.OwnerId).IsRequired().HasMaxLength(64);
                query.Property(q => q.Name).IsRequired().HasMaxLength(SavedQueryLimits.NameMaxLength);
                query.Property(q => q.NormalizedName).IsRequired().HasMaxLength(SavedQueryLimits.NameMaxLength);
                query.Property(q => q.Text).IsRequired();
                // Unique names per owner, ignoring case. No foreign key to users (another module's table, and the local
                // user has no row there); WorkbenchUserData removes an account's rows.
                query.HasIndex(q => new { q.OwnerId, q.NormalizedName }).IsUnique();
            });
        }
    }
}

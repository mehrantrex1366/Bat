using Bat.Dapper;
using Bat.EntityFrameworkCore.Tools;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Bat.Regression.Tests;

public class SqlServerBulkTests
{
    private static readonly string _connectionString = Environment.GetEnvironmentVariable("BAT_TEST_SQLSERVER");

    public static bool SqlServerConfigured => !string.IsNullOrWhiteSpace(_connectionString);

    [Fact(Skip = "Set BAT_TEST_SQLSERVER to run the SQL Server integration test.", SkipUnless = nameof(SqlServerConfigured))]
    public async Task BulkRepository_WritesAndReadsRowsOnSqlServer()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = new SqlConnectionStringBuilder(_connectionString)
        {
            InitialCatalog = $"BatBulkTests_{Guid.NewGuid():N}"
        };
        var options = new DbContextOptionsBuilder<BulkTestContext>()
            .UseSqlServer(connectionString.ConnectionString)
            .Options;

        await using var context = new BulkTestContext(options);
        try
        {
            await context.Database.EnsureCreatedAsync(ct);
            var repo = new EFBulkGenericRepo<BulkRow>(context);
            var first = new BulkRow { Id = 1, Name = "inserted" };
            await repo.BulkInsertAsync([first], cancellationToken: ct);
            Assert.Equal("inserted", (await context.Rows.AsNoTracking().SingleAsync(ct)).Name);

            first.Name = "updated";
            await repo.BulkUpdateAsync([first], cancellationToken: ct);
            Assert.Equal("updated", (await context.Rows.AsNoTracking().SingleAsync(ct)).Name);

            first.Name = "upserted existing";
            var second = new BulkRow { Id = 2, Name = "upserted new" };
            await repo.BulkInsertOrUpdateAsync([first, second], cancellationToken: ct);

            await using var queryConnection = new SqlConnection(connectionString.ConnectionString);
            var name = await queryConnection.ExecuteQuerySingleAsync<string>("SELECT Name FROM [Rows] WHERE Id = @Id", new { second.Id });
            Assert.Equal("upserted new", name);

            var existing = new BulkRow { Id = first.Id };
            var inserted = new BulkRow { Id = second.Id };
            await repo.BulkReadAsync([existing, inserted], cancellationToken: ct);
            Assert.Equal("upserted existing", existing.Name);
            Assert.Equal("upserted new", inserted.Name);

            await repo.BulkDeleteAsync([existing, inserted], cancellationToken: ct);
            Assert.False(await context.Rows.AnyAsync(ct));
        }
        finally
        {
            await context.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private sealed class BulkRow : IBaseEntity
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    private sealed class BulkTestContext(DbContextOptions<BulkTestContext> options) : DbContext(options)
    {
        public DbSet<BulkRow> Rows => Set<BulkRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<BulkRow>().Property(row => row.Id).ValueGeneratedNever();
    }
}

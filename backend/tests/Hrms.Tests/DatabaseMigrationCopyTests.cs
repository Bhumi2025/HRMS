using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Persistence.Master;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Hrms.Tests;

public sealed class DatabaseMigrationCopyTests
{
    [Fact]
    public async Task AllMigrations_ApplyCleanly_OnCopyOfLocalMasterAndTenantDatabases()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var masterCopyDb = $"HRMS_MigCopy_Master_{suffix}";
        var tenantCopyDb = $"HRMS_MigCopy_Tenant_{suffix}";
        var tempDir = Path.Combine(Path.GetTempPath(), $"hrms-mig-{suffix}");
        Directory.CreateDirectory(tempDir);

        var masterBak = Path.Combine(tempDir, "master.bak");
        var tenantBak = Path.Combine(tempDir, "tenant.bak");

        const string serverConn = "Server=(localdb)\\mssqllocaldb;Integrated Security=True;TrustServerCertificate=True;";

        try
        {
            await using (var conn = new SqlConnection(serverConn))
            {
                await conn.OpenAsync();
                await ExecAsync(conn, $"BACKUP DATABASE [HRMSNewMaster] TO DISK = N'{masterBak}' WITH INIT;");
                await ExecAsync(conn, $"BACKUP DATABASE [HRMSNewDefault] TO DISK = N'{tenantBak}' WITH INIT;");

                await RestoreCopyAsync(conn, masterBak, masterCopyDb, tempDir);
                await RestoreCopyAsync(conn, tenantBak, tenantCopyDb, tempDir);
            }

            var masterOpts = new DbContextOptionsBuilder<HrmsMasterDbContext>()
                .UseSqlServer($"Server=(localdb)\\mssqllocaldb;Database={masterCopyDb};Integrated Security=True;TrustServerCertificate=True;")
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
                .Options;
            await using (var masterCtx = new HrmsMasterDbContext(masterOpts))
            {
                await masterCtx.Database.MigrateAsync();
                var appliedMaster = (await masterCtx.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains("20261019112126_InitialMaster", appliedMaster);
            }

            var tenantOpts = new DbContextOptionsBuilder<HrmsDbContext>()
                .UseSqlServer($"Server=(localdb)\\mssqllocaldb;Database={tenantCopyDb};Integrated Security=True;TrustServerCertificate=True;")
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
                .Options;
            await using (var tenantCtx = new HrmsDbContext(tenantOpts))
            {
                await tenantCtx.Database.MigrateAsync();
                var appliedTenant = (await tenantCtx.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains("20261017063407_InitialCreate", appliedTenant);
                Assert.Contains("20261017065227_AddOperationsModules", appliedTenant);
                Assert.Contains("20261019044109_test", appliedTenant);
                Assert.Contains("20261019044255_test1", appliedTenant);
                Assert.Contains("20261019085803_PortedEntitiesAndPunches", appliedTenant);
            }
        }
        finally
        {
            try
            {
                await using var conn = new SqlConnection(serverConn);
                await conn.OpenAsync();
                await ExecAsync(conn, $"IF DB_ID(N'{masterCopyDb}') IS NOT NULL BEGIN ALTER DATABASE [{masterCopyDb}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{masterCopyDb}]; END");
                await ExecAsync(conn, $"IF DB_ID(N'{tenantCopyDb}') IS NOT NULL BEGIN ALTER DATABASE [{tenantCopyDb}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{tenantCopyDb}]; END");
            }
            catch { }
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static async Task ExecAsync(SqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 120;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task RestoreCopyAsync(SqlConnection conn, string bakPath, string targetDb, string dataDir)
    {
        var files = new List<(string LogicalName, string Type)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"RESTORE FILELISTONLY FROM DISK = N'{bakPath}';";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                files.Add((reader.GetString(0), reader.GetString(2)));
            }
        }

        var moves = files.Select((f, idx) =>
        {
            var ext = f.Type.Equals("L", StringComparison.OrdinalIgnoreCase) ? "ldf" : (idx == 0 ? "mdf" : "ndf");
            var dest = Path.Combine(dataDir, $"{targetDb}_{idx}.{ext}");
            return $"MOVE N'{f.LogicalName}' TO N'{dest}'";
        });

        await ExecAsync(conn, $"RESTORE DATABASE [{targetDb}] FROM DISK = N'{bakPath}' WITH {string.Join(", ", moves)}, REPLACE;");
    }
}

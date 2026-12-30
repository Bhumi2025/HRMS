using Hrms.Api.Startup;
using Hrms.Domain.Entities;
using Hrms.Infrastructure.Persistence;
using Hrms.Infrastructure.Persistence.Master;
using Hrms.Infrastructure.Persistence.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Hrms.Tests;

public sealed class DatabaseMigrationCopyTests
{
    [Fact]
    public async Task AllMigrationsAndBootstrapSchema_ApplyIdempotently_OnCopiesOfMasterAndEveryLocalTenantDb()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var masterCopyDb = $"HRMS_MigCopy_Master_{suffix}";
        var tenantCopyDbs = new List<string>();
        var tempDir = Path.Combine(Path.GetTempPath(), $"hrms-mig-{suffix}");
        Directory.CreateDirectory(tempDir);

        var masterBak = Path.Combine(tempDir, "master.bak");
        const string serverConn = "Server=(localdb)\\mssqllocaldb;Integrated Security=True;TrustServerCertificate=True;";

        try
        {
            var localTenantDbNames = new List<string>();

            await using (var conn = new SqlConnection(serverConn))
            {
                await conn.OpenAsync();
                await ExecAsync(conn, $"BACKUP DATABASE [HRMSNewMaster] TO DISK = N'{masterBak}' WITH INIT;");
                await RestoreCopyAsync(conn, masterBak, masterCopyDb, tempDir);

                // Discover every tenant DB registered in Master that exists on this local SQL instance
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT DISTINCT c.DatabaseName
                    FROM [HRMSNewMaster].dbo.Companies c
                    INNER JOIN sys.databases d ON d.name = c.DatabaseName
                    WHERE c.DatabaseName IS NOT NULL AND LTRIM(RTRIM(c.DatabaseName)) <> ''";
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    localTenantDbNames.Add(reader.GetString(0));
                }
            }

            if (!localTenantDbNames.Contains("HRMSNewDefault", StringComparer.OrdinalIgnoreCase))
            {
                localTenantDbNames.Add("HRMSNewDefault");
            }

            // 1. Migrate Master copy twice (idempotent)
            var masterOpts = new DbContextOptionsBuilder<HrmsMasterDbContext>()
                .UseSqlServer($"Server=(localdb)\\mssqllocaldb;Database={masterCopyDb};Integrated Security=True;TrustServerCertificate=True;")
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
                .Options;
            await using (var masterCtx = new HrmsMasterDbContext(masterOpts))
            {
                await masterCtx.Database.MigrateAsync();
                await masterCtx.Database.MigrateAsync();
                var appliedMaster = (await masterCtx.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains("20261019112126_InitialMaster", appliedMaster);
            }

            // 2. For every local tenant DB: backup, restore to copy, run MigrateAsync + EnsureSchemaSql TWICE
            for (var i = 0; i < localTenantDbNames.Count; i++)
            {
                var sourceDb = localTenantDbNames[i];
                var copyDb = $"HRMS_MigCopy_T{i}_{suffix}";
                tenantCopyDbs.Add(copyDb);
                var bakPath = Path.Combine(tempDir, $"tenant_{i}.bak");

                await using (var conn = new SqlConnection(serverConn))
                {
                    await conn.OpenAsync();
                    await ExecAsync(conn, $"BACKUP DATABASE [{sourceDb}] TO DISK = N'{bakPath}' WITH INIT;");
                    await RestoreCopyAsync(conn, bakPath, copyDb, tempDir);
                }

                var tenantConnStr = $"Server=(localdb)\\mssqllocaldb;Database={copyDb};Integrated Security=True;TrustServerCertificate=True;";
                var tenantOpts = new DbContextOptionsBuilder<HrmsDbContext>()
                    .UseSqlServer(tenantConnStr)
                    .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
                    .Options;

                await using var tenantCtx = new HrmsDbContext(tenantOpts);

                var addressesBefore = await SavedAddressesAsync(tenantConnStr);

                // First run (exactly as DatabaseBootstrap startup does)
                await tenantCtx.Database.MigrateAsync();
                await tenantCtx.Database.ExecuteSqlRawAsync(DatabaseBootstrap.EnsureSchemaSql);

                // Second run (must be 100% idempotent, zero errors)
                await tenantCtx.Database.MigrateAsync();
                await tenantCtx.Database.ExecuteSqlRawAsync(DatabaseBootstrap.EnsureSchemaSql);

                var appliedTenant = (await tenantCtx.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains("20261017063407_InitialCreate", appliedTenant);
                Assert.Contains("20261017065227_AddOperationsModules", appliedTenant);
                Assert.Contains("20261019044109_test", appliedTenant);
                Assert.Contains("20261019044255_test1", appliedTenant);
                Assert.Contains("20261019085803_PortedEntitiesAndPunches", appliedTenant);

                // Saved addresses must come through the upgrade unchanged
                Assert.Equal(addressesBefore, await SavedAddressesAsync(tenantConnStr));

                // Verify all new columns exist in INFORMATION_SCHEMA.COLUMNS
                await using (var conn = new SqlConnection(tenantConnStr))
                {
                    await conn.OpenAsync();
                    var expectedColumns = new (string Table, string Column)[]
                    {
                        ("Holidays", "DepartmentId"),
                        ("Holidays", "BranchId"),
                        ("Holidays", "Location"),
                        ("Shifts", "MonthlyWeekOffDay"),
                        ("Shifts", "MonthlyWeekOffWeeks"),
                        ("Shifts", "DefaultPayrollGroupId"),
                        ("Employees", "ProbationDays"),
                        ("Employees", "ProbationEndDate"),
                        ("Employees", "ProbationNotifiedAtUtc"),
                        ("Employees", "MobilePunchAllowed"),
                        ("Employees", "MobilePunchAuditLog"),
                        ("Employees", "ReportsToRole"),
                        ("PayrollGroups", "DeductionType"),
                        ("PayrollGroups", "DeductionAmount"),
                        ("PayrollGroups", "PercentageBase"),
                        ("PayrollGroups", "EffectiveFrom"),
                        ("PayrollRuns", "FinalizedAtUtc"),
                        ("PayrollRuns", "ReopenAuditLog"),
                        ("OffboardingRecords", "ExitStatus"),
                        ("PayrollGroups", "DefaultBasicSalary"),
                        ("Payslips", "UnpaidDays"),
                        ("CompanySettings", "OfficeLatitude"),
                        ("Shifts", "WeekOffRules"),
                        ("LeaveTypes", "CreditFrequency"),
                        ("LeaveTypes", "CarryForwardMaxDays"),
                        ("LeaveTypes", "CarryForwardFromYear"),
                        ("LeaveTypes", "MaxBalance"),
                        ("LeaveRequests", "HalfDaySession"),
                        ("LeaveRequests", "ChangeLog"),
                        ("AttendanceBulkActions", "Reason"),
                        ("Employees", "CountryCode"),
                        ("Employees", "StateCode"),
                        ("CompanySettings", "State"),
                        ("CompanySettings", "CountryCode"),
                        ("CompanySettings", "StateCode"),
                        ("Branches", "City"),
                        ("Branches", "State"),
                        ("Branches", "StateCode"),
                        ("Branches", "Country"),
                        ("Branches", "CountryCode"),
                    };

                    foreach (var (table, col) in expectedColumns)
                    {
                        await using var checkCmd = conn.CreateCommand();
                        checkCmd.CommandText = "SELECT COUNT(1) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = @t AND COLUMN_NAME = @c";
                        checkCmd.Parameters.AddWithValue("@t", table);
                        checkCmd.Parameters.AddWithValue("@c", col);
                        var count = (int)(await checkCmd.ExecuteScalarAsync())!;
                        Assert.True(count == 1, $"Expected column {table}.{col} to exist in {copyDb}");
                    }
                }

                // Verify existing employees keep MobilePunchAllowed = true, and a new employee defaults to false
                var existingEmps = await tenantCtx.Employees.AsNoTracking().ToListAsync();
                foreach (var existing in existingEmps)
                {
                    Assert.True(existing.MobilePunchAllowed, $"Existing employee {existing.EmployeeCode} should keep MobilePunchAllowed = true after upgrade.");
                }

                var dept = await tenantCtx.Departments.FirstOrDefaultAsync();
                if (dept is null)
                {
                    dept = new Department { Name = "MigTestDept", Code = "MTD", IsActive = true };
                    tenantCtx.Departments.Add(dept);
                    await tenantCtx.SaveChangesAsync();
                }

                var newEmp = new Employee
                {
                    FirstName = "Mig",
                    LastName = "Tester",
                    EmployeeCode = $"MIG-{suffix}",
                    Email = $"mig.{suffix}@test.local",
                    DepartmentId = dept.Id,
                    JobTitle = "QA",
                    JoinDate = new DateOnly(2026, 1, 1),
                };
                tenantCtx.Employees.Add(newEmp);
                await tenantCtx.SaveChangesAsync();

                var reloadedNew = await tenantCtx.Employees.AsNoTracking().FirstAsync(e => e.Id == newEmp.Id);
                Assert.False(reloadedNew.MobilePunchAllowed);
            }
        }
        finally
        {
            try
            {
                await using var conn = new SqlConnection(serverConn);
                await conn.OpenAsync();
                await ExecAsync(conn, $"IF DB_ID(N'{masterCopyDb}') IS NOT NULL BEGIN ALTER DATABASE [{masterCopyDb}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{masterCopyDb}]; END");
                foreach (var copyDb in tenantCopyDbs)
                {
                    await ExecAsync(conn, $"IF DB_ID(N'{copyDb}') IS NOT NULL BEGIN ALTER DATABASE [{copyDb}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{copyDb}]; END");
                }
            }
            catch { }
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    /// <summary>Every address saved in the database, using only the columns that existed before the country and state codes.</summary>
    private static async Task<List<string>> SavedAddressesAsync(string connectionString)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT 'E', CONVERT(nvarchar(36), Id), Address, City, State, Country FROM Employees
            UNION ALL SELECT 'C', CONVERT(nvarchar(36), Id), Address, City, NULL, Country FROM CompanySettings
            UNION ALL SELECT 'B', CONVERT(nvarchar(36), Id), Location, NULL, NULL, NULL FROM Branches
            ORDER BY 1, 2;
            """;
        var rows = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(n => reader.IsDBNull(n) ? "<null>" : reader.GetString(n))));
        }

        return rows;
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

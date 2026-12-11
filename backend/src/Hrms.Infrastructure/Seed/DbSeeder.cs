using System.Text.RegularExpressions;
using Hrms.Application.Abstractions.Security;
using Hrms.Domain.Entities;
using Hrms.Domain.Enums;
using Hrms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrms.Infrastructure.Seed;

/// <summary>
/// Idempotent demo seeder. Creates the four role logins, organisation master data
/// and enough HR records to exercise every screen.
/// </summary>
public static class DbSeeder
{
    // ── Seeded login credentials (documented in README) ──
    public const string SuperAdminEmail = "admin@hrnexus.com";
    public const string SuperAdminPassword = "Admin@12345";
    public const string CompanyAdminEmail = "companyadmin@hrnexus.com";
    public const string CompanyAdminPassword = "Admin@123";
    public const string HrManagerEmail = "hr@hrnexus.com";
    public const string HrManagerPassword = "Hr@12345";
    public const string EmployeeEmail = "sarah@hrnexus.com";
    public const string EmployeePassword = "Employee@123";

    public static async Task SeedAsync(HrmsDbContext db, IPasswordHasher hasher, bool isProduction = false, CancellationToken ct = default)
    {
        if (!await db.Roles.AnyAsync(ct))
        {
            await SeedBaseAsync(db, hasher, isProduction, ct);
        }

        if (!isProduction)
        {
            await SeedOperationsAsync(db, ct);
        }
    }

    private static async Task SeedBaseAsync(HrmsDbContext db, IPasswordHasher hasher, bool isProduction, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var now = DateTime.UtcNow;

        // ── Roles (System Seeded) ──
        var superAdminRole = new Role { Code = "SuperAdmin", Name = "Super Admin", Description = "Platform administrator with full system access", IsSystem = true };
        var companyAdminRole = new Role { Code = "CompanyAdmin", Name = "Company Admin", Description = "Manages company organization and HR operations", IsSystem = true };
        var hrManagerRole = new Role { Code = "HrManager", Name = "HR Manager", Description = "HR operations, payroll and approvals", IsSystem = true };
        var employeeRole = new Role { Code = "Employee", Name = "Employee", Description = "Self-service portal access", IsSystem = true };
        db.Roles.AddRange(superAdminRole, companyAdminRole, hrManagerRole, employeeRole);

        // ── Departments ──
        var general = new Department { Name = "General", Code = "GEN", Description = "General department" };
        var engineering = new Department { Name = "Engineering", Code = "ENG", Description = "Product engineering" };
        var finance = new Department { Name = "Finance", Code = "FIN", Description = "Finance and accounting" };
        var hr = new Department { Name = "HR", Code = "HR", Description = "People operations" };
        var sales = new Department { Name = "Sales", Code = "SAL", Description = "Revenue team" };
        var marketing = new Department { Name = "Marketing", Code = "MKT", Description = "Brand and growth" };
        var design = new Department { Name = "Design", Code = "DSN", Description = "Product design" };
        db.Departments.AddRange(general, engineering, finance, hr, sales, marketing, design);

        // ── Designations ──
        var employeeDesig = new Designation { Name = "Employee", Grade = string.Empty, DepartmentId = general.Id };
        var seniorEngineer = new Designation { Name = "Senior Engineer", Grade = string.Empty, DepartmentId = engineering.Id };
        var engineer = new Designation { Name = "Engineer", Grade = string.Empty, DepartmentId = engineering.Id };
        var financeAnalyst = new Designation { Name = "Finance Analyst", Grade = string.Empty, DepartmentId = finance.Id };
        var hrExecutive = new Designation { Name = "HR Executive", Grade = string.Empty, DepartmentId = hr.Id };
        var salesExecutive = new Designation { Name = "Sales Executive", Grade = string.Empty, DepartmentId = sales.Id };
        var marketingSpecialist = new Designation { Name = "Marketing Specialist", Grade = string.Empty, DepartmentId = marketing.Id };
        var designer = new Designation { Name = "Designer", Grade = string.Empty, DepartmentId = design.Id };
        db.Designations.AddRange(employeeDesig, seniorEngineer, engineer, financeAnalyst, hrExecutive, salesExecutive, marketingSpecialist, designer);

        // ── Branches (India) ──
        var suratHq = new Branch { Name = "Surat HQ", Location = "Surat, Gujarat, India", ManagerName = "Aarav Mehta", EmployeeCount = 350, IsActive = true };
        var ahmedabad = new Branch { Name = "Ahmedabad Center", Location = "Ahmedabad, Gujarat, India", ManagerName = "Rohan Verma", EmployeeCount = 180, IsActive = true };
        var bengaluru = new Branch { Name = "Bengaluru Innovation Hub", Location = "Bengaluru, Karnataka, India", ManagerName = "Priya Sharma", EmployeeCount = 240, IsActive = true };
        var mumbai = new Branch { Name = "Mumbai Corporate Office", Location = "Mumbai, Maharashtra, India", ManagerName = "Vikram Malhotra", EmployeeCount = 120, IsActive = true };
        var pune = new Branch { Name = "Pune Tech Park", Location = "Pune, Maharashtra, India", ManagerName = "Ananya Joshi", EmployeeCount = 95, IsActive = true };
        var hyderabad = new Branch { Name = "Hyderabad Tech Hub", Location = "Hyderabad, Telangana, India", ManagerName = "Siddharth Patel", EmployeeCount = 110, IsActive = true };
        db.Branches.AddRange(suratHq, ahmedabad, bengaluru, mumbai, pune, hyderabad);

        // ── Shifts ──
        var morning = new Shift { Name = "Morning Shift", StartTime = new TimeOnly(9, 0), EndTime = new TimeOnly(18, 0), DailyHours = 9, WorkingDays = "Mon - Fri" };
        var evening = new Shift { Name = "Evening Shift", StartTime = new TimeOnly(14, 0), EndTime = new TimeOnly(23, 0), DailyHours = 9, WorkingDays = "Mon - Fri" };
        var night = new Shift { Name = "Night Shift", StartTime = new TimeOnly(22, 0), EndTime = new TimeOnly(7, 0), DailyHours = 9, WorkingDays = "Mon - Fri" };
        db.Shifts.AddRange(morning, evening, night);

        // ── Holiday Templates (India) ──
        var indiaTemplate = new HolidayTemplate
        {
            Name = "India National & Gazetted Holidays (2026)",
            Description = "Standard national and gazetted public holidays for Indian establishments and corporate offices",
            IsDefault = true,
        };
        var corporateTemplate = new HolidayTemplate
        {
            Name = "India Corporate & Optional Holidays (2026)",
            Description = "Optional and restricted festival holidays for corporate teams in India",
            IsDefault = false,
        };
        db.HolidayTemplates.AddRange(indiaTemplate, corporateTemplate);

        // ── Holidays (India 2026) ──
        var year = today.Year;
        var indianHolidays = new List<Holiday>
        {
            new Holiday { Name = "New Year's Day", Date = new DateOnly(year, 1, 1), Type = HolidayType.Optional, HolidayTemplateId = indiaTemplate.Id, Icon = "calendar", Description = "First day of the Gregorian New Year" },
            new Holiday { Name = "Makar Sankranti / Uttarayan", Date = new DateOnly(year, 1, 14), Type = HolidayType.Optional, HolidayTemplateId = indiaTemplate.Id, Icon = "sun", Description = "Harvest festival celebrated across India" },
            new Holiday { Name = "Republic Day", Date = new DateOnly(year, 1, 26), Type = HolidayType.National, HolidayTemplateId = indiaTemplate.Id, Icon = "flag", Description = "National holiday commemorating the Constitution of India" },
            new Holiday { Name = "Maha Shivratri", Date = new DateOnly(year, 2, 15), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "moon", Description = "Gazetted festival honoring Lord Shiva" },
            new Holiday { Name = "Holi", Date = new DateOnly(year, 3, 4), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "sparkles", Description = "Spring festival of colors and unity" },
            new Holiday { Name = "Eid-ul-Fitr", Date = new DateOnly(year, 3, 20), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "moon", Description = "Islamic festival marking the end of Ramadan" },
            new Holiday { Name = "Mahavir Jayanti", Date = new DateOnly(year, 3, 31), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "sun", Description = "Birth anniversary of Bhagwan Mahavira" },
            new Holiday { Name = "Good Friday", Date = new DateOnly(year, 4, 3), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "cross", Description = "Christian holy day marking crucifixion of Jesus Christ" },
            new Holiday { Name = "Buddha Purnima", Date = new DateOnly(year, 5, 1), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "sun", Description = "Celebration of Gautama Buddha's birth and enlightenment" },
            new Holiday { Name = "Bakrid / Eid al-Adha", Date = new DateOnly(year, 5, 27), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "moon", Description = "Feast of Sacrifice" },
            new Holiday { Name = "Muharram", Date = new DateOnly(year, 6, 26), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "calendar", Description = "First month of Islamic calendar and Ashura" },
            new Holiday { Name = "Independence Day", Date = new DateOnly(year, 8, 15), Type = HolidayType.National, HolidayTemplateId = indiaTemplate.Id, Icon = "flag", Description = "National holiday celebrating Independence of India" },
            new Holiday { Name = "Milad-un-Nabi", Date = new DateOnly(year, 8, 26), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "moon", Description = "Observance of the Prophet Muhammad's birthday" },
            new Holiday { Name = "Raksha Bandhan", Date = new DateOnly(year, 8, 28), Type = HolidayType.Optional, HolidayTemplateId = corporateTemplate.Id, Icon = "heart", Description = "Celebration of fraternal bond and protection" },
            new Holiday { Name = "Janmashtami", Date = new DateOnly(year, 9, 4), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "sparkles", Description = "Birth celebration of Lord Krishna" },
            new Holiday { Name = "Ganesh Chaturthi", Date = new DateOnly(year, 9, 14), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "star", Description = "Festival welcoming Lord Ganesha" },
            new Holiday { Name = "Mahatma Gandhi Jayanti", Date = new DateOnly(year, 10, 2), Type = HolidayType.National, HolidayTemplateId = indiaTemplate.Id, Icon = "award", Description = "National holiday marking birth of Mahatma Gandhi" },
            new Holiday { Name = "Dussehra (Vijaya Dashami)", Date = new DateOnly(year, 10, 20), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "zap", Description = "Triumph of righteousness over evil" },
            new Holiday { Name = "Diwali (Deepavali)", Date = new DateOnly(year, 11, 8), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "flame", Description = "Festival of Lights and prosperity" },
            new Holiday { Name = "Govardhan Puja / Bhai Dooj", Date = new DateOnly(year, 11, 10), Type = HolidayType.Optional, HolidayTemplateId = corporateTemplate.Id, Icon = "gift", Description = "Festive celebration following Diwali" },
            new Holiday { Name = "Guru Nanak Jayanti", Date = new DateOnly(year, 11, 24), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "sun", Description = "Birth anniversary of Guru Nanak Dev Ji" },
            new Holiday { Name = "Christmas Day", Date = new DateOnly(year, 12, 25), Type = HolidayType.Religious, HolidayTemplateId = indiaTemplate.Id, Icon = "gift", Description = "Celebration of the birth of Jesus Christ" },
        };
        db.Holidays.AddRange(indianHolidays);

        // ── Holiday Template Assignments ──
        var holidayAssignments = new List<HolidayTemplateAssignment>
        {
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, DepartmentId = engineering.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, DepartmentId = finance.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, DepartmentId = hr.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, DepartmentId = sales.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, DepartmentId = marketing.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, DepartmentId = design.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, BranchId = suratHq.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, BranchId = ahmedabad.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = indiaTemplate.Id, BranchId = bengaluru.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = corporateTemplate.Id, BranchId = mumbai.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = corporateTemplate.Id, BranchId = pune.Id },
            new HolidayTemplateAssignment { HolidayTemplateId = corporateTemplate.Id, BranchId = hyderabad.Id },
        };
        db.HolidayTemplateAssignments.AddRange(holidayAssignments);

        // ── Leave types ──
        var annual = new LeaveType { Name = "Annual Leave", MaxDaysPerYear = 21, IsPaid = true, Color = "#2563eb", Description = "Yearly paid vacation leave" };
        var sick = new LeaveType { Name = "Sick Leave", MaxDaysPerYear = 10, IsPaid = true, Color = "#16a34a", Description = "Medical or illness related leave" };
        var emergency = new LeaveType { Name = "Emergency Leave", MaxDaysPerYear = 3, IsPaid = true, Color = "#dc2626", Description = "Urgent personal emergency" };
        var unpaid = new LeaveType { Name = "Unpaid Leave", MaxDaysPerYear = 30, IsPaid = false, Color = "#9333ea", Description = "Leave without pay" };
        var maternity = new LeaveType { Name = "Maternity Leave", MaxDaysPerYear = 90, IsPaid = true, Color = "#ec4899", Description = "Maternity benefit leave" };
        var paternity = new LeaveType { Name = "Paternity Leave", MaxDaysPerYear = 5, IsPaid = true, Color = "#0891b2", Description = "Paternity benefit leave" };
        db.LeaveTypes.AddRange(annual, sick, emergency, unpaid, maternity, paternity);

        if (!isProduction)
        {
            // ── Demo Employees (Indian workforce) ──
            var sarah = NewEmployee("EMP-1001", "Sarah", "Sharma", engineering, seniorEngineer, "L5", EmploymentStatus.Active, new DateOnly(2021, 3, 15), 37500, 22500, 3000, 1500, 10500, "sarah@co.com", suratHq, morning);
        sarah.MiddleName = "K.";
        sarah.Phone = "+91 98251 10001";
        sarah.DateOfBirth = new DateOnly(1992, 6, 15);
        sarah.Gender = Gender.Female;
        sarah.MaritalStatus = MaritalStatus.Married;
        sarah.BloodGroup = "O+";
        sarah.Nationality = "Indian";
        sarah.Address = "A-402, Green City Residences, Vesu";
        sarah.City = "Surat";
        sarah.State = "Gujarat";
        sarah.Country = "India";
        sarah.BankName = "State Bank of India";
        sarah.AccountName = "Sarah Sharma";
        sarah.AccountNumber = "30982145671";
        sarah.IfscCode = "SBIN0001850";
        sarah.PaymentMode = PaymentMode.BankTransfer;

        var james = NewEmployee("EMP-1002", "Aarav", "Mehta", finance, financeAnalyst, string.Empty, EmploymentStatus.Active, new DateOnly(2019, 6, 1), 32500, 19500, 3000, 1500, 8500, "aarav@co.com", mumbai, morning);
        var priya = NewEmployee("EMP-1003", "Priya", "Sharma", hr, hrExecutive, string.Empty, EmploymentStatus.Active, new DateOnly(2020, 1, 10), 40000, 24000, 3000, 1500, 11500, "priya@co.com", suratHq, morning);
        var carlos = NewEmployee("EMP-1004", "Rohan", "Verma", sales, salesExecutive, string.Empty, EmploymentStatus.Offboarding, new DateOnly(2020, 8, 20), 29000, 17400, 3000, 1500, 7100, "rohan@co.com", ahmedabad, morning);
        var emma = NewEmployee("EMP-1005", "Ananya", "Joshi", marketing, marketingSpecialist, string.Empty, EmploymentStatus.Active, new DateOnly(2022, 11, 5), 31000, 18600, 3000, 1500, 7900, "ananya@co.com", pune, morning);
        var tom = NewEmployee("EMP-1006", "Vikram", "Malhotra", engineering, engineer, string.Empty, EmploymentStatus.Active, new DateOnly(2020, 2, 14), 42500, 25500, 3000, 1500, 12500, "vikram@co.com", bengaluru, evening);
        var aisha = NewEmployee("EMP-1007", "Pooja", "Shah", design, designer, string.Empty, EmploymentStatus.OnLeave, new DateOnly(2022, 4, 3), 34000, 20400, 3000, 1500, 9100, "pooja@co.com", suratHq, morning);
        var ravi = NewEmployee("EMP-1008", "Ravi", "Kumar", engineering, seniorEngineer, string.Empty, EmploymentStatus.Active, new DateOnly(2018, 9, 12), 60000, 36000, 3000, 1500, 19500, "ravi@co.com", bengaluru, night);

        sarah.ReportingManagerId = ravi.Id;
        james.ReportingManagerId = sarah.Id;
        priya.ReportingManagerId = sarah.Id;
        carlos.ReportingManagerId = sarah.Id;
        emma.ReportingManagerId = sarah.Id;
        tom.ReportingManagerId = ravi.Id;
        aisha.ReportingManagerId = sarah.Id;

        var employees = new[] { sarah, james, priya, carlos, emma, tom, aisha, ravi };

        var photos = new[]
        {
            "https://images.unsplash.com/photo-1494790108377-be9c29b29330?w=150",
            "https://images.unsplash.com/photo-1507003211169-0a1dd7228f2d?w=150",
            "https://images.unsplash.com/photo-1573496359142-b8d87734a5a2?w=150",
            "https://images.unsplash.com/photo-1500648767791-00dcc994a43e?w=150",
            "https://images.unsplash.com/photo-1580489944761-15a19d654956?w=150",
            "https://images.unsplash.com/photo-1539571696357-5a69c17a67c6?w=150",
            "https://images.unsplash.com/photo-1534528741775-53994a69daeb?w=150",
            "https://images.unsplash.com/photo-1506794778202-cad84cf45f1d?w=150"
        };
        for (var i = 0; i < employees.Length; i++)
        {
            employees[i].FacePhotoUrl = photos[i % photos.Length];
            employees[i].FaceEnrolledAtUtc = DateTime.UtcNow;
            var rand = new Random(employees[i].EmployeeCode.GetHashCode());
            var descriptor = Enumerable.Range(0, 128).Select(_ => Math.Round(rand.NextDouble() * 0.4 - 0.2, 4)).ToArray();
            employees[i].FaceDescriptor = System.Text.Json.JsonSerializer.Serialize(descriptor);
        }

        db.Employees.AddRange(employees);

        // ── Users (one login per role) ──
        var adminUser = NewUser(SuperAdminEmail, "Alex Johnson", "SA", superAdminRole, hasher, SuperAdminPassword);
        var companyAdminUser = NewUser(CompanyAdminEmail, "David Vance", "CA", companyAdminRole, hasher, CompanyAdminPassword);
        var hrUser = NewUser(HrManagerEmail, "HR Manager", "HR", hrManagerRole, hasher, HrManagerPassword);
        var employeeUser = NewUser(EmployeeEmail, "Sarah Mitchell", "SM", employeeRole, hasher, EmployeePassword);
        employeeUser.EmployeeId = sarah.Id;
        db.Users.AddRange(adminUser, companyAdminUser, hrUser, employeeUser);

        // ── Leave requests ──
        db.LeaveRequests.AddRange(
            NewLeave(sarah, annual, today.AddDays(10), today.AddDays(14), "Family vacation", LeaveStatus.Pending, adminUser.Id),
            NewLeave(priya, sick, today.AddDays(-30), today.AddDays(-29), "Medical", LeaveStatus.Approved, adminUser.Id),
            NewLeave(tom, emergency, today.AddDays(-60), today.AddDays(-60), "Family emergency", LeaveStatus.Approved, hrUser.Id),
            NewLeave(carlos, annual, today.AddDays(-90), today.AddDays(-86), "Christmas break", LeaveStatus.Approved, hrUser.Id),
            NewLeave(emma, sick, today.AddDays(-120), today.AddDays(-119), "Flu", LeaveStatus.Rejected, hrUser.Id));

        // ── Attendance for the last 7 days ──
        for (var offset = 6; offset >= 0; offset--)
        {
            var date = today.AddDays(-offset);
            var weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

            for (var index = 0; index < employees.Length; index++)
            {
                var employee = employees[index];
                AttendanceStatus status;
                TimeOnly? checkIn = null;
                TimeOnly? checkOut = null;
                var workHours = 0m;

                if (weekend)
                {
                    status = AttendanceStatus.Weekend;
                }
                else if (employee.Status == EmploymentStatus.OnLeave)
                {
                    status = AttendanceStatus.OnLeave;
                }
                else if ((index + offset) % 13 == 0)
                {
                    status = AttendanceStatus.Absent;
                }
                else if ((index + offset) % 7 == 0)
                {
                    status = AttendanceStatus.Late;
                    checkIn = new TimeOnly(9, 32);
                    checkOut = new TimeOnly(18, 5);
                    workHours = 8.0m;
                }
                else
                {
                    status = AttendanceStatus.Present;
                    checkIn = new TimeOnly(9, 0);
                    checkOut = new TimeOnly(18, 0);
                    workHours = 8.5m;
                }

                db.AttendanceRecords.Add(new AttendanceRecord
                {
                    EmployeeId = employee.Id,
                    Date = date,
                    CheckIn = checkIn,
                    CheckOut = checkOut,
                    BreakMinutes = status is AttendanceStatus.Present or AttendanceStatus.Late ? 60 : 0,
                    WorkHours = workHours,
                    Status = status,
                });
            }
        }

        // ── Regularization requests ──
        db.RegularizationRequests.AddRange(
            new RegularizationRequest
            {
                EmployeeId = sarah.Id,
                Date = today.AddDays(-8),
                InTime = new TimeOnly(9, 45),
                OutTime = new TimeOnly(18, 30),
                Reason = "Biometric not working",
                Status = ApprovalStatus.Pending,
                SubmittedAtUtc = now.AddDays(-7),
            },
            new RegularizationRequest
            {
                EmployeeId = tom.Id,
                Date = today.AddDays(-6),
                InTime = new TimeOnly(10, 0),
                OutTime = new TimeOnly(19, 0),
                Reason = "Forgot to punch in",
                Status = ApprovalStatus.Approved,
                SubmittedAtUtc = now.AddDays(-5),
                DecidedByUserId = hrUser.Id,
                DecidedAtUtc = now.AddDays(-4),
            },
            new RegularizationRequest
            {
                EmployeeId = priya.Id,
                Date = today.AddDays(-4),
                InTime = new TimeOnly(9, 15),
                OutTime = new TimeOnly(18, 0),
                Reason = "System error",
                Status = ApprovalStatus.Pending,
                SubmittedAtUtc = now.AddDays(-3),
            });

        // ── Payroll run + payslips (previous month) ──
        var period = today.AddMonths(-1);
        var daysInPeriod = DateTime.DaysInMonth(period.Year, period.Month);
        var run = new PayrollRun
        {
            Month = period.Month,
            Year = period.Year,
            PayDate = new DateOnly(period.Year, period.Month, daysInPeriod),
            PaymentMethod = PaymentMode.BankTransfer,
            Status = PayrollStatus.Processed,
            EmployeeCount = employees.Length,
            ProcessedAtUtc = now.AddDays(-20),
        };

        for (var idx = 0; idx < employees.Length; idx++)
        {
            var employee = employees[idx];
            var basic = employee.BasicSalary;
            var dailyRate = daysInPeriod > 0 ? (basic / daysInPeriod) : 0m;
            // Realistic distinct unpaid days for demo/seeded cycle: 0, 1, 0, 2, 0, 1, 0, 0
            var unpaidDays = (idx == 1) ? 1 : (idx == 3) ? 2 : (idx == 5) ? 1 : 0;
            var deductions = Math.Round(unpaidDays * dailyRate, 2);
            var net = Math.Round(basic - deductions, 2);

            run.Payslips.Add(new Payslip
            {
                PayrollRunId = run.Id,
                EmployeeId = employee.Id,
                Month = period.Month,
                Year = period.Year,
                BasicSalary = basic,
                Allowances = 0m,
                Deductions = deductions,
                NetPay = net,
                WorkingDays = daysInPeriod,
                Status = PayrollStatus.Processed,
                PayDate = run.PayDate,
            });
        }

        run.TotalGross = run.Payslips.Sum(p => p.BasicSalary);
        run.TotalAllowances = 0m;
        run.TotalDeductions = run.Payslips.Sum(p => p.Deductions);
        run.TotalNet = run.Payslips.Sum(p => p.NetPay);
        db.PayrollRuns.Add(run);

        // ── Loans ──
        db.Loans.AddRange(
            NewLoan(sarah, LoanType.PersonalLoan, 5000, 500, 2000, 3000, 10, LoanStatus.Active, adminUser.Id),
            NewLoan(james, LoanType.EmergencyAdvance, 3000, 0, 3000, 0, 1, LoanStatus.Closed, adminUser.Id),
            NewLoan(priya, LoanType.PersonalLoan, 2000, 250, 500, 1500, 8, LoanStatus.Active, hrUser.Id),
            NewLoan(carlos, LoanType.SalaryAdvance, 1500, 750, 750, 750, 2, LoanStatus.Active, hrUser.Id),
            NewLoan(aisha, LoanType.PersonalLoan, 4000, 400, 0, 4000, 10, LoanStatus.Pending, null),
            NewLoan(ravi, LoanType.EmergencyAdvance, 2000, 0, 0, 2000, 3, LoanStatus.Pending, null));

        // ── Employee documents ──
        db.EmployeeDocuments.AddRange(
            NewDocument(carlos, "Passport", DocumentType.Identity, "A1234567", "Government of India", today.AddDays(-1500), today.AddDays(5), "Valid for international travel"),
            NewDocument(emma, "Work Permit", DocumentType.Legal, "WP-98765", "Ministry of Labour", today.AddDays(-700), today.AddDays(13), "Renewal required"),
            NewDocument(james, "Medical Insurance", DocumentType.Benefits, "INS-2025-001", "Daman Insurance", today.AddDays(-300), today.AddDays(21), "Covers employee and dependents"),
            NewDocument(sarah, "Visa", DocumentType.Legal, "V-456123", "UAE Embassy", today.AddDays(-900), today.AddDays(410), "Employment visa"),
            NewDocument(priya, "Emirates ID", DocumentType.Identity, "784-1234-5678901-2", "ICA UAE", today.AddDays(-800), today.AddDays(820), "National identity card"),
            NewDocument(tom, "Passport", DocumentType.Identity, "GB7654321", "UK Passport Office", today.AddDays(-2000), today.AddDays(1600), "Valid for travel"),
            NewDocument(sarah, "Offer Letter", DocumentType.Employment, "OL-2022-042", "HR Department", today.AddDays(-1400), null, "Original offer of employment"),
            NewDocument(sarah, "Contract", DocumentType.Employment, "CT-2022-042", "HR Department", today.AddDays(-1400), null, "Employment contract signed"));

        db.EmployeeDocuments.AddRange(
            NewCompanyDocument("Employee Handbook 2025", "2.4 MB"),
            NewCompanyDocument("Leave Policy", "0.8 MB"),
            NewCompanyDocument("Code of Conduct", "1.2 MB"),
            NewCompanyDocument("IT Security Policy", "0.6 MB"),
            NewCompanyDocument("Health & Safety Guidelines", "1.8 MB"));

        // ── Approvals (Non-leave approvals; all Leave approvals are derived from LeaveRequests) ──
        db.ApprovalRequests.AddRange(
            NewApproval(ravi, ApprovalType.Overtime, "Overtime", "12 hrs · last week", ApprovalPriority.Low, now.AddDays(-1)),
            NewApproval(emma, ApprovalType.WorkFromHome, "Work From Home", "3 days · next week", ApprovalPriority.Low, now.AddDays(-3)),
            NewApproval(james, ApprovalType.Overtime, "Overtime", "8 hrs · last week", ApprovalPriority.Low, now.AddDays(-5)),
            NewApproval(carlos, ApprovalType.Overtime, "Overtime", "10 hrs · this week", ApprovalPriority.Medium, now.AddDays(-7)));

        // ── Announcements ──
        db.Announcements.AddRange(
            NewAnnouncement("Q1 Performance Reviews Starting", "Performance review cycle starts on the 1st. Please complete your self-assessment form before the deadline.", "HR Update", AnnouncementSeverity.Info, now.AddHours(-2)),
            NewAnnouncement("Office Closure", "The office will be closed for scheduled maintenance. All employees are requested to work from home.", "Notice", AnnouncementSeverity.Warning, now.AddDays(-1)),
            NewAnnouncement("New Leave Policy Effective Next Month", "Updated leave policy takes effect next month. Key changes include additional annual leave days and revised sick leave rules.", "Policy", AnnouncementSeverity.Info, now.AddDays(-2)),
            NewAnnouncement("Health Insurance Renewal", "Please submit your health insurance renewal documents to HR before the deadline. Failure to submit may result in a coverage lapse.", "Urgent", AnnouncementSeverity.Danger, now.AddDays(-3)),
            NewAnnouncement("Team Building Event", "Join us for an annual team building event at Dumas Beach Resort, Surat. Registration is mandatory. Please confirm your attendance.", "Event", AnnouncementSeverity.Info, now.AddDays(-4)),
            NewAnnouncement("Salary Revision Effective Next Quarter", "Annual salary revision will be effective next quarter. Performance-based increments will be communicated by your manager.", "HR Update", AnnouncementSeverity.Info, now.AddDays(-7)));

        // ── Notifications ──
        db.Notifications.AddRange(
            NewNotification("check", "Leave Approved", "Your annual leave request has been approved.", "2 min ago", false),
            NewNotification("alert", "Attendance Alert", "Tom Bradley marked absent today.", "15 min ago", false),
            NewNotification("documents", "New Approval Request", "Ravi Kumar submitted an overtime request.", "1 hr ago", false),
            NewNotification("party", "Birthday Today", "Emma Wilson celebrates her birthday today!", "2 hr ago", false),
            NewNotification("documents", "Document Expiry", "Carlos Rivera's passport expires in 5 days.", "3 hr ago", false),
            NewNotification("check", "Payroll Processed", "Last month's payroll has been processed.", "1 day ago", true),
            NewNotification("bell", "Policy Update", "New leave policy is effective next month.", "2 days ago", true));
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedOperationsAsync(HrmsDbContext db, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var now = DateTime.UtcNow;

        var sarah = await db.Employees.FirstOrDefaultAsync(e => e.Email == "sarah@co.com", ct);
        if (sarah is null)
        {
            return;
        }

        // Backfill DateOfBirth and personal details for all employees
        var allEmps = await db.Employees.ToListAsync(ct);
        foreach (var emp in allEmps)
        {
            if (emp.DateOfBirth == null)
            {
                switch (emp.EmployeeCode)
                {
                    case "EMP-1001": emp.DateOfBirth = new DateOnly(1990, 6, 15); break;
                    case "EMP-1002": emp.DateOfBirth = new DateOnly(1988, 11, 24); break;
                    case "EMP-1003": emp.DateOfBirth = new DateOnly(1994, 3, 12); break;
                    case "EMP-1004": emp.DateOfBirth = new DateOnly(1985, 7, 19); break;
                    case "EMP-1005": emp.DateOfBirth = new DateOnly(1992, today.Month, today.Day); break; // Today is Birthday!
                    case "EMP-1006": emp.DateOfBirth = new DateOnly(1991, 8, 30); break;
                    case "EMP-1007": emp.DateOfBirth = new DateOnly(1995, 12, 5); break;
                    case "EMP-1008": emp.DateOfBirth = new DateOnly(1987, 4, 22); break;
                    default: emp.DateOfBirth = new DateOnly(1993, 11, 10); break;
                }
            }
        }

        // Ensure active initial notifications exist in the database
        if (!await db.Notifications.AnyAsync(ct))
        {
            db.Notifications.AddRange(
                NewNotification("party", "Birthday Today 🎂", "Emma Wilson celebrates her birthday today! Send your best wishes.", "Just now", false),
                NewNotification("check", "Leave Request Submitted", "Sarah Mitchell requested Annual Leave from Nov 20 to Nov 24.", "10 min ago", false),
                NewNotification("alert", "Attendance Notice", "Tom Bradley marked absent today.", "25 min ago", false),
                NewNotification("documents", "New Approval Request", "Ravi Kumar submitted an overtime request for 4.5 hours.", "1 hr ago", false),
                NewNotification("documents", "Document Expiry Alert", "Carlos Rivera's passport expires in 5 days.", "3 hr ago", false),
                NewNotification("check", "Payroll Processed", "November 2026 payroll has been calculated.", "1 day ago", true),
                NewNotification("bell", "Policy Announcement", "New leave policy is effective next month.", "2 days ago", true));
        }

        // Backfill overtime hours for approvals created before the field existed.
        var overtime = await db.ApprovalRequests
            .Where(a => a.Type == ApprovalType.Overtime && a.OvertimeHours == null)
            .ToListAsync(ct);

        foreach (var approval in overtime)
        {
            var match = Regex.Match(approval.Details, @"\d+(\.\d+)?");
            approval.OvertimeHours = match.Success && decimal.TryParse(match.Value, out var hours) ? hours : 0;
        }

        if (!await db.CompanySettings.AnyAsync(ct))
        {
            db.CompanySettings.Add(new CompanySettings
            {
                CompanyName = "Viral Infotech Nexus Pvt. Ltd.",
                TradeLicense = "U72900GJ2018PTC104523",
                Trn = "24AABCV1234F1Z5",
                Industry = "Information Technology",
                FoundedYear = 2018,
                Website = "https://hrnexus.com",
                Address = "Nexus Tech Tower, Ring Road",
                City = "Surat",
                Country = "India",
                Phone = "+91 261 245 8899",
                HrEmail = "hr@hrnexus.com",
                PayrollCurrency = "INR",
            });
        }

        if (!await db.TaskItems.AnyAsync(ct))
        {
            db.TaskItems.AddRange(
                NewTask(sarah.Id, "Complete Q4 Report", today.AddDays(14), TaskItemStatus.InProgress, TaskItemPriority.High, "Self", "Quarterly business review"),
                NewTask(sarah.Id, "AWS Certification Study", today.AddDays(30), TaskItemStatus.Pending, TaskItemPriority.Medium, "Self", "Solutions Architect exam"),
                NewTask(sarah.Id, "Code Review · PR #142", today.AddDays(4), TaskItemStatus.Completed, TaskItemPriority.High, "Alex Johnson", "Payments module"),
                NewTask(sarah.Id, "Team Meeting Prep", today.AddDays(5), TaskItemStatus.Completed, TaskItemPriority.Low, "Self", "Weekly standup deck"),
                NewTask(sarah.Id, "Update API Documentation", today.AddDays(20), TaskItemStatus.InProgress, TaskItemPriority.Medium, "Alex Johnson", "OpenAPI annotations"),
                NewTask(sarah.Id, "Fix Login Bug #89", today.AddDays(6), TaskItemStatus.Completed, TaskItemPriority.High, "Alex Johnson", "Session timeout issue"),
                NewTask(sarah.Id, "Deploy v2.1 to Staging", today.AddDays(8), TaskItemStatus.Completed, TaskItemPriority.High, "Alex Johnson", "Release candidate"),
                NewTask(sarah.Id, "Write Unit Tests", today.AddDays(25), TaskItemStatus.Completed, TaskItemPriority.Medium, "Self", "Attendance service coverage"),
                NewTask(sarah.Id, "Database Optimization", today.AddDays(40), TaskItemStatus.Completed, TaskItemPriority.Low, "Alex Johnson", "Index review"),
                NewTask(sarah.Id, "Security Audit Review", today.AddDays(60), TaskItemStatus.Completed, TaskItemPriority.High, "Alex Johnson", "OWASP checklist"));
        }

        if (!await db.PerformanceReviews.AnyAsync(ct))
        {
            var review = new PerformanceReview
            {
                EmployeeId = sarah.Id,
                Period = "Q4 2024",
                OverallRating = 4.5m,
                GoalsAchieved = 18,
                GoalsTotal = 20,
                FeedbackScore = 92,
                Rank = "#3/24",
            };

            review.Metrics.Add(new PerformanceMetric { Name = "Technical Skills", Score = 90 });
            review.Metrics.Add(new PerformanceMetric { Name = "Communication", Score = 85 });
            review.Metrics.Add(new PerformanceMetric { Name = "Teamwork", Score = 92 });
            review.Metrics.Add(new PerformanceMetric { Name = "Punctuality", Score = 88 });
            review.Metrics.Add(new PerformanceMetric { Name = "Problem Solving", Score = 87 });
            review.Metrics.Add(new PerformanceMetric { Name = "Leadership", Score = 78 });

            review.Feedbacks.Add(new PerformanceFeedback
            {
                FromName = "Alex Johnson",
                FromRole = "Engineering Manager",
                Message = "Sarah has consistently delivered high-quality work this quarter. Her technical skills are exceptional and she has been a great team player.",
                Date = today.AddDays(-20),
                Rating = 5,
            });

            review.Feedbacks.Add(new PerformanceFeedback
            {
                FromName = "HR Department",
                FromRole = "HR Manager",
                Message = "Excellent attendance record and professional conduct. Recommended for senior role consideration.",
                Date = today.AddDays(-22),
                Rating = 4,
            });

            db.PerformanceReviews.Add(review);
        }

        if (!await db.ErpIntegrations.AnyAsync(ct))
        {
            db.ErpIntegrations.AddRange(
                NewIntegration("SAP ERP", "Finance & Accounting sync", ErpStatus.Connected, "2h ago", "building"),
                NewIntegration("Oracle HCM", "HR data synchronization", ErpStatus.Connected, "2h ago", "erp"),
                NewIntegration("Face Recognition System", "Attendance & access control", ErpStatus.Error, "Failed", "user"),
                NewIntegration("Email Server", "SMTP notifications", ErpStatus.Connected, "Active", "mail"),
                NewIntegration("Active Directory", "User authentication", ErpStatus.Connected, "Active", "lock"),
                NewIntegration("Payroll Bank API", "WPS payment gateway", ErpStatus.Pending, "Not configured", "money"));
        }

        if (!await db.ErpSyncLogs.AnyAsync(ct))
        {
            db.ErpSyncLogs.AddRange(
                NewLog("Payroll data synced to SAP", now.AddHours(-2), true, 1284),
                NewLog("Employee records updated · 284 records", now.AddHours(-2), true, 284),
                NewLog("Face terminal sync failed · Connection timeout", now.AddHours(-3), false, 0),
                NewLog("Leave balances synced to Oracle HCM", now.AddHours(-5), true, 1284),
                NewLog("WPS payment file generated", now.AddDays(-1), true, 1284),
                NewLog("Active Directory sync failed · Auth error", now.AddDays(-1), false, 0));
        }

        if (!await db.NotificationPreferences.AnyAsync(ct))
        {
            var users = await db.Users.ToListAsync(ct);
            foreach (var user in users)
            {
                db.NotificationPreferences.AddRange(
                    NewPreference(user.Id, "leave", "Leave Approval Updates", "Get notified when your leave is approved or rejected", true),
                    NewPreference(user.Id, "payroll", "Payroll Notifications", "Notify when salary is credited", true),
                    NewPreference(user.Id, "attendance", "Attendance Reminders", "Daily check-in/out reminders", false),
                    NewPreference(user.Id, "announcements", "Announcements", "Company news and HR updates", true),
                    NewPreference(user.Id, "tasks", "Task Assignments", "When new tasks are assigned to you", true),
                    NewPreference(user.Id, "performance", "Performance Reviews", "Review cycle reminders", false));
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static TaskItem NewTask(
        Guid employeeId,
        string title,
        DateOnly dueDate,
        TaskItemStatus status,
        TaskItemPriority priority,
        string assignedBy,
        string description) => new()
    {
        EmployeeId = employeeId,
        Title = title,
        Description = description,
        DueDate = dueDate,
        Status = status,
        Priority = priority,
        AssignedBy = assignedBy,
    };

    private static ErpIntegration NewIntegration(
        string name,
        string description,
        ErpStatus status,
        string lastSync,
        string iconKey) => new()
    {
        Name = name,
        Description = description,
        Status = status,
        LastSyncLabel = lastSync,
        IconKey = iconKey,
    };

    private static ErpSyncLog NewLog(string message, DateTime syncedAt, bool success, int records) => new()
    {
        Message = message,
        SyncedAtUtc = syncedAt,
        Success = success,
        RecordsSynced = records,
    };

    private static NotificationPreference NewPreference(
        Guid userId,
        string key,
        string name,
        string description,
        bool enabled) => new()
    {
        UserId = userId,
        Key = key,
        Name = name,
        Description = description,
        Enabled = enabled,
    };

    private static Employee NewEmployee(
        string code,
        string firstName,
        string lastName,
        Department department,
        Designation designation,
        string grade,
        EmploymentStatus status,
        DateOnly joinDate,
        decimal basic,
        decimal housing,
        decimal transport,
        decimal mobile,
        decimal other,
        string email,
        Branch branch,
        Shift shift) => new()
    {
        EmployeeCode = code,
        FirstName = firstName,
        LastName = lastName,
        Email = email,
        DepartmentId = department.Id,
        DesignationId = designation.Id,
        BranchId = branch.Id,
        ShiftId = shift.Id,
        JobTitle = designation.Name,
        Grade = grade,
        EmploymentType = EmploymentType.FullTime,
        Status = status,
        JoinDate = joinDate,
        BasicSalary = basic,
        HousingAllowance = housing,
        TransportAllowance = transport,
        MobileAllowance = mobile,
        OtherAllowances = other,
        Currency = "INR",
        Country = "India",
        City = "Surat",
    };

    private static User NewUser(string email, string fullName, string initials, Role role, IPasswordHasher hasher, string password) => new()
    {
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
        PasswordHash = hasher.Hash(password),
        FullName = fullName,
        Initials = initials,
        RoleId = role.Id,
        IsActive = true,
    };

    private static LeaveRequest NewLeave(
        Employee employee,
        LeaveType type,
        DateOnly from,
        DateOnly to,
        string reason,
        LeaveStatus status,
        Guid? decidedBy) => new()
    {
        EmployeeId = employee.Id,
        LeaveTypeId = type.Id,
        FromDate = from,
        ToDate = to,
        Days = to.DayNumber - from.DayNumber + 1,
        Reason = reason,
        Status = status,
        SubmittedAtUtc = DateTime.UtcNow.AddDays(-10),
        DecidedAtUtc = status == LeaveStatus.Pending ? null : DateTime.UtcNow.AddDays(-9),
        DecidedByUserId = status == LeaveStatus.Pending ? null : decidedBy,
    };

    private static Loan NewLoan(
        Employee employee,
        LoanType type,
        decimal amount,
        decimal emi,
        decimal paid,
        decimal balance,
        int tenure,
        LoanStatus status,
        Guid? approvedBy) => new()
    {
        EmployeeId = employee.Id,
        LoanType = type,
        Amount = amount,
        Emi = emi,
        PaidAmount = paid,
        Balance = balance,
        TenureMonths = tenure,
        Status = status,
        RequestedAtUtc = DateTime.UtcNow.AddDays(-30),
        ApprovedAtUtc = status == LoanStatus.Pending ? null : DateTime.UtcNow.AddDays(-25),
        ApprovedByUserId = status == LoanStatus.Pending ? null : approvedBy,
    };

    private static EmployeeDocument NewDocument(
        Employee employee,
        string name,
        DocumentType type,
        string number,
        string issuedBy,
        DateOnly issueDate,
        DateOnly? expiry,
        string notes) => new()
    {
        EmployeeId = employee.Id,
        Name = name,
        Type = type,
        DocumentNumber = number,
        IssuedBy = issuedBy,
        IssueDate = issueDate,
        ExpiryDate = expiry,
        Notes = notes,
        Status = DocumentStatus.Valid,
    };

    private static EmployeeDocument NewCompanyDocument(string name, string size) => new()
    {
        Name = name,
        Type = DocumentType.Other,
        FileSize = size,
        IsCompanyDocument = true,
        IssueDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30),
    };

    private static ApprovalRequest NewApproval(
        Employee employee,
        ApprovalType type,
        string title,
        string details,
        ApprovalPriority priority,
        DateTime submitted) => new()
    {
        EmployeeId = employee.Id,
        Type = type,
        Title = title,
        Details = details,
        Priority = priority,
        Status = ApprovalStatus.Pending,
        SubmittedAtUtc = submitted,
    };

    private static Announcement NewAnnouncement(
        string title,
        string message,
        string tag,
        AnnouncementSeverity severity,
        DateTime published) => new()
    {
        Title = title,
        Message = message,
        Tag = tag,
        Severity = severity,
        PublishedAtUtc = published,
        ExpiresAtUtc = published.AddDays(Hrms.Application.Services.AnnouncementService.DefaultExpiryDays),
    };

    private static Notification NewNotification(string iconKey, string title, string message, string timeLabel, bool read) => new()
    {
        IconKey = iconKey,
        Title = title,
        Message = message,
        TimeLabel = timeLabel,
        IsRead = read,
    };
}

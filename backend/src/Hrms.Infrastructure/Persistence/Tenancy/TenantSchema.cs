namespace Hrms.Infrastructure.Persistence.Tenancy;

/// <summary>
/// The one script that brings a company database up to date after the EF migrations. It runs when a
/// company is created and on every start, so each statement must be safe to run again.
/// </summary>
public static class TenantSchema
{
    public const string Sql = @"
-- Tables are created first, complete, so a brand-new database is ready after a single run.
-- 0. Ensure OffboardingRecords table
IF OBJECT_ID('OffboardingRecords', 'U') IS NULL
BEGIN
    CREATE TABLE OffboardingRecords (
        Id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
        EmployeeId UNIQUEIDENTIFIER NOT NULL,
        ResignationDate DATE NOT NULL,
        FinalWorkingDate DATE NOT NULL,
        Reason NVARCHAR(250) NOT NULL,
        ExitStatus NVARCHAR(30) NOT NULL CONSTRAINT DF_OffboardingRecords_ExitStatus DEFAULT 'Left',
        ReasonDetails NVARCHAR(MAX) NULL,
        Status INT NOT NULL DEFAULT 1,
        HandoverNotes NVARCHAR(MAX) NULL,
        CompanyAssetsReturned BIT NOT NULL DEFAULT 0,
        AccessRevoked BIT NOT NULL DEFAULT 0,
        FinalSettlementProcessed BIT NOT NULL DEFAULT 0,
        Remarks NVARCHAR(MAX) NULL,
        InitiatedByUserId UNIQUEIDENTIFIER NULL,
        CompletedAtUtc DATETIME2 NULL,
        CreatedAtUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAtUtc DATETIME2 NULL,
        CONSTRAINT FK_OffboardingRecords_Employees FOREIGN KEY (EmployeeId) REFERENCES Employees(Id),
        CONSTRAINT FK_OffboardingRecords_Users FOREIGN KEY (InitiatedByUserId) REFERENCES Users(Id)
    );
END

IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'PayrollGroupId')
    ALTER TABLE Employees ADD PayrollGroupId UNIQUEIDENTIFIER NULL;

IF OBJECT_ID('LeaveBalanceAdjustments', 'U') IS NULL
BEGIN
    CREATE TABLE LeaveBalanceAdjustments (
        Id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
        EmployeeId UNIQUEIDENTIFIER NOT NULL,
        LeaveTypeId UNIQUEIDENTIFIER NOT NULL,
        [Year] INT NOT NULL,
        Days INT NOT NULL,
        Reason NVARCHAR(500) NOT NULL,
        AdjustedByUserId UNIQUEIDENTIFIER NULL,
        CreatedAtUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAtUtc DATETIME2 NULL,
        CONSTRAINT FK_LeaveBalanceAdjustments_Employees FOREIGN KEY (EmployeeId) REFERENCES Employees(Id) ON DELETE CASCADE,
        CONSTRAINT FK_LeaveBalanceAdjustments_LeaveTypes FOREIGN KEY (LeaveTypeId) REFERENCES LeaveTypes(Id)
    );
END
ELSE IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveBalanceAdjustments' AND COLUMN_NAME = 'UpdatedAtUtc')
    ALTER TABLE LeaveBalanceAdjustments ADD UpdatedAtUtc DATETIME2 NULL;

IF OBJECT_ID('PayrollGroups', 'U') IS NULL
BEGIN
    CREATE TABLE PayrollGroups (
        Id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
        Name NVARCHAR(100) NOT NULL,
        Code NVARCHAR(30) NOT NULL,
        Description NVARCHAR(300) NULL,
        DefaultBasicSalary DECIMAL(18,2) NOT NULL DEFAULT 0,
        PayFrequency NVARCHAR(30) NOT NULL DEFAULT 'Monthly',
        IsActive BIT NOT NULL DEFAULT 1,
        DeductionPercent DECIMAL(5,2) NOT NULL DEFAULT 0,
        DeductionType NVARCHAR(20) NOT NULL DEFAULT 'Percentage',
        DeductionAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
        PercentageBase NVARCHAR(20) NOT NULL DEFAULT 'Gross',
        EffectiveFrom DATE NULL,
        CreatedAtUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAtUtc DATETIME2 NULL
    );
END
ELSE
BEGIN
    IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'Code')
        ALTER TABLE PayrollGroups ADD Code NVARCHAR(30) NOT NULL CONSTRAINT DF_PayrollGroups_Code DEFAULT '';
    IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'Description')
        ALTER TABLE PayrollGroups ADD Description NVARCHAR(300) NULL;
    IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'DefaultBasicSalary')
        ALTER TABLE PayrollGroups ADD DefaultBasicSalary DECIMAL(18,2) NOT NULL CONSTRAINT DF_PayrollGroups_DefaultBasicSalary DEFAULT 0;
    IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'PayFrequency')
        ALTER TABLE PayrollGroups ADD PayFrequency NVARCHAR(30) NOT NULL CONSTRAINT DF_PayrollGroups_PayFrequency DEFAULT 'Monthly';
    IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'IsActive')
        ALTER TABLE PayrollGroups ADD IsActive BIT NOT NULL CONSTRAINT DF_PayrollGroups_IsActive DEFAULT 1;
    IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'CreatedAtUtc')
        ALTER TABLE PayrollGroups ADD CreatedAtUtc DATETIME2 NOT NULL CONSTRAINT DF_PayrollGroups_CreatedAtUtc DEFAULT SYSUTCDATETIME();
    IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'UpdatedAtUtc')
        ALTER TABLE PayrollGroups ADD UpdatedAtUtc DATETIME2 NULL;
    IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'DeductionPercent')
        ALTER TABLE PayrollGroups ADD DeductionPercent DECIMAL(5,2) NOT NULL CONSTRAINT DF_PayrollGroups_DeductionPercent DEFAULT 0;
END

IF OBJECT_ID('Holidays', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Holidays' AND COLUMN_NAME = 'EndDate')
    ALTER TABLE Holidays ADD EndDate DATE NULL;

IF OBJECT_ID('Announcements', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Announcements' AND COLUMN_NAME = 'ExpiresAtUtc')
BEGIN
    ALTER TABLE Announcements ADD ExpiresAtUtc DATETIME2 NULL;
    EXEC(N'UPDATE Announcements SET ExpiresAtUtc = DATEADD(DAY, 14, PublishedAtUtc) WHERE ExpiresAtUtc IS NULL;');
END

IF OBJECT_ID('RegularizationRequests', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'RegularizationRequests' AND COLUMN_NAME = 'DayType')
    ALTER TABLE RegularizationRequests ADD DayType NVARCHAR(32) NULL;

-- 1. Ensure Roles.IsSystem column exists
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Roles' AND COLUMN_NAME = 'IsSystem')
BEGIN
    ALTER TABLE Roles ADD IsSystem BIT NOT NULL CONSTRAINT DF_Roles_IsSystem DEFAULT 0;
END

-- 2. Ensure existing static system roles have IsSystem = 1
EXEC(N'UPDATE Roles SET IsSystem = 1 WHERE Name IN (''Super Admin'', ''Company Admin'', ''HR Manager'', ''Employee'') 
   OR Code IN (''SuperAdmin'', ''CompanyAdmin'', ''HrManager'', ''Employee'');');

-- 3. Ensure NavigationItems.Code and NavigationItems.IsActive exist
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'NavigationItems' AND COLUMN_NAME = 'Code')
BEGIN
    ALTER TABLE NavigationItems ADD Code NVARCHAR(50) NOT NULL CONSTRAINT DF_Nav_Code DEFAULT '';
END

IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'NavigationItems' AND COLUMN_NAME = 'IsActive')
BEGIN
    ALTER TABLE NavigationItems ADD IsActive BIT NOT NULL CONSTRAINT DF_Nav_IsActive DEFAULT 1;
END

-- 4. Ensure Employee face columns
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'FaceDescriptor')
    ALTER TABLE Employees ADD FaceDescriptor NVARCHAR(MAX) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'FaceEnrolledAtUtc')
    ALTER TABLE Employees ADD FaceEnrolledAtUtc DATETIME2 NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'FacePhotoUrl')
    ALTER TABLE Employees ADD FacePhotoUrl NVARCHAR(MAX) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'Salutation')
    ALTER TABLE Employees ADD Salutation NVARCHAR(20) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'EmergencyContactName')
    ALTER TABLE Employees ADD EmergencyContactName NVARCHAR(200) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'EmergencyContactPhone')
    ALTER TABLE Employees ADD EmergencyContactPhone NVARCHAR(50) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'Password')
    ALTER TABLE Employees ADD Password NVARCHAR(256) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'ProbationDays')
    ALTER TABLE Employees ADD ProbationDays INT NOT NULL CONSTRAINT DF_Employees_ProbationDays DEFAULT 60;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'ProbationEndDate')
    ALTER TABLE Employees ADD ProbationEndDate DATE NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'ProbationNotifiedAtUtc')
    ALTER TABLE Employees ADD ProbationNotifiedAtUtc DATETIME2 NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'MobilePunchAllowed')
    ALTER TABLE Employees ADD MobilePunchAllowed BIT NOT NULL CONSTRAINT DF_Employees_MobilePunchAllowed DEFAULT 1;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'MobilePunchAuditLog')
    ALTER TABLE Employees ADD MobilePunchAuditLog NVARCHAR(MAX) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'ReportsToRole')
    ALTER TABLE Employees ADD ReportsToRole NVARCHAR(30) NULL;

-- 5b. Ensure PayrollGroups deduction rule columns
IF OBJECT_ID('PayrollGroups', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'DeductionType')
    ALTER TABLE PayrollGroups ADD DeductionType NVARCHAR(20) NOT NULL CONSTRAINT DF_PayrollGroups_DeductionType DEFAULT 'Percentage';
IF OBJECT_ID('PayrollGroups', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'DeductionAmount')
    ALTER TABLE PayrollGroups ADD DeductionAmount DECIMAL(18,2) NOT NULL CONSTRAINT DF_PayrollGroups_DeductionAmount DEFAULT 0;
IF OBJECT_ID('PayrollGroups', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'PercentageBase')
    ALTER TABLE PayrollGroups ADD PercentageBase NVARCHAR(20) NOT NULL CONSTRAINT DF_PayrollGroups_PercentageBase DEFAULT 'Gross';
IF OBJECT_ID('PayrollGroups', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'EffectiveFrom')
    ALTER TABLE PayrollGroups ADD EffectiveFrom DATE NULL;

-- 5. Ensure KeyGroups.IsGeneric and KeyStores.SubValue / DisplayOrder / IsActive
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'KeyGroups' AND COLUMN_NAME = 'IsGeneric')
    ALTER TABLE KeyGroups ADD IsGeneric BIT NOT NULL CONSTRAINT DF_KeyGroups_IsGeneric DEFAULT 0;

IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'KeyStores' AND COLUMN_NAME = 'SubValue')
    ALTER TABLE KeyStores ADD SubValue NVARCHAR(250) NULL;

IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'KeyStores' AND COLUMN_NAME = 'DisplayOrder')
    ALTER TABLE KeyStores ADD DisplayOrder INT NOT NULL CONSTRAINT DF_KeyStores_DisplayOrder DEFAULT 0;

IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'KeyStores' AND COLUMN_NAME = 'IsActive')
    ALTER TABLE KeyStores ADD IsActive BIT NOT NULL CONSTRAINT DF_KeyStores_IsActive DEFAULT 1;

-- 5c. Ensure PayrollRuns reopen/finalized columns
IF OBJECT_ID('PayrollRuns', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollRuns' AND COLUMN_NAME = 'FinalizedAtUtc')
    ALTER TABLE PayrollRuns ADD FinalizedAtUtc DATETIME2 NULL;
IF OBJECT_ID('PayrollRuns', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollRuns' AND COLUMN_NAME = 'ReopenAuditLog')
    ALTER TABLE PayrollRuns ADD ReopenAuditLog NVARCHAR(MAX) NULL;

-- 5d. Ensure OffboardingRecords ExitStatus column
IF OBJECT_ID('OffboardingRecords', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'OffboardingRecords' AND COLUMN_NAME = 'ExitStatus')
    ALTER TABLE OffboardingRecords ADD ExitStatus NVARCHAR(30) NOT NULL CONSTRAINT DF_OffboardingRecords_ExitStatus DEFAULT 'Left';

-- 6. Ensure CompanySettings LogoUrl, TimeZone, TaxNumberLabel, RegistrationNumberLabel
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'LogoUrl')
    ALTER TABLE CompanySettings ADD LogoUrl NVARCHAR(500) NULL;

IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'TimeZone')
    ALTER TABLE CompanySettings ADD TimeZone NVARCHAR(100) NULL;

IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'TaxNumberLabel')
    ALTER TABLE CompanySettings ADD TaxNumberLabel NVARCHAR(100) NULL;

IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'RegistrationNumberLabel')
    ALTER TABLE CompanySettings ADD RegistrationNumberLabel NVARCHAR(100) NULL;

-- 7. Ensure Holidays scope columns (DepartmentId, BranchId, Location)
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Holidays' AND COLUMN_NAME = 'DepartmentId')
    ALTER TABLE Holidays ADD DepartmentId UNIQUEIDENTIFIER NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Holidays' AND COLUMN_NAME = 'BranchId')
    ALTER TABLE Holidays ADD BranchId UNIQUEIDENTIFIER NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Holidays' AND COLUMN_NAME = 'Location')
    ALTER TABLE Holidays ADD Location NVARCHAR(120) NULL;

-- 7b. Ensure Shifts monthly week-off columns
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Shifts' AND COLUMN_NAME = 'MonthlyWeekOffDay')
    ALTER TABLE Shifts ADD MonthlyWeekOffDay INT NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Shifts' AND COLUMN_NAME = 'MonthlyWeekOffWeeks')
    ALTER TABLE Shifts ADD MonthlyWeekOffWeeks NVARCHAR(20) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Shifts' AND COLUMN_NAME = 'DefaultPayrollGroupId')
    ALTER TABLE Shifts ADD DefaultPayrollGroupId UNIQUEIDENTIFIER NULL;

-- 7. Ensure EmployeePunches columns
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'EmployeePunches' AND COLUMN_NAME = 'IsOpen')
    ALTER TABLE EmployeePunches ADD IsOpen BIT NOT NULL CONSTRAINT DF_EmployeePunches_IsOpen DEFAULT 0;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'EmployeePunches' AND COLUMN_NAME = 'Latitude')
    ALTER TABLE EmployeePunches ADD Latitude FLOAT NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'EmployeePunches' AND COLUMN_NAME = 'Longitude')
    ALTER TABLE EmployeePunches ADD Longitude FLOAT NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'EmployeePunches' AND COLUMN_NAME = 'DistanceMeters')
    ALTER TABLE EmployeePunches ADD DistanceMeters FLOAT NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'EmployeePunches' AND COLUMN_NAME = 'VerificationStatus')
    ALTER TABLE EmployeePunches ADD VerificationStatus NVARCHAR(50) NULL;

-- 8. Ensure Shifts.LateGraceMinutes
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Shifts' AND COLUMN_NAME = 'LateGraceMinutes')
    ALTER TABLE Shifts ADD LateGraceMinutes INT NOT NULL CONSTRAINT DF_Shifts_LateGraceMinutes DEFAULT 15;

-- 9. Ensure LeaveRequests.IsHalfDay
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveRequests' AND COLUMN_NAME = 'IsHalfDay')
    ALTER TABLE LeaveRequests ADD IsHalfDay BIT NOT NULL CONSTRAINT DF_LeaveRequests_IsHalfDay DEFAULT 0;

-- 10. Ensure CompanySettings.MaxPunchDurationHours & WorkingDaysPerWeek
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'MaxPunchDurationHours')
    ALTER TABLE CompanySettings ADD MaxPunchDurationHours INT NOT NULL CONSTRAINT DF_CompanySettings_MaxPunchDurationHours DEFAULT 16;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'WorkingDaysPerWeek')
    ALTER TABLE CompanySettings ADD WorkingDaysPerWeek DECIMAL(3,1) NOT NULL CONSTRAINT DF_CompanySettings_WorkingDaysPerWeek DEFAULT 5.0;

-- 10b. Ensure PayrollRuns and Payslips have ReductionPercent
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollRuns' AND COLUMN_NAME = 'ReductionPercent')
    ALTER TABLE PayrollRuns ADD ReductionPercent DECIMAL(5,2) NOT NULL CONSTRAINT DF_PayrollRuns_ReductionPercent DEFAULT 0;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Payslips' AND COLUMN_NAME = 'ReductionPercent')
    ALTER TABLE Payslips ADD ReductionPercent DECIMAL(5,2) NOT NULL CONSTRAINT DF_Payslips_ReductionPercent DEFAULT 0;

-- 11. Remove legacy ShiftAssignments table (Shift Roster Matrix removed)
IF OBJECT_ID('ShiftAssignments', 'U') IS NOT NULL
    DROP TABLE ShiftAssignments;

-- 12. Clean up legacy ApprovalRequests with Type = 'Leave' so LeaveRequests is the single source of truth
IF OBJECT_ID('ApprovalRequests', 'U') IS NOT NULL
    DELETE FROM ApprovalRequests WHERE [Type] = 'Leave' OR [Type] = '1';

-- 13. Ensure Holidays.EndDate and PayrollGroups.DeductionPercent columns exist
IF OBJECT_ID('Holidays', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Holidays' AND COLUMN_NAME = 'EndDate')
    ALTER TABLE Holidays ADD EndDate DATE NULL;
IF OBJECT_ID('PayrollGroups', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'PayrollGroups' AND COLUMN_NAME = 'DeductionPercent')
    ALTER TABLE PayrollGroups ADD DeductionPercent DECIMAL(5,2) NOT NULL CONSTRAINT DF_PayrollGroups_DeductionPercent2 DEFAULT 0;

-- 14. Fill in a missing currency (never replace one that was chosen) for CompanySettings and Employees
IF OBJECT_ID('CompanySettings', 'U') IS NOT NULL
BEGIN
    UPDATE CompanySettings 
    SET PayrollCurrency = 'INR' 
    WHERE PayrollCurrency IS NULL OR PayrollCurrency = '';
END
IF OBJECT_ID('Employees', 'U') IS NOT NULL
BEGIN
    UPDATE Employees 
    SET Currency = 'INR' 
    WHERE Currency IS NULL OR Currency = '';

    UPDATE Employees
    SET Gender = 'Other'
    WHERE Gender IN ('PreferNotToSay', 'Prefer not to say', '4');

    UPDATE Employees
    SET MaritalStatus = 'Single'
    WHERE MaritalStatus IN ('Divorced', 'Widowed', '3', '4');
END

-- 15. Clean up obsolete Grade/Level key group and restricted Gender/MaritalStatus options
IF OBJECT_ID('KeyStores', 'U') IS NOT NULL AND OBJECT_ID('KeyGroups', 'U') IS NOT NULL
BEGIN
    DELETE ks
    FROM KeyStores ks
    INNER JOIN KeyGroups kg ON ks.KeyGroupId = kg.Id
    WHERE UPPER(kg.Code) = 'GRADE_LEVEL'
       OR (UPPER(kg.Code) = 'GENDER' AND ks.[Key] NOT IN ('Male', 'Female', 'Other'))
       OR (UPPER(kg.Code) = 'MARITAL_STATUS' AND ks.[Key] NOT IN ('Single', 'Married'));

    DELETE FROM KeyGroups WHERE UPPER(Code) = 'GRADE_LEVEL';
END

-- 16. Payslips remember the leave days and unpaid amount they were calculated with
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Payslips' AND COLUMN_NAME = 'PaidLeaveDays')
    ALTER TABLE Payslips ADD PaidLeaveDays DECIMAL(18,2) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Payslips' AND COLUMN_NAME = 'UnpaidDays')
    ALTER TABLE Payslips ADD UnpaidDays DECIMAL(18,2) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Payslips' AND COLUMN_NAME = 'UnpaidDeduction')
    ALTER TABLE Payslips ADD UnpaidDeduction DECIMAL(18,2) NULL;

-- 17. Leave can be half a day
IF EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveRequests' AND COLUMN_NAME = 'Days' AND DATA_TYPE = 'int')
    ALTER TABLE LeaveRequests ALTER COLUMN Days DECIMAL(18,2) NOT NULL;

-- 18. Office location per company. Companies that existed before this column were all checked against
--     one built-in location, so they keep it until someone changes it in Settings.
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'OfficeLatitude')
BEGIN
    ALTER TABLE CompanySettings ADD OfficeLatitude FLOAT NULL, OfficeLongitude FLOAT NULL, OfficeRadiusMeters INT NULL;
    EXEC(N'UPDATE CompanySettings SET OfficeLatitude = 21.2385574033792, OfficeLongitude = 72.89013466219234;');
END

-- 19. Several week-off rules per shift, leave credit rules, half-day session and leave change history
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Shifts' AND COLUMN_NAME = 'WeekOffRules')
    ALTER TABLE Shifts ADD WeekOffRules NVARCHAR(200) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveTypes' AND COLUMN_NAME = 'CreditFrequency')
    ALTER TABLE LeaveTypes ADD CreditFrequency NVARCHAR(10) NOT NULL CONSTRAINT DF_LeaveTypes_CreditFrequency DEFAULT 'Yearly';
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveTypes' AND COLUMN_NAME = 'CarryForwardMaxDays')
    ALTER TABLE LeaveTypes ADD CarryForwardMaxDays DECIMAL(18,2) NOT NULL CONSTRAINT DF_LeaveTypes_CarryForwardMaxDays DEFAULT 0;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveTypes' AND COLUMN_NAME = 'CarryForwardFromYear')
    ALTER TABLE LeaveTypes ADD CarryForwardFromYear INT NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveTypes' AND COLUMN_NAME = 'MaxBalance')
    ALTER TABLE LeaveTypes ADD MaxBalance DECIMAL(18,2) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveRequests' AND COLUMN_NAME = 'HalfDaySession')
    ALTER TABLE LeaveRequests ADD HalfDaySession NVARCHAR(20) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'LeaveRequests' AND COLUMN_NAME = 'ChangeLog')
    ALTER TABLE LeaveRequests ADD ChangeLog NVARCHAR(MAX) NULL;

-- 20. History of attendance changes made to many days or people at once
IF OBJECT_ID('AttendanceBulkActions', 'U') IS NULL
    CREATE TABLE AttendanceBulkActions (
        Id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
        Action NVARCHAR(20) NOT NULL,
        Reason NVARCHAR(500) NOT NULL,
        FromDate DATE NOT NULL,
        ToDate DATE NOT NULL,
        EmployeeCount INT NOT NULL,
        AppliedCount INT NOT NULL,
        SkippedCount INT NOT NULL,
        DoneByUserId UNIQUEIDENTIFIER NULL,
        DoneBy NVARCHAR(200) NOT NULL,
        Details NVARCHAR(MAX) NOT NULL,
        CreatedAtUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAtUtc DATETIME2 NULL
    );

-- 21. Country, state and city on employee, company and branch addresses. Only empty columns are added: saved addresses are not touched.
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'CountryCode')
    ALTER TABLE Employees ADD CountryCode NVARCHAR(2) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Employees' AND COLUMN_NAME = 'StateCode')
    ALTER TABLE Employees ADD StateCode NVARCHAR(10) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'State')
    ALTER TABLE CompanySettings ADD State NVARCHAR(80) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'CountryCode')
    ALTER TABLE CompanySettings ADD CountryCode NVARCHAR(2) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'CompanySettings' AND COLUMN_NAME = 'StateCode')
    ALTER TABLE CompanySettings ADD StateCode NVARCHAR(10) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Branches' AND COLUMN_NAME = 'City')
    ALTER TABLE Branches ADD City NVARCHAR(80) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Branches' AND COLUMN_NAME = 'State')
    ALTER TABLE Branches ADD State NVARCHAR(80) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Branches' AND COLUMN_NAME = 'StateCode')
    ALTER TABLE Branches ADD StateCode NVARCHAR(10) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Branches' AND COLUMN_NAME = 'Country')
    ALTER TABLE Branches ADD Country NVARCHAR(80) NULL;
IF NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Branches' AND COLUMN_NAME = 'CountryCode')
    ALTER TABLE Branches ADD CountryCode NVARCHAR(2) NULL;

-- 22. Attendance that HR changed directly is history, not a request. Older ones were approved in the moment they were sent.
IF OBJECT_ID('RegularizationRequests', 'U') IS NOT NULL AND NOT EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'RegularizationRequests' AND COLUMN_NAME = 'SetByHr')
BEGIN
    ALTER TABLE RegularizationRequests ADD SetByHr BIT NOT NULL CONSTRAINT DF_RegularizationRequests_SetByHr DEFAULT 0;
    EXEC(N'UPDATE RegularizationRequests SET SetByHr = 1 WHERE Status = ''Approved'' AND DecidedAtUtc IS NOT NULL AND DATEDIFF(SECOND, SubmittedAtUtc, DecidedAtUtc) BETWEEN 0 AND 1;');
END
";
}

using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Enums;

namespace Hrms.Application.Abstractions.Services;

public interface IAuthService
{
    Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default);

    Task<UserDto> GetCurrentUserAsync(Guid userId, CancellationToken ct = default);

    Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default);

    Task<UserDto> UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken ct = default);
}

public sealed record EmailAvailabilityResult(bool Available, string? Message);

public interface IFaceRecognitionService
{
    Task<FaceLoginResponse> FaceLoginAsync(FaceLoginRequest request, CancellationToken ct = default);

    Task<FaceMatchResultDto> VerifyFaceAsync(FaceVerifyRequest request, CancellationToken ct = default);

    Task<FaceEnrollmentStatusDto> GetEnrollmentStatusAsync(Guid? employeeId, CancellationToken ct = default);
}

public interface IEmployeeService
{
    Task<PagedResult<EmployeeListItemDto>> SearchAsync(EmployeeQuery query, CancellationToken ct = default);

    Task<EmployeeDetailDto> GetAsync(Guid id, CancellationToken ct = default);

    Task<EmployeeDetailDto> CreateAsync(CreateEmployeeRequest request, CancellationToken ct = default);

    Task<EmployeeDetailDto> UpdateAsync(Guid id, UpdateEmployeeRequest request, CancellationToken ct = default);

    Task DeleteAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<DepartmentHeadcountDto>> DepartmentHeadcountAsync(CancellationToken ct = default);

    Task UpdatePhotoAsync(Guid id, string photoUrl, CancellationToken ct = default);

    Task<bool> IsEmailAvailableAsync(string email, Guid? excludeEmployeeId = null, CancellationToken ct = default);

    Task<EmailAvailabilityResult> CheckEmailAvailabilityAsync(string email, Guid? excludeEmployeeId = null, CancellationToken ct = default);

    Task<ResendWelcomeEmailResponse> ResendWelcomeEmailAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<ProbationCompletedAlertDto>> CheckAndNotifyCompletedProbationsAsync(DateOnly? asOfDate = null, CancellationToken ct = default);

    Task<EmployeeDetailDto> SetMobilePunchAccessAsync(Guid id, bool allowed, string? reason, CancellationToken ct = default);

    /// <summary>Resolves the employee record linked to the current user (or the first employee).</summary>
    Task<Guid> ResolveEmployeeIdAsync(Guid? explicitEmployeeId, CancellationToken ct = default);
}

public interface INotificationService
{
    Task<IReadOnlyList<NotificationDto>> ListAsync(CancellationToken ct = default);

    Task MarkReadAsync(Guid id, CancellationToken ct = default);

    Task MarkAllReadAsync(CancellationToken ct = default);

    Task ClearAllAsync(CancellationToken ct = default);

    Task DeleteAsync(Guid id, CancellationToken ct = default);

    Task ToggleReadAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<NotificationPreferenceDto>> GetPreferencesAsync(CancellationToken ct = default);

    Task<NotificationPreferenceDto> UpdatePreferenceAsync(string id, bool enabled, CancellationToken ct = default);
}

public interface ILeaveService
{
    Task<IReadOnlyList<LeaveTypeDto>> GetLeaveTypesAsync(CancellationToken ct = default);

    Task<LeaveTypeDto> CreateLeaveTypeAsync(SaveLeaveTypeRequest request, CancellationToken ct = default);

    Task<LeaveTypeDto> UpdateLeaveTypeAsync(Guid id, SaveLeaveTypeRequest request, CancellationToken ct = default);

    Task DeleteLeaveTypeAsync(Guid id, CancellationToken ct = default);

    Task<PagedResult<LeaveRequestDto>> SearchAsync(
        string? search,
        LeaveStatus? status,
        int page,
        int pageSize,
        CancellationToken ct = default,
        string? leaveType = null);

    Task<IReadOnlyList<LeaveRequestDto>> ListForEmployeeAsync(Guid employeeId, CancellationToken ct = default);

    Task<LeaveRequestDto> CreateAsync(CreateLeaveRequest request, CancellationToken ct = default);

    Task<LeaveRequestDto> UpdateAsync(Guid id, UpdateLeaveRequest request, CancellationToken ct = default);

    Task<LeaveRequestDto> DecideAsync(Guid id, bool approved, LeaveDecisionRequest? request, CancellationToken ct = default);

    Task<LeaveDaysDto> CountDaysAsync(Guid? employeeId, DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<LeaveBalanceDto>> GetBalancesAsync(Guid employeeId, CancellationToken ct = default);
    Task<IReadOnlyList<EmployeeLeaveBalanceSummaryDto>> GetAllBalancesAsync(int? year = null, Guid? employeeId = null, CancellationToken ct = default);
    Task<IReadOnlyList<LeaveBalanceDto>> AdjustBalanceAsync(AdjustLeaveBalanceRequest request, CancellationToken ct = default);
    Task<LeaveSummaryDto> GetSummaryAsync(CancellationToken ct = default);
}

public interface IAttendanceService
{
    Task<AttendanceSummaryDto> GetSummaryAsync(CancellationToken ct = default);

    Task<IReadOnlyList<AttendanceRecordDto>> GetForEmployeeMonthAsync(
        Guid employeeId,
        int year,
        int month,
        CancellationToken ct = default);

    Task<IReadOnlyList<AttendanceRecordDto>> GetTodayAsync(CancellationToken ct = default);

    Task<IReadOnlyList<MonthlyMusterDayDto>> GetMusterAsync(Guid employeeId, int year, int month, CancellationToken ct = default);

    Task<IReadOnlyList<RegularizationDto>> GetRegularizationsAsync(CancellationToken ct = default, ApprovalStatus? status = null);

    Task<PagedResult<RegularizationDto>> SearchRegularizationsAsync(
        ApprovalStatus? status, int page, int pageSize, CancellationToken ct = default);

    Task<DailyAttendancePageDto> GetDailyPageAsync(
        DateOnly? date, string? search, string? status, int page, int pageSize, CancellationToken ct = default, bool everyone = false);

    Task<RegularizationDto> CreateRegularizationAsync(CreateRegularizationRequest request, CancellationToken ct = default);

    Task<BulkAttendanceResultDto> ApplyBulkAttendanceAsync(BulkAttendanceRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<BulkAttendanceHistoryDto>> GetBulkAttendanceHistoryAsync(CancellationToken ct = default);

    Task<IReadOnlyList<BulkAttendanceChangeDto>> GetBulkAttendanceChangesAsync(Guid id, CancellationToken ct = default);

    Task<RegularizationDto> DecideRegularizationAsync(Guid id, bool approved, CancellationToken ct = default, string? note = null);

    Task<EmployeePunchDto> RecordPunchAsync(CreatePunchRequest request, CancellationToken ct = default);

    Task<AttendanceRecordDto> RecordManualAttendanceAsync(CreateManualAttendanceRequest request, CancellationToken ct = default);

    Task<EmployeePunchStatusDto> GetPunchStatusAsync(Guid? employeeId, CancellationToken ct = default);

    Task<IReadOnlyList<EmployeePunchDto>> GetTodayPunchesAsync(Guid? employeeId, CancellationToken ct = default);

    Task<TodayAttendanceOverviewDto> GetTodayOverviewAsync(DateOnly? targetDate = null, string? search = null, CancellationToken ct = default);

    Task<IReadOnlyList<EnrolledFaceDto>> GetEnrolledFacesAsync(CancellationToken ct = default);

    Task<FacePunchResultDto> ProcessFacePunchAsync(FacePunchRequest request, CancellationToken ct = default);

    Task<bool> EnrollFaceAsync(Guid employeeId, EnrollFaceRequest request, CancellationToken ct = default);

    Task<bool> RemoveFaceAsync(Guid employeeId, CancellationToken ct = default);
    Task<CentralizedPunchResultDto> ProcessCentralizedPunchAsync(CentralizedPunchRequest request, CancellationToken ct = default);
    Task<DailyAttendanceCloseoutResult> CloseoutDailyAttendanceAsync(DateOnly? targetDate = null, CancellationToken ct = default);
}

public interface IPayrollService
{
    Task<PayrollSummaryDto> GetSummaryAsync(CancellationToken ct = default);

    Task<IReadOnlyList<PayrollRunDto>> GetRunsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<PayslipDto>> GetPayslipsForRunAsync(Guid runId, CancellationToken ct = default);

    Task<IReadOnlyList<PayslipDto>> GetPayslipsForEmployeeAsync(Guid employeeId, CancellationToken ct = default);

    Task<PayrollRunPreviewDto> GetRunPreviewAsync(int month, int year, decimal defaultReductionPercent = 0, CancellationToken ct = default, bool deductUnrecordedDays = false);

    Task<PayrollRunDto> RunPayrollAsync(RunPayrollRequest request, CancellationToken ct = default);

    Task<PayrollRunDto> ReopenRunAsync(Guid runId, string reason, string? actorEmail = null, CancellationToken ct = default);

    Task<PayrollPreflightCheckDto> PreflightCheckAsync(int month, int year, CancellationToken ct = default);

    Task<SendPayslipsResultDto> SendPayslipsAsync(SendPayslipsRequest request, CancellationToken ct = default);

    Task<bool> DeletePayrollRunAsync(Guid runId, CancellationToken ct = default);

    Task<IReadOnlyList<PayrollGroupDto>> GetGroupsAsync(CancellationToken ct = default);

    Task<PayrollGroupDto> CreateGroupAsync(SavePayrollGroupRequest request, CancellationToken ct = default);

    Task<PayrollGroupDto> UpdateGroupAsync(Guid id, SavePayrollGroupRequest request, CancellationToken ct = default);

    Task DeleteGroupAsync(Guid id, CancellationToken ct = default);
}

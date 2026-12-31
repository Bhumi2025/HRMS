using System.Globalization;
using Hrms.Application.Common;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.DTOs;
using Hrms.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Hrms.Api.Controllers;

[ApiController]
[Route("api/attendance")]
[Authorize]
[Tags("Attendance")]
public sealed class AttendanceController : ControllerBase
{
    private readonly IAttendanceService _attendance;

    public AttendanceController(IAttendanceService attendance)
    {
        _attendance = attendance;
    }

    [HttpGet("summary")]
    [ProducesResponseType(typeof(AttendanceSummaryDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AttendanceSummaryDto>> Summary(CancellationToken ct) =>
        Ok(await _attendance.GetSummaryAsync(ct));

    [HttpGet("today")]
    [ProducesResponseType(typeof(IReadOnlyList<AttendanceRecordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AttendanceRecordDto>>> Today(CancellationToken ct) =>
        Ok(await _attendance.GetTodayAsync(ct));

    [HttpGet("employee/{employeeId:guid}")]
    [ProducesResponseType(typeof(IReadOnlyList<AttendanceRecordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AttendanceRecordDto>>> ForEmployee(
        Guid employeeId,
        [FromQuery] int? year,
        [FromQuery] int? month,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return Ok(await _attendance.GetForEmployeeMonthAsync(employeeId, year ?? now.Year, month ?? now.Month, ct));
    }

    [HttpGet("muster/{employeeId:guid}")]
    [ProducesResponseType(typeof(IReadOnlyList<MonthlyMusterDayDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<MonthlyMusterDayDto>>> Muster(
        Guid employeeId,
        [FromQuery] int? year,
        [FromQuery] int? month,
        CancellationToken ct,
        [FromQuery] string? search = null)
    {
        var now = DateTime.UtcNow;
        var days = await _attendance.GetMusterAsync(employeeId, year ?? now.Year, month ?? now.Month, ct);
        return Ok(days.Matching(search,
            d => d.Date.ToString("dddd dd MMMM yyyy", CultureInfo.InvariantCulture),
            d => d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            d => d.Status));
    }

    [HttpGet("regularizations")]
    [ProducesResponseType(typeof(IReadOnlyList<RegularizationDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Regularizations(
        CancellationToken ct,
        [FromQuery] ApprovalStatus? status = null,
        [FromQuery] int? page = null,
        [FromQuery] int pageSize = 10) =>
        page is { } wanted
            ? Ok(await _attendance.SearchRegularizationsAsync(status, wanted, pageSize, ct))
            : Ok(await _attendance.GetRegularizationsAsync(ct, status));

    [HttpPost("regularizations")]
    [ProducesResponseType(typeof(RegularizationDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<RegularizationDto>> CreateRegularization(
        [FromBody] CreateRegularizationRequest request,
        CancellationToken ct)
    {
        var created = await _attendance.CreateRegularizationAsync(request, ct);
        return CreatedAtAction(nameof(Regularizations), created);
    }

    [HttpPost("regularizations/{id:guid}/approve")]
    [Authorize(Policy = "ManagerOrAbove")]
    [ProducesResponseType(typeof(RegularizationDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<RegularizationDto>> ApproveRegularization(Guid id, CancellationToken ct) =>
        Ok(await _attendance.DecideRegularizationAsync(id, true, ct));

    [HttpPost("regularizations/{id:guid}/reject")]
    [Authorize(Policy = "ManagerOrAbove")]
    [ProducesResponseType(typeof(RegularizationDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<RegularizationDto>> RejectRegularization(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RegularizationDecisionRequest? request,
        CancellationToken ct) =>
        Ok(await _attendance.DecideRegularizationAsync(id, false, ct, request?.Note));

    [HttpPost("punch")]
    [Authorize]
    [ProducesResponseType(typeof(EmployeePunchDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EmployeePunchDto>> Punch(
        [FromBody] CreatePunchRequest request,
        CancellationToken ct) =>
        Ok(await _attendance.RecordPunchAsync(request, ct));

    [HttpPost("manual")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(AttendanceRecordDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AttendanceRecordDto>> ManualAttendance(
        [FromBody] CreateManualAttendanceRequest request,
        CancellationToken ct) =>
        Ok(await _attendance.RecordManualAttendanceAsync(request, ct));

    /// <summary>Records a centralized Face-Verified & Geofenced Punch-In / Punch-Out by HR Manager.</summary>
    [HttpPost("centralized-punch")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(CentralizedPunchResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CentralizedPunchResultDto>> CentralizedPunch(
        [FromBody] CentralizedPunchRequest request,
        CancellationToken ct) =>
        Ok(await _attendance.ProcessCentralizedPunchAsync(request, ct));

    [HttpGet("punch/status")]
    [ProducesResponseType(typeof(EmployeePunchStatusDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EmployeePunchStatusDto>> PunchStatus(
        [FromQuery] Guid? employeeId,
        CancellationToken ct) =>
        Ok(await _attendance.GetPunchStatusAsync(employeeId, ct));

    [HttpGet("punches/today")]
    [ProducesResponseType(typeof(IReadOnlyList<EmployeePunchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<EmployeePunchDto>>> TodayPunches(
        [FromQuery] Guid? employeeId,
        CancellationToken ct) =>
        Ok(await _attendance.GetTodayPunchesAsync(employeeId, ct));

    [HttpGet("overview/today")]
    [Authorize(Policy = "ManagerOrAbove")]
    [ProducesResponseType(typeof(TodayAttendanceOverviewDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TodayAttendanceOverviewDto>> TodayOverview(
        [FromQuery] DateOnly? date,
        [FromQuery] string? search,
        CancellationToken ct) =>
        Ok(await _attendance.GetTodayOverviewAsync(date, search, ct));

    /// <summary>One page of the daily punch log, with search and status filter.</summary>
    [HttpGet("daily")]
    [Authorize(Policy = "ManagerOrAbove")]
    [ProducesResponseType(typeof(DailyAttendancePageDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DailyAttendancePageDto>> Daily(
        CancellationToken ct,
        [FromQuery] DateOnly? date = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] bool everyone = false) =>
        Ok(await _attendance.GetDailyPageAsync(date, search, status, page, pageSize, ct, everyone));

    /// <summary>Lists enrolled employee face descriptors for real-time Kiosk matching.</summary>
    [HttpGet("enrolled-faces")]
    [ProducesResponseType(typeof(IReadOnlyList<EnrolledFaceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<EnrolledFaceDto>>> GetEnrolledFaces(CancellationToken ct, [FromQuery] string? search = null) =>
        Ok((await _attendance.GetEnrolledFacesAsync(ct)).Matching(search, f => f.FullName, f => f.EmployeeCode, f => f.Department));

    /// <summary>Submits a face recognition punch from an HR-unlocked kiosk or QR terminal.</summary>
    [HttpPost("face-punch")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(FacePunchResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FacePunchResultDto>> FacePunch(
        [FromBody] FacePunchRequest request,
        CancellationToken ct) =>
        Ok(await _attendance.ProcessFacePunchAsync(request, ct));

    /// <summary>Enrolls face biometric descriptor for an employee.</summary>
    [HttpPost("employees/{id:guid}/enroll-face")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> EnrollFace(
        Guid id,
        [FromBody] EnrollFaceRequest request,
        CancellationToken ct)
    {
        await _attendance.EnrollFaceAsync(id, request, ct);
        return Ok(new { message = "Face enrolled successfully." });
    }

    /// <summary>Removes enrolled face biometric descriptor for an employee.</summary>
    [HttpDelete("employees/{id:guid}/enroll-face")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveFace(
        Guid id,
        CancellationToken ct)
    {
        await _attendance.RemoveFaceAsync(id, ct);
        return Ok(new { message = "Face biometric removed successfully." });
    }

    // ── Monthly muster: one change for many days and people ──
    [HttpPost("bulk")]
    [Authorize(Policy = "HrAdmin")]
    public async Task<ActionResult<BulkAttendanceResultDto>> ApplyBulk([FromBody] BulkAttendanceRequest request, CancellationToken ct) =>
        Ok(await _attendance.ApplyBulkAttendanceAsync(request, ct));

    [HttpGet("bulk/history")]
    [Authorize(Policy = "HrAdmin")]
    public async Task<ActionResult<IReadOnlyList<BulkAttendanceHistoryDto>>> BulkHistory(CancellationToken ct) =>
        Ok(await _attendance.GetBulkAttendanceHistoryAsync(ct));

    [HttpGet("bulk/history/{id:guid}")]
    [Authorize(Policy = "HrAdmin")]
    public async Task<ActionResult<IReadOnlyList<BulkAttendanceChangeDto>>> BulkChanges(Guid id, CancellationToken ct) =>
        Ok(await _attendance.GetBulkAttendanceChangesAsync(id, ct));
}

using Hrms.Api.Services;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrms.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize]
[Tags("Reports")]
public sealed class ReportsController : ControllerBase
{
    private readonly IReportService _reports;

    public ReportsController(IReportService reports)
    {
        _reports = reports;
    }

    [HttpGet("payroll")]
    [ProducesResponseType(typeof(IReadOnlyList<PayrollReportRowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PayrollReportRowDto>>> Payroll(CancellationToken ct) =>
        Ok(await _reports.PayrollAsync(ct));

    [HttpGet("payroll-detail")]
    [Paged]
    [ProducesResponseType(typeof(IReadOnlyList<PayrollDetailReportRowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PayrollDetailReportRowDto>>> PayrollDetail(
        [FromQuery] int? month,
        [FromQuery] int? year,
        [FromQuery] Guid? departmentId,
        [FromQuery] Guid? employeeId,
        CancellationToken ct) =>
        Ok(await _reports.PayrollDetailAsync(month, year, departmentId, employeeId, ct));

    [HttpGet("attendance")]
    [Paged]
    [ProducesResponseType(typeof(IReadOnlyList<AttendanceReportRowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AttendanceReportRowDto>>> Attendance(
        [FromQuery] int? year,
        [FromQuery] int? month,
        [FromQuery] Guid? employeeId,
        CancellationToken ct) =>
        Ok(await _reports.AttendanceAsync(year, month, ct, employeeId));

    [HttpGet("leave")]
    [Paged]
    [ProducesResponseType(typeof(IReadOnlyList<LeaveReportRowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<LeaveReportRowDto>>> Leave(
        [FromQuery] int? year,
        [FromQuery] Guid? employeeId,
        CancellationToken ct) =>
        Ok(await _reports.LeaveAsync(ct, year, employeeId));

    [HttpGet("overtime")]
    [Paged]
    [ProducesResponseType(typeof(IReadOnlyList<OvertimeReportRowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<OvertimeReportRowDto>>> Overtime(CancellationToken ct) =>
        Ok(await _reports.OvertimeAsync(ct));

    [HttpGet("daily-punches")]
    [Paged]
    [ProducesResponseType(typeof(IReadOnlyList<DailyPunchReportRowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DailyPunchReportRowDto>>> DailyPunches(
        [FromQuery] DateOnly? date,
        [FromQuery] Guid? employeeId,
        CancellationToken ct) =>
        Ok(await _reports.DailyPunchesAsync(date, employeeId, ct));

    [HttpGet("muster")]
    [Paged]
    [ProducesResponseType(typeof(IReadOnlyList<MusterReportRowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<MusterReportRowDto>>> Muster(
        [FromQuery] int? year,
        [FromQuery] int? month,
        [FromQuery] Guid? employeeId,
        [FromQuery] Guid? departmentId,
        CancellationToken ct) =>
        Ok(await _reports.MusterSummaryAsync(year, month, employeeId, departmentId, ct));
}

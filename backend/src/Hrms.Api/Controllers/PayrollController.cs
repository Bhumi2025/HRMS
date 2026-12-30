using Hrms.Api.Services;
using Hrms.Application.Common;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrms.Api.Controllers;

[ApiController]
[Route("api/payroll")]
[Authorize]
[Tags("Payroll")]
public sealed class PayrollController : ControllerBase
{
    private readonly IPayrollService _payroll;
    private readonly IEmployeeService _employees;

    public PayrollController(IPayrollService payroll, IEmployeeService employees)
    {
        _payroll = payroll;
        _employees = employees;
    }

    [HttpGet("summary")]
    [ProducesResponseType(typeof(PayrollSummaryDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PayrollSummaryDto>> Summary(CancellationToken ct) =>
        Ok(await _payroll.GetSummaryAsync(ct));

    [HttpGet("runs")]
    [ProducesResponseType(typeof(IReadOnlyList<PayrollRunDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PayrollRunDto>>> Runs(CancellationToken ct) =>
        Ok(await _payroll.GetRunsAsync(ct));

    [HttpGet("runs/{runId:guid}/payslips")]
    [Paged]
    [ProducesResponseType(typeof(IReadOnlyList<PayslipDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PayslipDto>>> RunPayslips(
        Guid runId, CancellationToken ct, [FromQuery] string? search = null, [FromQuery] string? department = null) =>
        Ok((await _payroll.GetPayslipsForRunAsync(runId, ct))
            .Where(p => string.IsNullOrEmpty(department) || p.Department == department).ToList()
            .Matching(search, p => p.EmployeeName, p => p.EmployeeCode, p => p.Department, p => p.Designation));

    [HttpGet("employees/{employeeId:guid}/payslips")]
    [ProducesResponseType(typeof(IReadOnlyList<PayslipDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PayslipDto>>> EmployeePayslips(Guid employeeId, CancellationToken ct) =>
        Ok(await _payroll.GetPayslipsForEmployeeAsync(employeeId, ct));

    /// <summary>Payslips for the signed-in employee (or the first employee when unlinked).</summary>
    [HttpGet("me/payslips")]
    [ProducesResponseType(typeof(IReadOnlyList<PayslipDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PayslipDto>>> MyPayslips(
        [FromQuery] Guid? employeeId,
        CancellationToken ct)
    {
        var id = await _employees.ResolveEmployeeIdAsync(employeeId, ct);
        return Ok(await _payroll.GetPayslipsForEmployeeAsync(id, ct));
    }

    /// <summary>Checks for any unresolved pending leaves before running payroll.</summary>
    [HttpGet("preflight-check")]
    [ProducesResponseType(typeof(PayrollPreflightCheckDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PayrollPreflightCheckDto>> PreflightCheck(
        [FromQuery] int month,
        [FromQuery] int year,
        CancellationToken ct) =>
        Ok(await _payroll.PreflightCheckAsync(month, year, ct));

    /// <summary>Sends payslips to selected employees via registered email.</summary>
    [HttpPost("send-payslips")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(SendPayslipsResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SendPayslipsResultDto>> SendPayslips(
        [FromBody] SendPayslipsRequest request,
        CancellationToken ct) =>
        Ok(await _payroll.SendPayslipsAsync(request, ct));

    /// <summary>Returns editable employee payroll breakdown before finalizing a monthly run.</summary>
    [HttpGet("run-preview")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(PayrollRunPreviewDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PayrollRunPreviewDto>> RunPreview(
        [FromQuery] int month,
        [FromQuery] int year,
        [FromQuery] decimal reductionPercent = 0,
        [FromQuery] bool deductUnrecordedDays = false,
        [FromQuery] string? search = null,
        [FromQuery] string? department = null,
        [FromQuery] int? page = null,
        [FromQuery] int pageSize = 10,
        CancellationToken ct = default)
    {
        var preview = await _payroll.GetRunPreviewAsync(month, year, reductionPercent, ct, deductUnrecordedDays);
        IReadOnlyList<PayrollRunPreviewRowDto> rows = preview.Rows
            .Where(r => string.IsNullOrEmpty(department) || r.Department == department).ToList()
            .Matching(search, r => r.EmployeeName, r => r.EmployeeCode, r => r.Department, r => r.JobTitle);
        var (safePage, safeSize) = Paging.Normalise(page ?? 1, pageSize);
        return Ok(preview with
        {
            Rows = page is null ? rows : rows.ToPage(safePage, safeSize).Items,
            Total = rows.Count,
            // The month's totals stay the same whatever is searched or filtered.
            TotalGross = preview.Rows.Sum(r => r.NetSalary + r.TotalDeductions),
            TotalDeductions = preview.Rows.Sum(r => r.TotalDeductions),
            TotalNet = preview.Rows.Sum(r => r.NetSalary),
        });
    }

    /// <summary>Processes payroll for a month. Fails with 409 if that period already exists.</summary>
    [HttpPost("run")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(PayrollRunDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PayrollRunDto>> Run(
        [FromBody] RunPayrollRequest request,
        CancellationToken ct)
    {
        var run = await _payroll.RunPayrollAsync(request, ct);
        return CreatedAtAction(nameof(Runs), run);
    }

    [HttpPost("runs/{runId:guid}/reopen")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(PayrollRunDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PayrollRunDto>> Reopen(
        Guid runId,
        [FromBody] ReopenPayrollRunRequest request,
        CancellationToken ct) =>
        Ok(await _payroll.ReopenRunAsync(runId, request.Reason, User?.Identity?.Name, ct));

    [HttpDelete("runs/{runId:guid}")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteRun(Guid runId, CancellationToken ct)
    {
        var deleted = await _payroll.DeletePayrollRunAsync(runId, ct);
        return deleted ? NoContent() : NotFound();
    }

    // ── Payroll Groups ──
    [HttpGet("groups")]
    [ProducesResponseType(typeof(IReadOnlyList<PayrollGroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PayrollGroupDto>>> Groups(CancellationToken ct) =>
        Ok(await _payroll.GetGroupsAsync(ct));

    [HttpPost("groups")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(PayrollGroupDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<PayrollGroupDto>> CreateGroup(
        [FromBody] SavePayrollGroupRequest request,
        CancellationToken ct)
    {
        var created = await _payroll.CreateGroupAsync(request, ct);
        return CreatedAtAction(nameof(Groups), created);
    }

    [HttpPut("groups/{id:guid}")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(typeof(PayrollGroupDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PayrollGroupDto>> UpdateGroup(
        Guid id,
        [FromBody] SavePayrollGroupRequest request,
        CancellationToken ct) =>
        Ok(await _payroll.UpdateGroupAsync(id, request, ct));

    [HttpDelete("groups/{id:guid}")]
    [Authorize(Policy = "HrAdmin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteGroup(Guid id, CancellationToken ct)
    {
        await _payroll.DeleteGroupAsync(id, ct);
        return NoContent();
    }
}

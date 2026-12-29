using Hrms.Domain.Common;
using Hrms.Domain.Enums;

namespace Hrms.Domain.Entities;

public class LeaveRequest : BaseEntity
{
    public Guid EmployeeId { get; set; }

    public Employee? Employee { get; set; }

    public Guid LeaveTypeId { get; set; }

    public LeaveType? LeaveType { get; set; }

    public DateOnly FromDate { get; set; }

    public DateOnly ToDate { get; set; }

    /// <summary>Working days taken; 0.5 for a half day.</summary>
    public decimal Days { get; set; }
    public bool IsHalfDay { get; set; }

    /// <summary>"FirstHalf" or "SecondHalf"; null for full days and for half days saved before this existed.</summary>
    public string? HalfDaySession { get; set; }

    /// <summary>What was changed after the request was made, newest last.</summary>
    public string? ChangeLog { get; set; }

    public string Reason { get; set; } = string.Empty;

    public LeaveStatus Status { get; set; } = LeaveStatus.Pending;

    public DateTime SubmittedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? DecidedAtUtc { get; set; }

    public Guid? DecidedByUserId { get; set; }

    public User? DecidedByUser { get; set; }

    public string? DecisionNote { get; set; }
}

public class LeaveBalanceAdjustment : BaseEntity
{
    public Guid EmployeeId { get; set; }

    public Employee? Employee { get; set; }

    public Guid LeaveTypeId { get; set; }

    public LeaveType? LeaveType { get; set; }

    public int Year { get; set; }

    public int Days { get; set; }

    public string Reason { get; set; } = string.Empty;

    public Guid? AdjustedByUserId { get; set; }
}

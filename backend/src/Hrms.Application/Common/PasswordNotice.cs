using Hrms.Domain.Entities;

namespace Hrms.Application.Common;

/// <summary>Tells the company's admins and HR that somebody's password changed. The password is never part of it.</summary>
public static class PasswordNotice
{
    public static IEnumerable<Notification> For(IEnumerable<User> users, string name, string? employeeCode, string how)
    {
        var who = string.IsNullOrWhiteSpace(employeeCode) ? name : $"{name} (ID: {employeeCode})";
        var message = $"{who}: {how} on {DateTime.UtcNow:MMM d, yyyy 'at' hh:mm tt} UTC. If this was not expected, contact them.";
        return users
            .Where(u => u.IsActive && u.Role?.Code is "CompanyAdmin" or "HrManager")
            .Select(u => new Notification
            {
                UserId = u.Id,
                IconKey = "lock",
                Title = "Employee Password Changed",
                Message = message.Length > 490 ? message[..490] : message,
                TimeLabel = "Security Alert",
            });
    }
}

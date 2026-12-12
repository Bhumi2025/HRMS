using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Services;
using Hrms.Application.Common;
using Hrms.Application.DTOs;
using Hrms.Domain.Entities;

namespace Hrms.Application.Services;

public sealed class AnnouncementService : IAnnouncementService
{
    public const int DefaultExpiryDays = 14;

    private readonly IUnitOfWork _uow;

    public AnnouncementService(IUnitOfWork uow)
    {
        _uow = uow;
    }

    public async Task<IReadOnlyList<AnnouncementDto>> ListAsync(CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var items = await _uow.Announcements.ToListAsync(
            _uow.Announcements.Query()
                .Where(a => a.IsActive)
                .OrderByDescending(a => a.PublishedAtUtc),
            ct);

        return items
            .OrderBy(a => IsAnnouncementExpired(a, nowUtc) ? 1 : 0)
            .ThenByDescending(a => a.PublishedAtUtc)
            .Select(a => ToDto(a, nowUtc))
            .ToList();
    }

    public async Task<AnnouncementDto> CreateAsync(SaveAnnouncementRequest request, CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var announcement = new Announcement
        {
            Title = request.Title.Trim(),
            Message = request.Message.Trim(),
            Tag = request.Tag.Trim(),
            Severity = request.Severity,
            PublishedAtUtc = nowUtc,
            ExpiresAtUtc = ResolveExpiryUtc(request.ExpiresAtUtc, request.NeverExpire, nowUtc),
        };

        await _uow.Announcements.AddAsync(announcement, ct);
        await _uow.SaveChangesAsync(ct);
        return ToDto(announcement, DateTime.UtcNow);
    }

    public async Task<AnnouncementDto> UpdateAsync(Guid id, SaveAnnouncementRequest request, CancellationToken ct = default)
    {
        var announcement = await _uow.Announcements.GetByIdAsync(id, ct)
                           ?? throw NotFoundException.For("Announcement", id);

        announcement.Title = request.Title.Trim();
        announcement.Message = request.Message.Trim();
        announcement.Tag = request.Tag.Trim();
        announcement.Severity = request.Severity;
        announcement.ExpiresAtUtc = request.NeverExpire
            ? null
            : request.ExpiresAtUtc.HasValue
                ? NormalizeExpiryUtc(request.ExpiresAtUtc.Value)
                : (announcement.ExpiresAtUtc ?? announcement.PublishedAtUtc.AddDays(DefaultExpiryDays));

        _uow.Announcements.Update(announcement);
        await _uow.SaveChangesAsync(ct);
        return ToDto(announcement, DateTime.UtcNow);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var announcement = await _uow.Announcements.GetByIdAsync(id, ct)
                           ?? throw NotFoundException.For("Announcement", id);

        _uow.Announcements.Remove(announcement);
        await _uow.SaveChangesAsync(ct);
    }

    private static DateTime? ResolveExpiryUtc(DateTime? requestedExpiryUtc, bool neverExpire, DateTime baseUtc)
    {
        if (neverExpire) return null;
        if (requestedExpiryUtc.HasValue) return NormalizeExpiryUtc(requestedExpiryUtc.Value);
        return baseUtc.AddDays(DefaultExpiryDays);
    }

    private static DateTime NormalizeExpiryUtc(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Utc
            ? value
            : value.Kind == DateTimeKind.Local
                ? value.ToUniversalTime()
                : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return utc.TimeOfDay == TimeSpan.Zero
            ? utc.Date.AddHours(23).AddMinutes(59).AddSeconds(59)
            : utc;
    }

    private static bool IsAnnouncementExpired(Announcement a, DateTime nowUtc) =>
        a.ExpiresAtUtc.HasValue && a.ExpiresAtUtc.Value <= nowUtc;

    private static AnnouncementDto ToDto(Announcement a, DateTime nowUtc) => new(
        a.Id,
        a.Title,
        a.Message,
        a.Tag,
        a.Severity.ToString(),
        a.PublishedAtUtc,
        Formatting.Relative(a.PublishedAtUtc),
        a.IsActive,
        a.ExpiresAtUtc,
        IsAnnouncementExpired(a, nowUtc));
}

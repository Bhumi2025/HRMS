namespace Hrms.Application.Common;

/// <summary>A page of results plus the total count for pagination controls.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling((double)Total / PageSize);

    public static PagedResult<T> Empty(int page, int pageSize) => new(Array.Empty<T>(), 0, page, pageSize);
}

/// <summary>Normalised query-string paging values.</summary>
public static class Paging
{
    /// <summary>One page of a list that is already in memory.</summary>
    public static PagedResult<T> ToPage<T>(this IReadOnlyList<T> all, int page, int pageSize) =>
        new(all.Skip((int)Math.Min((page - 1L) * pageSize, int.MaxValue)).Take(pageSize).ToList(), all.Count, page, pageSize);

    public static (int Page, int PageSize) Normalise(int page, int pageSize, int maxPageSize = 500)
    {
        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 10 : Math.Min(pageSize, maxPageSize);
        return (safePage, safeSize);
    }
}

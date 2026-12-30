using System.Collections;
using Hrms.Application.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Hrms.Api.Services;

/// <summary>
/// Lets a list endpoint be read one page at a time. With <c>?page=1&amp;pageSize=8</c> the answer is a
/// <see cref="PagedResult{T}"/>; without <c>page</c> it stays the full list, which exports and dropdowns need.
/// Use it for lists the server has to work out in memory. Tables that grow without limit page in SQL instead.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PagedAttribute : ResultFilterAttribute
{
    public override void OnResultExecuting(ResultExecutingContext context)
    {
        var query = context.HttpContext.Request.Query;
        if (!query.ContainsKey("page") || context.Result is not ObjectResult { Value: IEnumerable rows and not string } result) return;

        var (page, pageSize) = Paging.Normalise(Number(query["page"]), Number(query["pageSize"]));
        var all = rows.Cast<object>().ToList();
        result.Value = all.ToPage(page, pageSize);
        result.DeclaredType = null;
    }

    private static int Number(string? text) => int.TryParse(text, out var number) ? number : 0;
}

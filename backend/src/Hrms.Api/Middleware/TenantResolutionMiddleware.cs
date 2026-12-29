using System.Security.Claims;
using Hrms.Application.Abstractions.Tenancy;
using Hrms.Domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace Hrms.Api.Middleware;

/// <summary>
/// Establishes the tenant database for the current request from the validated
/// <c>companyId</c> claim. The database is never taken from the request body or headers —
/// the claim is resolved against the trusted master registry. Anonymous requests (login,
/// activation) resolve their own tenant inside the relevant service.
/// </summary>
public sealed class TenantResolutionMiddleware
{
    private readonly RequestDelegate _next;

    public TenantResolutionMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        ITenantResolutionService resolver,
        ITenantContext tenantContext)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var isSuperAdmin = context.User.IsInRole("Super Admin") || context.User.IsInRole("SuperAdmin");

            // Platform administrators exist only in the platform's own company. A role with that name in any
            // other company must never open the rest.
            if (isSuperAdmin && Guid.TryParse(context.User.FindFirstValue("companyId"), out var homeId))
            {
                var home = await resolver.ResolveByIdAsync(homeId, context.RequestAborted);
                if (home is not { IsDefault: true })
                {
                    await WriteProblemAsync(context, StatusCodes.Status401Unauthorized, "Your session is not valid. Please sign in again.");
                    return;
                }
            }

            ResolvedTenant? tenant = null;

            // Only Super Admins are permitted to switch company database contexts dynamically via headers,
            // but self account actions under /api/auth (change password, me, profile) must stay in the user's home/default context
            if (isSuperAdmin && !context.Request.Path.StartsWithSegments("/api/auth"))
            {
                if (context.Request.Headers.TryGetValue("X-Company-Id", out var companyIdHeader) &&
                    Guid.TryParse(companyIdHeader.ToString(), out var requestedCompanyId))
                {
                    tenant = await resolver.ResolveByIdAsync(requestedCompanyId, context.RequestAborted);
                }
                else if (context.Request.Headers.TryGetValue("X-Company-Code", out var companyCodeHeader) &&
                         !string.IsNullOrWhiteSpace(companyCodeHeader))
                {
                    tenant = await resolver.ResolveByCodeAsync(companyCodeHeader.ToString(), context.RequestAborted);
                }
            }

            // For regular users (HR Manager, Company Admin, Manager, Employee), resolve strictly from the signed JWT claim
            if (tenant is null)
            {
                var claim = context.User.FindFirstValue("companyId");

                tenant = Guid.TryParse(claim, out var companyId)
                    ? await resolver.ResolveByIdAsync(companyId, context.RequestAborted)
                    : await resolver.ResolveDefaultAsync(context.RequestAborted);
            }

            if (tenant is null)
            {
                await WriteProblemAsync(context, StatusCodes.Status401Unauthorized, "Your session is not linked to a valid company.");
                return;
            }

            if (tenant.Status == CompanyStatus.Suspended && !isSuperAdmin)
            {
                await WriteProblemAsync(context, StatusCodes.Status403Forbidden, "This company has been suspended.", "COMPANY_SUSPENDED");
                return;
            }

            tenantContext.Set(tenant);
        }
        else if (context.Request.Headers.TryGetValue("X-Company-Code", out var companyCodeHeader) && !string.IsNullOrWhiteSpace(companyCodeHeader))
        {
            var tenant = await resolver.ResolveByCodeAsync(companyCodeHeader.ToString(), context.RequestAborted);
            if (tenant is not null)
            {
                if (tenant.Status == CompanyStatus.Suspended)
                {
                    await WriteProblemAsync(context, StatusCodes.Status403Forbidden, "This company has been suspended.", "COMPANY_SUSPENDED");
                    return;
                }
                tenantContext.Set(tenant);
            }
        }

        await _next(context);
    }

    private static async Task WriteProblemAsync(HttpContext context, int status, string title, string? errorCode = null)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json";

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Type = $"https://httpstatuses.io/{status}",
            Instance = context.Request.Path,
        };
        if (!string.IsNullOrEmpty(errorCode))
        {
            problem.Extensions["errorCode"] = errorCode;
        }

        await context.Response.WriteAsJsonAsync(problem);
    }
}

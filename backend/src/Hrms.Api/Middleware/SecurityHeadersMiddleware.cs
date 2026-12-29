namespace Hrms.Api.Middleware;

/// <summary>Adds the browser protections every API reply should carry, including error replies.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        // Set just before sending, because the error handler clears headers that were added earlier.
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";

            // Swagger is a page of its own, and stored files may be previewed inside the app.
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                if (!context.Request.Path.StartsWithSegments("/api/files"))
                {
                    headers["X-Frame-Options"] = "DENY";
                    headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
                }

                // Salaries and personal details must not stay in a shared computer's browser cache.
                if (string.IsNullOrEmpty(headers.CacheControl)) headers.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });
        return next(context);
    }
}

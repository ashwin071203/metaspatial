using FluentValidation;
using Metaspatial.Application.Abstractions;
using Metaspatial.Domain.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Api.Security;

/// <summary>Maps known exceptions to RFC 7807 problem responses without leaking internals.</summary>
public sealed class ProblemExceptionHandler(IProblemDetailsService problems, ILogger<ProblemExceptionHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception ex, CancellationToken ct)
    {
        var (status, title, errors) = ex switch
        {
            ValidationException v => (400, "Validation failed.",
                v.Errors.GroupBy(e => e.PropertyName).ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray())),
            NotFoundException n => (404, n.Message, null),
            ForbiddenException f => (403, f.Message, null),
            Domain.Proposals.ApprovalNotAllowedException a => (403, a.Message, null),
            ConflictException c => (409, c.Message, null),
            Application.Intelligence.MlUnavailableException m => (503, m.Message, null),
            Application.Intelligence.MlRejectedException r => (422, r.Message, new Dictionary<string, string[]> { ["model"] = r.Problems.ToArray() }),
            DomainException d => (422, d.Message, null),
            DbUpdateConcurrencyException => (409, "The record was changed by someone else. Refresh and try again.", null),
            BadHttpRequestException b => (b.StatusCode, "Malformed request.", null),
            _ => (500, "An unexpected error occurred.", (Dictionary<string, string[]>?)null),
        };

        if (status >= 500) log.LogError(ex, "Unhandled exception for {Method} {Path}", http.Request.Method, http.Request.Path);

        http.Response.StatusCode = status;
        var details = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = status, Title = title };
        if (errors is not null) details.Extensions["errors"] = errors;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = details, Exception = ex });
    }
}

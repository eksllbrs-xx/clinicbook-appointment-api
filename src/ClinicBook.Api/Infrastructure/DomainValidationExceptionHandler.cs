using ClinicBook.Domain.Errors;
using Microsoft.AspNetCore.Diagnostics;

namespace ClinicBook.Api.Infrastructure;

/// <summary>
/// Turns a broken business rule thrown by the domain into a 400 validation ProblemDetails,
/// in the same shape as input-validation errors, so clients handle both the same way.
/// </summary>
internal sealed class DomainValidationExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not DomainValidationException domain)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new HttpValidationProblemDetails(domain.Errors.ToDictionary())
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "One or more business rules were violated.",
            },
        });
    }
}

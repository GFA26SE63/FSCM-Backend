using FSCM.API.Errors;
using FSCM.Application.Features.Identity;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "IdentityExceptionHandler.TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)")]
public sealed class IdentityExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new IdentityExceptionHandler(writer);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-IDENTITY-01", "invalid_credentials", 401)]
    [InlineData("HTTP-IDENTITY-02", "account_locked", 423)]
    [InlineData("HTTP-IDENTITY-03", "rate_limited", 429)]
    [InlineData("HTTP-IDENTITY-04", "retailer_activation_required", 409)]
    [InlineData("HTTP-IDENTITY-05", "email_delivery_failed", 503)]
    [InlineData("HTTP-IDENTITY-06", "forbidden", 403)]
    [InlineData("HTTP-IDENTITY-07", "not_found", 404)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-IDENTITY-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new IdentityOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-IDENTITY-08"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new IdentityOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 400);
    }

    [Fact, Trait("CaseId", "HTTP-IDENTITY-09"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-IDENTITY-10"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new IdentityOperationException("invalid_credentials", "Unsupported response format"), "invalid_credentials", 401, writerResult: false);
    }

}

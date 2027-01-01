using FSCM.API.Errors;
using FSCM.Application.Features.Refunds;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "RefundExceptionHandler.TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)")]
public sealed class RefundExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new RefundExceptionHandler(writer, NullLogger<RefundExceptionHandler>.Instance);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-REFUND-01", "validation_error", 400)]
    [InlineData("HTTP-REFUND-02", "not_found", 404)]
    [InlineData("HTTP-REFUND-03", "forbidden", 403)]
    [InlineData("HTTP-REFUND-04", "conflict", 409)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-REFUND-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new RefundOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-REFUND-05"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new RefundOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 500);
    }

    [Fact, Trait("CaseId", "HTTP-REFUND-06"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-REFUND-07"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new RefundOperationException("validation_error", "Write failure"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-REFUND-08"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new RefundOperationException("validation_error", "Unsupported response format"), "validation_error", 400, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-REFUND-09"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new RefundOperationException("validation_error", ""), "validation_error", 400);
    }

    [Fact, Trait("CaseId", "HTTP-REFUND-11"), Trait("Classification", "A")]
    public async Task Cancellation_during_problem_writing_propagates_the_original_token_without_retry()
    {
        await ExceptionHandlerFixture.WriterCancellation(Handler, new RefundOperationException("validation_error", "Request disconnected"), 400);
    }

}

using FSCM.API.Errors;
using FSCM.Application.Features.Quotes;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "QuoteExceptionHandler.TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)")]
public sealed class QuoteExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new QuoteExceptionHandler(writer);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-QUOTE-01", "not_found", 404)]
    [InlineData("HTTP-QUOTE-02", "forbidden", 403)]
    [InlineData("HTTP-QUOTE-03", "conflict", 409)]
    [InlineData("HTTP-QUOTE-04", "validation_error", 400)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-QUOTE-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new QuoteOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-QUOTE-05"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new QuoteOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 400);
    }

    [Fact, Trait("CaseId", "HTTP-QUOTE-06"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-QUOTE-07"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new QuoteOperationException("not_found", "Write failure"), 404);
    }

    [Fact, Trait("CaseId", "HTTP-QUOTE-08"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new QuoteOperationException("not_found", "Unsupported response format"), "not_found", 404, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-QUOTE-09"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new QuoteOperationException("not_found", ""), "not_found", 404);
    }

    [Fact, Trait("CaseId", "HTTP-QUOTE-11"), Trait("Classification", "A")]
    public async Task Cancellation_during_problem_writing_propagates_the_original_token_without_retry()
    {
        await ExceptionHandlerFixture.WriterCancellation(Handler, new QuoteOperationException("not_found", "Request disconnected"), 404);
    }

}

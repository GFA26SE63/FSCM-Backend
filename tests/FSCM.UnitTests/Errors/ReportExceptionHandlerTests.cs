using FSCM.API.Errors;
using FSCM.Application.Features.Reports;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "ReportExceptionHandler.TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)")]
public sealed class ReportExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new ReportExceptionHandler(writer, NullLogger<ReportExceptionHandler>.Instance);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-REPORT-01", "validation_error", 400)]
    [InlineData("HTTP-REPORT-02", "forbidden", 403)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-REPORT-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new ReportOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-REPORT-03"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ReportOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 500);
    }

    [Fact, Trait("CaseId", "HTTP-REPORT-04"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-REPORT-05"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new ReportOperationException("validation_error", "Write failure"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-REPORT-06"), Trait("Classification", "A")]
    public async Task A_different_domain_exception_with_the_same_code_is_declined()
    {
        await ExceptionHandlerFixture.Decline(Handler, new FSCM.Application.Features.Inventory.InventoryOperationException("validation_error", "Wrong domain"));
    }

    [Fact, Trait("CaseId", "HTTP-REPORT-07"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ReportOperationException("validation_error", "Unsupported response format"), "validation_error", 400, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-REPORT-08"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ReportOperationException("validation_error", ""), "validation_error", 400);
    }

    [Fact, Trait("CaseId", "HTTP-REPORT-11"), Trait("Classification", "A")]
    public async Task Cancellation_during_problem_writing_propagates_the_original_token_without_retry()
    {
        await ExceptionHandlerFixture.WriterCancellation(Handler, new ReportOperationException("validation_error", "Request disconnected"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-REPORT-10"), Trait("Classification", "B")]
    public async Task An_absent_exception_is_declined_without_writing_a_problem()
    {
        await ExceptionHandlerFixture.Decline(Handler, null);
    }

}

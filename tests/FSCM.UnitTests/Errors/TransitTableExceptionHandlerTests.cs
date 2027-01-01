using FSCM.API.Errors;
using FSCM.Application.Features.TransitTables;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "TransitTableExceptionHandler.TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)")]
public sealed class TransitTableExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new TransitTableExceptionHandler(writer, NullLogger<TransitTableExceptionHandler>.Instance);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-TRANSIT-TABLE-01", "validation_error", 400)]
    [InlineData("HTTP-TRANSIT-TABLE-02", "not_found", 404)]
    [InlineData("HTTP-TRANSIT-TABLE-03", "conflict", 409)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-TRANSIT-TABLE-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new TransitTableOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-TRANSIT-TABLE-04"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new TransitTableOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 500);
    }

    [Fact, Trait("CaseId", "HTTP-TRANSIT-TABLE-05"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-TRANSIT-TABLE-06"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new TransitTableOperationException("validation_error", "Write failure"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-TRANSIT-TABLE-07"), Trait("Classification", "A")]
    public async Task A_different_domain_exception_with_the_same_code_is_declined()
    {
        await ExceptionHandlerFixture.Decline(Handler, new FSCM.Application.Features.Inventory.InventoryOperationException("validation_error", "Wrong domain"));
    }

    [Fact, Trait("CaseId", "HTTP-TRANSIT-TABLE-08"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new TransitTableOperationException("validation_error", "Unsupported response format"), "validation_error", 400, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-TRANSIT-TABLE-09"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new TransitTableOperationException("validation_error", ""), "validation_error", 400);
    }

    [Fact, Trait("CaseId", "HTTP-TRANSIT-TABLE-11"), Trait("Classification", "A")]
    public async Task Cancellation_during_problem_writing_propagates_the_original_token_without_retry()
    {
        await ExceptionHandlerFixture.WriterCancellation(Handler, new TransitTableOperationException("validation_error", "Request disconnected"), 400);
    }

}

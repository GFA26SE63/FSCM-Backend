using FSCM.API.Errors;
using FSCM.Application.Features.Orders;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "OrderExceptionHandler.TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)")]
public sealed class OrderExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new OrderExceptionHandler(writer, NullLogger<OrderExceptionHandler>.Instance);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-ORDER-01", "validation_error", 400)]
    [InlineData("HTTP-ORDER-02", "not_found", 404)]
    [InlineData("HTTP-ORDER-03", "forbidden", 403)]
    [InlineData("HTTP-ORDER-04", "conflict", 409)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-ORDER-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new OrderOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-ORDER-05"), Trait("Classification", "N")]
    public async Task Structured_order_conflict_details_are_forwarded_without_reshaping()
    {
        var details = new { reason = "quote_changed", orderId = Guid.Parse("11111111-1111-1111-1111-111111111111") };
        await ExceptionHandlerFixture.Verify(Handler, new OrderOperationException("conflict", "Refresh quote", details),
            "conflict", 409, expectedExtensions: 2, inspect: problem => Assert.Same(details, problem.Extensions["details"]));
    }

    [Fact, Trait("CaseId", "HTTP-ORDER-06"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new OrderOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 500);
    }

    [Fact, Trait("CaseId", "HTTP-ORDER-07"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-ORDER-08"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new OrderOperationException("validation_error", "Write failure"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-ORDER-09"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new OrderOperationException("validation_error", "Unsupported response format"), "validation_error", 400, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-ORDER-10"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new OrderOperationException("validation_error", ""), "validation_error", 400);
    }

}

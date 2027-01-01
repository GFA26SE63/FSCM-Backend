using FSCM.API.Errors;
using FSCM.Application.Features.Payments;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "PaymentExceptionHandler.TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)")]
public sealed class PaymentExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new PaymentExceptionHandler(writer, NullLogger<PaymentExceptionHandler>.Instance);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-PAYMENT-01", "validation_error", 400)]
    [InlineData("HTTP-PAYMENT-02", "not_found", 404)]
    [InlineData("HTTP-PAYMENT-03", "forbidden", 403)]
    [InlineData("HTTP-PAYMENT-04", "conflict", 409)]
    [InlineData("HTTP-PAYMENT-05", "payment_gateway_error", 502)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-PAYMENT-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new PaymentOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-PAYMENT-06"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new PaymentOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 500);
    }

    [Fact, Trait("CaseId", "HTTP-PAYMENT-07"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-PAYMENT-08"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new PaymentOperationException("validation_error", "Write failure"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-PAYMENT-09"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new PaymentOperationException("validation_error", "Unsupported response format"), "validation_error", 400, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-PAYMENT-10"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new PaymentOperationException("validation_error", ""), "validation_error", 400);
    }

}

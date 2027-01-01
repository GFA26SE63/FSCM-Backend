using FSCM.API.Errors;
using FSCM.Application.Features.ShelfLifeDiscounts;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "ShelfLifeDiscountExceptionHandler.TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)")]
public sealed class ShelfLifeDiscountExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new ShelfLifeDiscountExceptionHandler(writer, NullLogger<ShelfLifeDiscountExceptionHandler>.Instance);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-SHELF-LIFE-DISCOUNT-01", "validation_error", 400)]
    [InlineData("HTTP-SHELF-LIFE-DISCOUNT-02", "not_found", 404)]
    [InlineData("HTTP-SHELF-LIFE-DISCOUNT-03", "conflict", 409)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-SHELF-LIFE-DISCOUNT-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new ShelfLifeDiscountOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-SHELF-LIFE-DISCOUNT-04"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ShelfLifeDiscountOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 500);
    }

    [Fact, Trait("CaseId", "HTTP-SHELF-LIFE-DISCOUNT-05"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-SHELF-LIFE-DISCOUNT-06"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new ShelfLifeDiscountOperationException("validation_error", "Write failure"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-SHELF-LIFE-DISCOUNT-07"), Trait("Classification", "A")]
    public async Task A_different_domain_exception_with_the_same_code_is_declined()
    {
        await ExceptionHandlerFixture.Decline(Handler, new FSCM.Application.Features.Inventory.InventoryOperationException("validation_error", "Wrong domain"));
    }

    [Fact, Trait("CaseId", "HTTP-SHELF-LIFE-DISCOUNT-08"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ShelfLifeDiscountOperationException("validation_error", "Unsupported response format"), "validation_error", 400, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-SHELF-LIFE-DISCOUNT-09"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ShelfLifeDiscountOperationException("validation_error", ""), "validation_error", 400);
    }

    [Fact, Trait("CaseId", "HTTP-SHELF-LIFE-DISCOUNT-11"), Trait("Classification", "A")]
    public async Task Cancellation_during_problem_writing_propagates_the_original_token_without_retry()
    {
        await ExceptionHandlerFixture.WriterCancellation(Handler, new ShelfLifeDiscountOperationException("validation_error", "Request disconnected"), 400);
    }

}

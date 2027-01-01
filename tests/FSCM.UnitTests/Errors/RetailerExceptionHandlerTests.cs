using FSCM.API.Errors;
using FSCM.Application.Features.Retailers;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "RetailerExceptionHandler.TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)")]
public sealed class RetailerExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new RetailerExceptionHandler(writer, NullLogger<RetailerExceptionHandler>.Instance);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-RETAILER-01", "validation_error", 400)]
    [InlineData("HTTP-RETAILER-02", "not_found", 404)]
    [InlineData("HTTP-RETAILER-03", "forbidden", 403)]
    [InlineData("HTTP-RETAILER-04", "conflict", 409)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-RETAILER-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new RetailerOperationException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-RETAILER-05"), Trait("Classification", "N")]
    public async Task Field_validation_errors_preserve_the_field_and_form_error_array()
    {
        await ExceptionHandlerFixture.Verify(Handler, new RetailerOperationException("validation_error", "Phone already exists", "phone"),
            "validation_error", 400, expectedExtensions: 3, inspect: problem =>
            {
                Assert.Equal("Phone already exists", problem.Detail);
                Assert.Equal("phone", problem.Extensions["field"]);
                var errors = Assert.IsType<Dictionary<string, string[]>>(problem.Extensions["errors"]);
                Assert.Single(errors);
                Assert.Equal(new[] { "Phone already exists" }, errors["phone"]);
            });
    }

    [Fact, Trait("CaseId", "HTTP-RETAILER-06"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new RetailerOperationException("future_domain_code", "Unmapped failure"), "future_domain_code", 500);
    }

    [Fact, Trait("CaseId", "HTTP-RETAILER-07"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-RETAILER-08"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new RetailerOperationException("validation_error", "Write failure"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-RETAILER-09"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new RetailerOperationException("validation_error", "Unsupported response format"), "validation_error", 400, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-RETAILER-10"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new RetailerOperationException("validation_error", ""), "validation_error", 400);
    }

}

using FSCM.API.Errors;
using FSCM.Application.Features.Storage;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.UnitTests.Errors;

[Trait("ProductionMethod", "ImageStorageExceptionHandler.TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)")]
public sealed class ImageStorageExceptionHandlerTests
{
    private static IExceptionHandler Handler(ProblemWriter writer) => new ImageStorageExceptionHandler(writer, NullLogger<ImageStorageExceptionHandler>.Instance);

    [Theory, Trait("Classification", "N")]
    [InlineData("HTTP-IMAGE-STORAGE-01", "validation_error", 400)]
    [InlineData("HTTP-IMAGE-STORAGE-02", "not_found", 404)]
    [InlineData("HTTP-IMAGE-STORAGE-03", "forbidden", 403)]
    [InlineData("HTTP-IMAGE-STORAGE-04", "service_unavailable", 503)]
    public async Task Known_domain_errors_write_the_expected_HTTP_problem(string caseId, string code, int status)
    {
        Assert.StartsWith("HTTP-IMAGE-STORAGE-", caseId);
        await ExceptionHandlerFixture.Verify(Handler, new ImageStorageException(code, "Thông báo nghiệp vụ"), code, status);
    }

    [Fact, Trait("CaseId", "HTTP-IMAGE-STORAGE-05"), Trait("Classification", "A")]
    public async Task An_unrecognized_domain_code_uses_the_documented_fallback_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ImageStorageException("future_domain_code", "Unmapped failure"), "future_domain_code", 500);
    }

    [Fact, Trait("CaseId", "HTTP-IMAGE-STORAGE-06"), Trait("Classification", "A")]
    public async Task An_unrelated_exception_is_declined_without_changing_the_response()
    {
        await ExceptionHandlerFixture.Decline(Handler, new InvalidOperationException("Unrelated failure"));
    }

    [Fact, Trait("CaseId", "HTTP-IMAGE-STORAGE-07"), Trait("Classification", "A")]
    public async Task A_problem_writer_failure_is_propagated_after_one_write_attempt()
    {
        await ExceptionHandlerFixture.WriterFailure(Handler, new ImageStorageException("validation_error", "Write failure"), 400);
    }

    [Fact, Trait("CaseId", "HTTP-IMAGE-STORAGE-08"), Trait("Classification", "B")]
    public async Task A_writer_that_cannot_write_returns_false_with_the_mapped_status()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ImageStorageException("validation_error", "Unsupported response format"), "validation_error", 400, writerResult: false);
    }

    [Fact, Trait("CaseId", "HTTP-IMAGE-STORAGE-09"), Trait("Classification", "B")]
    public async Task An_empty_domain_message_is_preserved_in_the_problem_title()
    {
        await ExceptionHandlerFixture.Verify(Handler, new ImageStorageException("validation_error", ""), "validation_error", 400);
    }

    [Fact, Trait("CaseId", "HTTP-IMAGE-STORAGE-11"), Trait("Classification", "A")]
    public async Task Cancellation_during_problem_writing_propagates_the_original_token_without_retry()
    {
        await ExceptionHandlerFixture.WriterCancellation(Handler, new ImageStorageException("validation_error", "Request disconnected"), 400);
    }

}

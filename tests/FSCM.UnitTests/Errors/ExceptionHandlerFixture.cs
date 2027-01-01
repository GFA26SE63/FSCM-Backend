using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace FSCM.UnitTests.Errors;

// A dependency double, not an HTTP host. No network or real response writer runs here.
internal sealed class ProblemWriter : IProblemDetailsService
{
    internal bool Result { get; init; } = true;
    internal Exception? Failure { get; init; }
    internal Action? BeforeWrite { get; init; }
    internal int Calls { get; private set; }
    internal ProblemDetailsContext? Context { get; private set; }

    public ValueTask WriteAsync(ProblemDetailsContext context) =>
        ValueTask.FromException(new InvalidOperationException("The handler must call TryWriteAsync."));

    public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context)
    {
        Calls++;
        Context = context;
        BeforeWrite?.Invoke();
        return Failure is null ? ValueTask.FromResult(Result) : ValueTask.FromException<bool>(Failure);
    }
}

internal static class ExceptionHandlerFixture
{
    internal static async Task Verify(Func<ProblemWriter, IExceptionHandler> create, Exception error,
        string code, int status, bool writerResult = true, int initialStatus = 200,
        int expectedExtensions = 1, Action<ProblemDetails>? inspect = null)
    {
        var writer = new ProblemWriter { Result = writerResult };
        var context = Context(initialStatus);
        Assert.Equal(writerResult, await create(writer).TryHandleAsync(context, error, CancellationToken.None));
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(1, writer.Calls);
        var written = Assert.IsType<ProblemDetailsContext>(writer.Context);
        Assert.Same(context, written.HttpContext);
        Assert.Same(error, written.Exception);
        var problem = written.ProblemDetails;
        Assert.Equal(status, problem.Status);
        Assert.Equal(error.Message, problem.Title);
        Assert.Equal($"https://fscm.dev/problems/{code}", problem.Type);
        Assert.Equal(code, Assert.IsType<string>(problem.Extensions["code"]));
        Assert.Equal(expectedExtensions, problem.Extensions.Count);
        if (inspect is null) Assert.Null(problem.Detail);
        else inspect(problem);
        Assert.Equal("preserved", context.Response.Headers["X-Unit"].ToString());
    }

    internal static async Task Decline(Func<ProblemWriter, IExceptionHandler> create, Exception? error)
    {
        var writer = new ProblemWriter();
        var context = Context(202);
        Assert.False(await create(writer).TryHandleAsync(context, error!, CancellationToken.None));
        Assert.Equal(202, context.Response.StatusCode);
        Assert.Equal("preserved", context.Response.Headers["X-Unit"].ToString());
        Assert.Equal(0, writer.Calls);
        Assert.Null(writer.Context);
    }

    internal static async Task WriterFailure(Func<ProblemWriter, IExceptionHandler> create, Exception error, int status)
    {
        var failure = new InvalidOperationException("Problem writer unavailable");
        var writer = new ProblemWriter { Failure = failure };
        var context = Context(200);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            create(writer).TryHandleAsync(context, error, CancellationToken.None).AsTask());
        Assert.Same(failure, thrown);
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(1, writer.Calls);
        Assert.Same(error, Assert.IsType<ProblemDetailsContext>(writer.Context).Exception);
        Assert.Equal("preserved", context.Response.Headers["X-Unit"].ToString());
    }

    internal static async Task WriterCancellation(Func<ProblemWriter, IExceptionHandler> create,
        Exception error, int status)
    {
        using var cancellation = new CancellationTokenSource();
        var context = Context(200);
        context.RequestAborted = cancellation.Token;
        var failure = new OperationCanceledException(cancellation.Token);
        var writer = new ProblemWriter { BeforeWrite = cancellation.Cancel, Failure = failure };

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            create(writer).TryHandleAsync(context, error, cancellation.Token).AsTask());

        Assert.Same(failure, thrown);
        Assert.Equal(cancellation.Token, thrown.CancellationToken);
        Assert.True(thrown.CancellationToken.IsCancellationRequested);
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(1, writer.Calls);
        var written = Assert.IsType<ProblemDetailsContext>(writer.Context);
        Assert.Same(context, written.HttpContext);
        Assert.Same(error, written.Exception);
        Assert.Equal(status, written.ProblemDetails.Status);
        Assert.Equal("preserved", context.Response.Headers["X-Unit"].ToString());
    }

    private static DefaultHttpContext Context(int status)
    {
        var context = new DefaultHttpContext();
        context.Response.StatusCode = status;
        context.Response.Headers["X-Unit"] = "preserved";
        return context;
    }
}

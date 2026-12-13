using System.Net;
using System.Net.Http.Json;
using FSCM.Application.Features.Picking;
using FSCM.Persistence.WarehouseWork;
using FSCM.API.Errors;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace FSCM.IntegrationTests.Persistence;

public sealed class FactoryInboundQueueTests
{
    [Fact]
    public async Task Sku_master_rejects_missing_or_invalid_service_keys()
    {
        using var factory = new FSCM.IntegrationTests.Api.IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.WithWebHostBuilder(builder => builder.UseSetting("Traceability:ApiKey", new string('s', 32)))
            .CreateClient();
        const string path = "/api/v1/factory-traceability/sku-master";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Traceability-Key", new string('x', 32));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Replacement_dispatch_lookup_is_scoped_to_the_original_receipt()
    {
        var receipt = Guid.NewGuid();
        var originalPallet = Guid.NewGuid();
        var dispatch = new FactoryReplacementDispatch(Guid.NewGuid(), "PXN-BU", originalPallet, 2, ["PID-BU"]);
        using var http = new HttpClient(new QueueHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/api/integration/receipts/{receipt:D}/replacement-dispatches", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { dispatch }) };
        })) { BaseAddress = new Uri("https://factory.test/") };

        var result = Assert.Single(await new FactoryHttpGateway(http).ReplacementDispatchesAsync(receipt, default));
        Assert.Equal(dispatch.Code, result.Code);
        Assert.Equal(originalPallet, result.OriginalPalletId);
        Assert.Equal(2, result.CartonCount);
        Assert.Equal("PID-BU", Assert.Single(result.PalletCodes));
    }

    [Fact]
    public async Task Missing_replacement_dispatch_route_is_a_gateway_failure()
    {
        using var http = new HttpClient(new QueueHandler(_ => new(HttpStatusCode.NotFound)))
            { BaseAddress = new Uri("https://factory.test/") };
        var error = await Assert.ThrowsAsync<PickingOperationException>(() =>
            new FactoryHttpGateway(http).ReplacementDispatchesAsync(Guid.NewGuid(), default));
        Assert.Equal("bad_gateway", error.Code);
        Assert.Contains("số liệu xuất bù", error.Message);
        await AssertProblemStatus(error, 502);
    }

    [Fact]
    public async Task Gateway_sends_only_the_requested_warehouse_scope_and_deserializes_the_fixed_destination()
    {
        var warehouse = Guid.NewGuid();
        var handler = new QueueHandler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"https://factory.test/api/integration/dispatches?warehouseIds={warehouse:D}", request.RequestUri!.ToString());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] {
                new FactoryInboundPallet(Guid.NewGuid(), "PID-1", warehouse, DateTimeOffset.UtcNow,
                    "BID-1", "SKU001", "Product", 6, new DateOnly(2027, 1, 1)) }) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://factory.test/") };
        var gateway = new FactoryHttpGateway(http);
        Assert.Empty(await gateway.DispatchedAsync([], default));
        Assert.Equal(0, handler.Calls);
        var result = await gateway.DispatchedAsync([warehouse, warehouse], default);
        Assert.Equal(warehouse, Assert.Single(result).DestinationWarehouseId);
        Assert.Null(result[0].ReceiptDocumentId);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Receiving_and_queue_require_explicit_grants_before_running_services()
    {
        using var factory = new FSCM.IntegrationTests.Api.IdentityAuthorizationTests.IdentityApiFactory();
        factory.SetPermissions("WarehouseKeeper");
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", factory.CreateToken(factory.WarehouseKeeper));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/warehouse-documents/factory-pending")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(
            "/api/v1/warehouse-documents/factory-receipts/from-line", new { lineCode = "CDL-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(
            $"/api/v1/warehouse-documents/{Guid.NewGuid()}/receive-cartons", new { expectedVersion = 1, requestId = Guid.NewGuid(),
                line = new { lineId = Guid.NewGuid(), receivedCount = 1, receivedCodes = new[] { "CID-1" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(
            $"/api/v1/warehouse-documents/{Guid.NewGuid()}/receive-carton-supplement", new { expectedVersion = 1, palletCode = "CDL-1" })).StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "service_unavailable", 503)]
    [InlineData(HttpStatusCode.InternalServerError, "service_unavailable", 503)]
    [InlineData(HttpStatusCode.Unauthorized, "service_unavailable", 503)]
    [InlineData(HttpStatusCode.Forbidden, "service_unavailable", 503)]
    [InlineData(HttpStatusCode.TooManyRequests, "service_unavailable", 503)]
    [InlineData(HttpStatusCode.Conflict, "conflict", 409)]
    [InlineData(HttpStatusCode.NotFound, "not_found", 404)]
    public async Task Gateway_and_http_handler_distinguish_provider_outages_from_business_conflicts(
        HttpStatusCode upstream, string code, int status)
    {
        using var http = new HttpClient(new QueueHandler(_ => new(upstream))) { BaseAddress = new Uri("https://factory.test/") };
        var error = await Assert.ThrowsAsync<PickingOperationException>(() =>
            new FactoryHttpGateway(http).DispatchedAsync([Guid.NewGuid()], default));
        Assert.Equal(code, error.Code);
        await AssertProblemStatus(error, status);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task Malformed_factory_responses_are_bad_gateway(string payload)
    {
        using var http = new HttpClient(new QueueHandler(_ => new(HttpStatusCode.OK)
        { Content = new StringContent(payload) })) { BaseAddress = new Uri("https://factory.test/") };
        var error = await Assert.ThrowsAsync<PickingOperationException>(() =>
            new FactoryHttpGateway(http).DispatchedAsync([Guid.NewGuid()], default));
        Assert.Equal("bad_gateway", error.Code);
        await AssertProblemStatus(error, 502);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connection_failure_and_timeout_are_service_unavailable(bool timeout)
    {
        using var http = new HttpClient(new QueueHandler(_ => timeout
            ? throw new TaskCanceledException("timeout") : throw new HttpRequestException("connection refused")))
        { BaseAddress = new Uri("https://factory.test/") };
        var error = await Assert.ThrowsAsync<PickingOperationException>(() =>
            new FactoryHttpGateway(http).DispatchedAsync([Guid.NewGuid()], default));
        Assert.Equal("service_unavailable", error.Code);
        await AssertProblemStatus(error, 503);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_a_provider_failure()
    {
        using var source = new CancellationTokenSource();
        using var http = new HttpClient(new QueueHandler(_ =>
        {
            source.Cancel();
            throw new OperationCanceledException(source.Token);
        })) { BaseAddress = new Uri("https://factory.test/") };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new FactoryHttpGateway(http).DispatchedAsync([Guid.NewGuid()], source.Token));
    }

    private static async Task AssertProblemStatus(PickingOperationException error, int status)
    {
        var writer = new CapturingProblems();
        var handler = new PickingExceptionHandler(writer, NullLogger<PickingExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        Assert.True(await handler.TryHandleAsync(context, error, default));
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(status, writer.Problem!.Status);
        Assert.Equal(error.Code, writer.Problem.Extensions["code"]);
    }

    private sealed class CapturingProblems : IProblemDetailsService
    {
        public ProblemDetails? Problem { get; private set; }
        public ValueTask WriteAsync(ProblemDetailsContext context)
        {
            Problem = context.ProblemDetails;
            return ValueTask.CompletedTask;
        }
        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context)
        {
            Problem = context.ProblemDetails;
            return ValueTask.FromResult(true);
        }
    }

    private sealed class QueueHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(response(request));
        }
    }
}

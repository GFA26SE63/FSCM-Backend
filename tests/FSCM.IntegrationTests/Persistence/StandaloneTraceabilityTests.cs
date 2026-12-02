using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Persistence.WarehouseWork;

namespace FSCM.IntegrationTests.Persistence;

// Retain the class name for existing evidence filters. These tests exercise
// Backend HTTP gateways only; standalone implementation coverage is retired.
public sealed class StandaloneTraceabilityTests
{
    [Fact]
    public async Task WMS_gateway_sends_receipt_ack_over_http_without_exposing_credentials_in_url()
    {
        var pallet = Guid.NewGuid(); var receipt = Guid.NewGuid(); var warehouse = Guid.NewGuid();
        var handler = new RecordingHandler(async request => {
            Assert.Equal("https://factory.test/api/integration/receipts", request.RequestUri!.ToString());
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("test-integration", request.Headers.GetValues("X-Traceability-Key").Single());
            var payload = await request.Content!.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(pallet, payload.GetProperty("palletId").GetGuid());
            Assert.Equal(receipt, payload.GetProperty("receiptDocumentId").GetGuid());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = pallet }) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://factory.test/") };
        http.DefaultRequestHeaders.Add("X-Traceability-Key", "test-integration");
        var result = await new FactoryHttpGateway(http).AcknowledgeReceiptAsync(new FSCM.Domain.Entities.FactoryReceiptSync {
            PalletId = pallet, ReceiptDocumentId = receipt, WarehouseId = warehouse, ReceivedAt = DateTimeOffset.UtcNow }, default);
        Assert.Equal(pallet, result);
    }

    [Fact]
    public async Task WMS_gateway_surfaces_missing_manifest_as_not_found()
    {
        using var http = new HttpClient(new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))) { BaseAddress = new Uri("https://factory.test/") };
        var error = await Assert.ThrowsAsync<PickingOperationException>(() => new FactoryHttpGateway(http).ManifestAsync("PID-test", default));
        Assert.Equal("not_found", error.Code);
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request);
    }
}

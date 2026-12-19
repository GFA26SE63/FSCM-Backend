using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.API.Workers;
using FSCM.Application.Features.DeliveryWaves;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using FSCM.Application.Features.Picking;
using FSCM.Persistence.WarehouseWork;

namespace FSCM.IntegrationTests.Persistence;

public sealed class ProductionSupplyCacheTests
{
    // Fixed digests produced by the corresponding ProductionSupplySyncTests factory fixture.
    private const string Initial = "iFHDItdqa/vYWhHVFD1M73GoSg2sQePhl5emEapPvvw=";
    private const string Received = "9Y4cAq10qk5LcYvDfKGYv0AaPLvLcdmoiTspbnIskAw=";
    private const string Removed = "rX+sslhvxulmwATX0dFrAk9YBf98tHx6hdq9i0iJLKc=";
    private static readonly DateOnly Day = new(2027, 1, 4);
    private static readonly ProductionDeliverySupply Sample = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Guid.Parse("33333333-3333-3333-3333-333333333333"), 37, Day)
    {
        PlanId = Guid.Parse("44444444-4444-4444-4444-444444444444"), Version = 2,
        PlannedQuantity = 40, ReceivedQuantity = 3
    };

    [Fact]
    public async Task Quoting_reads_the_factory_manufacturing_day_from_a_verified_delta()
    {
        var supply = Sample with { ProductionDate = new DateOnly(2027, 1, 3) };
        var handler = new Handler((_, _) => Change("YP6O2lE+IhS2i/2+zpyDud8QAmcOYmZjslsrHrCHmhY=", supply));
        using var client = Client(handler);
        var gateway = new FactoryHttpGateway(client, new ProductionSupplyCache(), new Revision());
        Assert.Equal(supply, Assert.Single(await gateway.ProductionSupplyAsync(Day, default)));
        Assert.Equal(supply, Assert.Single(await gateway.ProductionSupplyAsync(Day, default)));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Concurrent_workers_share_one_download_across_days_and_apply_receipts_and_removals()
    {
        var version = new Revision();
        var cache = new ProductionSupplyCache();
        var handler = new Handler((request, call) => call switch
        {
            1 => Change(Initial, Sample),
            2 => Change(Received, Sample with { Quantity = 21, ReceivedQuantity = 19 }),
            3 => Change(Removed),
            _ => throw new InvalidOperationException()
        });
        using var client = Client(handler);
        var first = new FactoryHttpGateway(client, cache, version);
        var second = new FactoryHttpGateway(client, cache, version);
        var results = await Task.WhenAll(first.ProductionSupplyAsync(Day, default), second.ProductionSupplyAsync(Day, default));
        Assert.Equal(1, handler.Calls);
        results[0][0] = Sample with { Quantity = 0 };
        Assert.Equal(Sample, Assert.Single(await second.ProductionSupplyAsync(Day.AddDays(1), default)));
        Assert.Equal(1, handler.Calls);
        version.Current = "receipts";
        Assert.Equal(19m, Assert.Single(await first.ProductionSupplyAsync(Day, default)).ReceivedQuantity);
        version.Current = "removed";
        Assert.Empty(await second.ProductionSupplyAsync(Day, default));
        Assert.Equal(new[] { 0, 4096, 4096 }, handler.Cursors);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.OK)]
    public async Task Broken_updates_never_replace_the_last_good_cursor_or_return_stale_supply(HttpStatusCode status)
    {
        var version = new Revision();
        var handler = new Handler((request, call) => call switch
        {
            1 => Change(Initial, Sample),
            2 => status == HttpStatusCode.OK ? Change(Removed, Sample) : new HttpResponseMessage(status),
            _ => Change(Removed)
        });
        using var client = Client(handler);
        var gateway = new FactoryHttpGateway(client, new ProductionSupplyCache(), version);
        Assert.Equal(Sample, Assert.Single(await gateway.ProductionSupplyAsync(Day, default)));
        version.Current = "new";
        await Assert.ThrowsAsync<PickingOperationException>(() => gateway.ProductionSupplyAsync(Day, default));
        Assert.Equal(2, handler.Calls);
        Assert.Empty(await gateway.ProductionSupplyAsync(Day, default));
        Assert.Equal(new[] { 0, 4096, 4096 }, handler.Cursors);
    }

    [Fact]
    public async Task Only_missing_delta_endpoint_uses_legacy_GET_and_cache_is_scoped_to_key_and_origin()
    {
        var handler = new Handler((request, _) => request.Method == HttpMethod.Post ?
            new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { Sample }) });
        using var client = Client(handler);
        var cache = new ProductionSupplyCache();
        var version = new Revision();
        var gateway = new FactoryHttpGateway(client, cache, version);
        Assert.Equal(Sample, Assert.Single(await gateway.ProductionSupplyAsync(Day, default)));
        Assert.Equal(Sample, Assert.Single(await gateway.ProductionSupplyAsync(Day, default)));
        Assert.Equal(2, handler.Calls);
        client.DefaultRequestHeaders.Add("X-Traceability-Key", "rotated");
        await gateway.ProductionSupplyAsync(Day, default);
        using var other = Client(handler, "https://other.test/");
        other.DefaultRequestHeaders.Add("X-Traceability-Key", "rotated");
        await new FactoryHttpGateway(other, cache, version).ProductionSupplyAsync(Day, default);
        Assert.Equal(6, handler.Calls);
        Assert.Equal(new[] { 0, 0, 0 }, handler.Cursors);
    }

    [Fact]
    public async Task Restart_revalidates_protected_cursor_while_corruption_or_key_rotation_uses_cold_download()
    {
        var folder = Directory.CreateTempSubdirectory("fscm-supply-");
        try
        {
            var keys = new EphemeralDataProtectionProvider();
            var version = new Revision();
            var handler = new Handler((_, call) => call switch
            {
                1 => Change(Initial, Sample),
                2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                3 => Change(Received, Sample with { Quantity = 21, ReceivedQuantity = 19 }),
                4 => new(HttpStatusCode.OK) { Content = JsonContent.Create(new { digest = Received, replacements = new { } }) },
                _ => Change(Initial, Sample)
            });
            using var client = Client(handler);
            client.DefaultRequestHeaders.Add("X-Traceability-Key", "secret-marker");

            Task<ProductionDeliverySupply[]> Restart() => new FactoryHttpGateway(client,
                new ProductionSupplyCache(Checkpoint(folder.FullName, keys)), version).ProductionSupplyAsync(Day, default);

            Assert.Equal(Sample, Assert.Single(await Restart()));
            var file = Assert.Single(folder.GetFiles());
            Assert.DoesNotContain("secret-marker", file.Name);
            var encrypted = await File.ReadAllBytesAsync(file.FullName);
            Assert.DoesNotContain(Sample.Id.ToString(), System.Text.Encoding.UTF8.GetString(encrypted));

            // Identical local version never authorizes reading disk alone.
            await Assert.ThrowsAsync<PickingOperationException>(() => Restart());
            Assert.Equal(encrypted, await File.ReadAllBytesAsync(file.FullName));
            Assert.Equal(19m, Assert.Single(await Restart()).ReceivedQuantity);
            Assert.Equal(19m, Assert.Single(await Restart()).ReceivedQuantity);
            await File.WriteAllBytesAsync(file.FullName, [1, 2, 3]);
            Assert.Equal(Sample, Assert.Single(await Restart()));
            keys = new EphemeralDataProtectionProvider();
            Assert.Equal(Sample, Assert.Single(await Restart()));
            Assert.Equal(new[] { 0, 4096, 4096, 4096, 0, 0 }, handler.Cursors);
            Assert.Single(folder.GetFiles());
        }
        finally
        {
            foreach (var file in folder.GetFiles()) file.Delete();
            folder.Delete();
        }
    }

    [Fact]
    public async Task Unwritable_checkpoint_directory_does_not_block_live_supply()
    {
        var file = Path.GetTempFileName();
        try
        {
            var checkpoint = Checkpoint(file, new EphemeralDataProtectionProvider());
            var handler = new Handler((_, _) => Change(Initial, Sample));
            using var client = Client(handler);
            var gateway = new FactoryHttpGateway(client, new ProductionSupplyCache(checkpoint), new Revision());
            Assert.Equal(Sample, Assert.Single(await gateway.ProductionSupplyAsync(Day, default)));
            Assert.Equal(Sample, Assert.Single(await gateway.ProductionSupplyAsync(Day, default)));
            Assert.Equal(1, handler.Calls);
        }
        finally { File.Delete(file); }
    }

    private static ProductionSupplyCheckpoint Checkpoint(string path, IDataProtectionProvider keys) =>
        new(keys, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["BackgroundJobs:DeliverySupplyPolling:CheckpointDirectory"] = path
        }).Build(), NullLogger<ProductionSupplyCheckpoint>.Instance);

    private static HttpClient Client(Handler handler, string url = "https://factory.test/") =>
        new(handler) { BaseAddress = new Uri(url) };

    private static HttpResponseMessage Change(string digest, params ProductionDeliverySupply[] rows) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
            digest, replacements = new Dictionary<int, ProductionDeliverySupply[]> { [112] = rows }
        }) };

    private sealed class Revision : IProductionSupplyVersion
    {
        public string Current { get; set; } = "initial";
        public Task<string> ReadAsync(CancellationToken ct) => Task.FromResult(Current);
    }

    private sealed class Handler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private int calls;
        public int Calls => calls;
        public List<int> Cursors { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int call = Interlocked.Increment(ref calls);
            await Task.Yield();
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/api/integration/production-supply/changes", request.RequestUri!.AbsolutePath);
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                Assert.True(body.GetProperty("includeProductionDate").GetBoolean());
                Cursors.Add(body.GetProperty("hashes").GetBytesFromBase64().Length);
            }
            else Assert.Equal("/api/integration/production-supply?from=2027-01-04", request.RequestUri!.PathAndQuery);
            return respond(request, call);
        }
    }
}

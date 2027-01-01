using System.Reflection;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.AllocationRuns;

public sealed class AllocationRunReadFixture
{
    internal static readonly Guid Id = Guid.Parse("df300000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("df300000-0000-0000-0000-000000000002");
    internal static readonly DateTimeOffset At = new(2027, 1, 11, 3, 0, 0, TimeSpan.Zero);
    internal readonly IAllocationRunStore Store = DispatchProxy.Create<IAllocationRunStore, ReadStore>();
    internal ReadStore Spy => (ReadStore)Store;
    internal readonly FixedClock Clock = new();
    // These three sealed collaborators are never used by read/close entry points.
    internal AllocationRunService Service => new(Store, null!, null!, null!, Clock);

    internal AllocationRunReadFixture()
    {
        Spy.Run = new AllocationRun
        {
            Id = Id, SalesOrderId = Actor, AttemptNumber = 1, RunCode = "ALT-DH-0000000001-01",
            Status = "Succeeded", AlgorithmSettings =
                "{\"ShelfLifeWeight\":0.5,\"DistanceWeight\":0.3,\"CoverageWeight\":0.2,\"MaxServingDistanceMeters\":20000}",
            Version = 4,
            StartedAt = At.AddMinutes(-5), SnapshotCompletedAt = At.AddMinutes(-4),
            CompletedAt = At.AddMinutes(-1), CreatedAt = At.AddMinutes(-5), UpdatedAt = At.AddMinutes(-1)
        };
        Spy.View = new(Spy.Run, [], [], []);
    }

    internal static void Header(AllocationRunResult result)
    {
        Assert.Equal(Id, result.Id); Assert.Equal("ALT-DH-0000000001-01", result.RunCode);
        // Current EF configuration ignores these legacy header fields, so materialized records retain defaults.
        Assert.Equal(default(DateOnly), result.BusinessDate); Assert.Equal(default(DateTimeOffset), result.CutoffAt);
        Assert.Equal("Succeeded", result.Status); Assert.Equal(new AllocationSettings(.5m, .3m, .2m, 20000), result.Settings);
        Assert.Equal(0, result.TransitTableVersion); Assert.Equal(0, result.EtaScheduleVersion);
        Assert.Equal(4, result.Version); Assert.Equal(At.AddMinutes(-5), result.StartedAt);
        Assert.Equal(At.AddMinutes(-4), result.SnapshotCompletedAt); Assert.Equal(At.AddMinutes(-1), result.CompletedAt);
    }

    internal static AllocationRunOrder Order(int rank, string code) => new()
    {
        Id = Guid.NewGuid(), AllocationRunId = Id, SalesOrderId = Guid.NewGuid(),
        OrderCodeSnapshot = code, RetailerId = Actor, PriorityRank = rank,
        AcceptedAt = At.AddHours(-1), DeliveryDeadline = new(2027, 1, 12), Status = "Fulfilled"
    };

    internal static AllocationRunLine Line(Guid order, int number, string sku) => new()
    {
        Id = Guid.NewGuid(), AllocationRunOrderId = order, SalesOrderLineId = Guid.NewGuid(),
        ProductId = Guid.NewGuid(), SkuSnapshot = sku, LineNumber = number, OrderedQuantity = 5,
        TotalShelfLifeHours = 240, EffectiveMlorRatio = .25m, MlorSource = "ProductDefault",
        ListUnitPrice = 100, BaseNetUnitPrice = 90, AllocatedQuantity = 5
    };

    internal sealed class FixedClock : TimeProvider
    {
        internal int Calls;
        public override DateTimeOffset GetUtcNow() { Calls++; return At; }
    }

    public class ReadStore : DispatchProxy
    {
        internal AllocationRun? Run;
        internal AllocationRunView? View;
        internal string? FailOn;
        internal readonly IOException Failure = new("allocation store unavailable");
        internal readonly List<(string Name, object?[] Args)> Calls = [];
        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            var name = method!.Name; var args = arguments ?? [];
            Calls.Add((name, args));
            if (name == FailOn) throw Failure;
            return name switch
            {
                nameof(IAllocationRunStore.FindRunForUpdateAsync) => Task.FromResult(Run),
                nameof(IAllocationRunStore.FindViewAsync) => Task.FromResult(View),
                nameof(IAllocationRunStore.FindViewByBusinessDateAsync) => Task.FromResult(View),
                nameof(IAllocationRunStore.ExecuteInTransactionAsync) =>
                    ((Func<CancellationToken, Task>)args[0]!)((CancellationToken)args[1]!),
                _ => throw new InvalidOperationException("Unexpected store call: " + name)
            };
        }
    }
}

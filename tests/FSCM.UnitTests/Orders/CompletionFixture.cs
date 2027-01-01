using FSCM.Application.Features.Orders;
using FSCM.UnitTests.Loyalty;

namespace FSCM.UnitTests.Orders;

internal sealed class CompletionFixture : IDisposable
{
    internal AccrualFixture Points { get; } = new();
    internal List<string> Trace { get; } = [];
    internal CompletionRecordingStore Store { get; }
    internal OrderCompletionService Service { get; }
    internal Guid Order => Points.Order;
    internal Guid Actor => Points.Actor;
    internal CancellationToken Token => Points.Token;
    internal static DateTimeOffset Now => AccrualFixture.Now;

    internal CompletionFixture()
    {
        Store = new(Trace)
        {
            View = new(Order, OrderStatuses.Delivered, true, false, Now.AddDays(-4), 3, false)
        };
        Points.Set(Points.View() with { OrderStatus = OrderStatuses.Delivered });
        Store.OnCompleted = id => Points.Store.Views[id] = Points.Store.Views[id] with { OrderStatus = OrderStatuses.Completed };
        Points.Store.BeforeRead = () => Trace.Add("accrual:" + Points.Store.Views[Order].OrderStatus);
        Service = new(Store, Points.Service, new Clock());
    }

    internal void CompletionCall()
    {
        var call = Assert.Single(Store.Attempts);
        Assert.Equal((Order, (Guid?)Actor, Now, Token), call);
        Assert.All(Store.Reads, call => Assert.Equal((Order, Token), call));
    }

    public void Dispose() => Points.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class CompletionRecordingStore(List<string> trace) : IOrderCompletionStore
{
    internal OrderCompletionView? View { get; set; }
    internal List<(Guid Order, CancellationToken Token)> Reads { get; } = [];
    internal List<(Guid Order, Guid? Actor, DateTimeOffset At, CancellationToken Token)> Attempts { get; } = [];
    internal List<Guid> Completed { get; } = [];
    internal Exception? WriteFailure { get; set; }
    internal Exception? ReadFailure { get; set; }
    internal Action<Guid>? OnCompleted { get; set; }

    public Task<OrderCompletionView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken)
    {
        Reads.Add((salesOrderId, cancellationToken));
        trace.Add("order:read");
        cancellationToken.ThrowIfCancellationRequested();
        if (ReadFailure is not null) throw ReadFailure;
        return Task.FromResult(View?.SalesOrderId == salesOrderId ? View : null);
    }

    public Task CompleteAsync(Guid salesOrderId, Guid? actorUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Attempts.Add((salesOrderId, actorUserId, now, cancellationToken));
        trace.Add("order:complete");
        cancellationToken.ThrowIfCancellationRequested();
        if (WriteFailure is not null) throw WriteFailure;
        Completed.Add(salesOrderId);
        View = View! with { Status = OrderStatuses.Completed };
        OnCompleted?.Invoke(salesOrderId);
        return Task.CompletedTask;
    }
}

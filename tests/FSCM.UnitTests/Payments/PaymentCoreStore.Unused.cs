using FSCM.Application.Features.Payments;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Payments;

internal sealed partial class PaymentCoreStore
{
    public Task<IReadOnlyCollection<PayOsReconciliationResult>> ListPayOsReconciliationsAsync(
        CancellationToken cancellationToken) => throw new InvalidOperationException("Payment core must not call ListPayOsReconciliationsAsync.");
    public Task<IReadOnlyCollection<PaymentView>> ListCreditForRetailerAsync(
        Guid retailerId, CancellationToken cancellationToken) => throw new InvalidOperationException("Payment core must not call ListCreditForRetailerAsync.");
    public void Add(Payment payment) => throw new InvalidOperationException("Payment core must not call Add.");
}

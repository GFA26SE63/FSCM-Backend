using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Territory;
internal sealed partial class AssignmentStoreSpy
{
    internal HashSet<(Guid Actor, Guid Group)> ReadPermissions { get; } = [];
    internal Exception? PermissionFailure;
    internal Exception? ListReadFailure;
    internal UserAccount? ReadContact;
    public Task<bool> CanReadSalesGroupAsync(Guid user, Guid salesGroup, CancellationToken ct)
    {
        Calls.Add((nameof(CanReadSalesGroupAsync), (user, salesGroup), ct)); if (PermissionFailure is not null) throw PermissionFailure;
        return Task.FromResult(ReadPermissions.Contains((user, salesGroup)) && Groups.Any(g => g.Id == salesGroup && g.IsActive));
    }
}

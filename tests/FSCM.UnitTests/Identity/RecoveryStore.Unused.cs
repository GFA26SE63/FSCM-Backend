using FSCM.Application.Features.Identity;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Identity;

internal sealed partial class RecoveryStore
{
    public Task<IReadOnlyDictionary<Guid, IdentityScope>> GetScopesAsync(Guid[] ids, CancellationToken ct) => throw new InvalidOperationException("Recovery targets must not call GetScopesAsync.");
    public Task<UserAccount?> FindUserByGoogleSubjectAsync(string googleSubject, CancellationToken cancellationToken) => throw new InvalidOperationException("Recovery targets must not call FindUserByGoogleSubjectAsync.");
    public Task<IReadOnlyCollection<string>> GetRolePermissionsAsync(string role, CancellationToken cancellationToken) => throw new InvalidOperationException("Recovery targets must not call GetRolePermissionsAsync.");
}

using System.Text.Json;
using FSCM.Application.Features.Catalog;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Storage;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Retailers;

public sealed class RetailerService(
    IRetailerStore store,
    TimeProvider timeProvider,
    ITransactionalEmailSender emailSender,
    Storage.ImageUploadService images)
{
    private static readonly HashSet<int> AllowedCreditTerms = [0, 7, 14, 30];

    public async Task<IReadOnlyList<RetailerModelOption>> ModelTypesAsync(CancellationToken cancellationToken)
    {
        var configuration = await store.FindCurrentConfigurationAsync(RetailerTypeSettings.Key, cancellationToken);
        if (configuration is null) return RetailerTypeSettings.Defaults;
        using var document = JsonDocument.Parse(configuration.ConfigValue);
        return RetailerTypeSettings.Parse(document.RootElement);
    }

    private async Task EnsureModelTypeAsync(string code, string? previousCode, CancellationToken cancellationToken)
    {
        if (code != previousCode && !(await ModelTypesAsync(cancellationToken))
                .Any(option => option.Code == code && option.Enabled))
            throw RetailerOperationException.Validation("Vui lòng chọn loại mô hình nhà bán lẻ đang sử dụng.");
    }

    public async Task<int[]> CreditTermDaysAsync(CancellationToken cancellationToken)
    {
        var configuration = await store.FindCurrentConfigurationAsync(BusinessConfigurationKeys.RetailerCreditTermDays, cancellationToken);
        var disabled = await store.FindCurrentConfigurationAsync(BusinessConfigurationKeys.DisabledCreditTermDays, cancellationToken);
        var days = configuration is null ? AllowedCreditTerms.ToArray() : JsonSerializer.Deserialize<int[]>(configuration.ConfigValue)!;
        var excluded = disabled is null ? [] : JsonSerializer.Deserialize<int[]>(disabled.ConfigValue)!;
        return days.Except(excluded).Order().ToArray();
    }

    public async Task<IReadOnlyCollection<RetailerDetails>> ListAsync(
        Guid actorUserId, string actorRole, string? status, CancellationToken cancellationToken)
    {
        status = NormalizeStatusFilter(status);
        var views = await store.ListAsync(actorUserId, actorRole, status, cancellationToken);
        var mlors = await ListMlorLookupAsync(views.Select(item => item.Retailer.Id), false, cancellationToken);
        return views.Select(item => ToDetails(item, mlors.GetValueOrDefault(item.Retailer.Id, []))).ToArray();
    }

    public async Task<RetailerPage> SearchAsync(
        Guid actorUserId, string actorRole, string? status, string? search, string? scope,
        int page, int pageSize, CancellationToken cancellationToken, Guid[]? ids = null)
    {
        if (page < 1 || pageSize is < 1 or > 100)
            throw RetailerOperationException.Validation("Page must be at least 1 and page size must be between 1 and 100.");
        if (!string.IsNullOrWhiteSpace(scope) &&
            !scope.Equals("mine", StringComparison.OrdinalIgnoreCase))
            throw RetailerOperationException.Validation("Scope must be 'mine' when provided.");
        if (ids?.Length > 100) throw RetailerOperationException.Validation("At most 100 retailer IDs may be requested.");
        var normalizedStatus = NormalizeStatusFilter(status);
        var views = ids is null
            ? await store.ListAsync(actorUserId, actorRole, normalizedStatus, cancellationToken)
            : await store.ListSelectedAsync(actorUserId, actorRole, ids.Distinct().ToArray(), cancellationToken);
        IReadOnlyCollection<RetailerView> items = normalizedStatus is null ? views
            : views.Where(v => v.Retailer.Status == normalizedStatus).ToArray();
        // scope=mine: only the declarations the actor created (Mobile "Khai báo retailer" list).
        if (!string.IsNullOrWhiteSpace(scope))
            items = items.Where(item => item.Retailer.DeclaredByUserId == actorUserId).ToArray();
        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (search is not null)
            items = items.Where(item => item.Retailer.Code.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                item.Retailer.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (item.Retailer.Address?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)).ToArray();
        var ordered = items.OrderBy(item => item.Retailer.Code, StringComparer.Ordinal).ToArray();
        var pageViews = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        var mlors = await ListMlorLookupAsync(pageViews.Select(v => v.Retailer.Id), false, cancellationToken);
        return new RetailerPage(pageViews.Select(v => ToDetails(v, mlors.GetValueOrDefault(v.Retailer.Id, []))).ToArray(),
            page, pageSize, ordered.Length);
    }

    public async Task<RetailerDetails> GetAsync(
        Guid retailerId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)
    {
        var visible = await store.ListAsync(actorUserId, actorRole, null, cancellationToken);
        var view = visible.SingleOrDefault(item => item.Retailer.Id == retailerId)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        var mlors = await store.ListMlorDeclarationsAsync([retailerId], false, false, cancellationToken);
        return ToDetails(view, mlors) with { SalesHistory = await store.ListSalesHistoryAsync(retailerId, cancellationToken) };
    }

    public async Task<RetailerDetails> DeclareAsync(
        Guid actorUserId, Guid regionId, Guid salesGroupId, string name, string contactName,
        string phone, string email, string? address, string retailerType,
        decimal forecastRevenue, decimal storeSizeSquareMeters, decimal purchasingCapacity,
        int purchaseFrequencyPerMonth, int requestedCreditTermDays, string? assessmentNote,
        decimal? latitude, decimal? longitude, string? providerPlaceId,
        IReadOnlyCollection<RetailerMlorData>? mlorDeclarations, bool submitForReview,
        CancellationToken cancellationToken)
    {
        if (!await store.CanDeclareForGroupAsync(actorUserId, regionId, salesGroupId, cancellationToken))
            throw RetailerOperationException.Forbidden(
                "Sales can only declare a Retailer in their active Sales group's territory.");
        return await CreateDeclarationAsync(actorUserId, regionId, salesGroupId, name, contactName, phone, email,
            address, retailerType, forecastRevenue, storeSizeSquareMeters, purchasingCapacity,
            purchaseFrequencyPerMonth, requestedCreditTermDays, assessmentNote, latitude, longitude,
            providerPlaceId, mlorDeclarations, submitForReview ? ReviewSubmission.RequireMlor : ReviewSubmission.Draft,
            cancellationToken);
    }

    /// <summary>
    /// Admin creates a retailer on the Portal. It goes into the same review queue as a Sales
    /// declaration (PendingApproval, system-issued code, account created on approval). MLOR may be
    /// added afterwards on the retailer's MLOR tab; approval still requires at least one entry.
    /// </summary>
    public async Task<RetailerDetails> CreateByAdminAsync(
        Guid actorUserId, Guid regionId, Guid salesGroupId, string name, string contactName,
        string phone, string email, string? address, string retailerType,
        decimal forecastRevenue, decimal storeSizeSquareMeters, decimal purchasingCapacity,
        int purchaseFrequencyPerMonth, string? assessmentNote,
        decimal? latitude, decimal? longitude, string? providerPlaceId,
        IReadOnlyCollection<RetailerMlorData>? mlorDeclarations, CancellationToken cancellationToken)
    {
        if (!await store.IsActiveSalesGroupInRegionAsync(regionId, salesGroupId, cancellationToken))
            throw RetailerOperationException.Validation("Nhóm Sales không hoạt động hoặc không thuộc khu vực đã chọn.");
        return await CreateDeclarationAsync(actorUserId, regionId, salesGroupId, name, contactName, phone, email,
            address, retailerType, forecastRevenue, storeSizeSquareMeters, purchasingCapacity,
            purchaseFrequencyPerMonth, 0, assessmentNote, latitude, longitude, providerPlaceId,
            mlorDeclarations, ReviewSubmission.PendingWithoutMlorCheck, cancellationToken);
    }

    private enum ReviewSubmission { Draft, RequireMlor, PendingWithoutMlorCheck }

    private async Task<RetailerDetails> CreateDeclarationAsync(
        Guid actorUserId, Guid regionId, Guid salesGroupId, string name, string contactName,
        string phone, string email, string? address, string retailerType,
        decimal forecastRevenue, decimal storeSizeSquareMeters, decimal purchasingCapacity,
        int purchaseFrequencyPerMonth, int requestedCreditTermDays, string? assessmentNote,
        decimal? latitude, decimal? longitude, string? providerPlaceId,
        IReadOnlyCollection<RetailerMlorData>? mlorDeclarations, ReviewSubmission submission,
        CancellationToken cancellationToken)
    {
        var input = Validate(name, contactName, phone, email, address, retailerType, forecastRevenue,
            storeSizeSquareMeters, purchasingCapacity, purchaseFrequencyPerMonth, requestedCreditTermDays, assessmentNote);
        await EnsureModelTypeAsync(input.RetailerType, null, cancellationToken);
        await EnsureNoDuplicateAsync(input, null, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var retailer = new Retailer
        {
            Id = Guid.NewGuid(),
            RegionId = regionId,
            Code = await store.NextDeclarationCodeAsync(cancellationToken),
            Status = RetailerStatuses.Draft,
            CreditTermDays = 0,
            DeclaredByUserId = actorUserId,
            CreatedAt = now,
            UpdatedAt = now
        };
        Apply(retailer, input, actorUserId, now);
        store.Add(retailer);
        store.AddDeclarationContact(new RetailerDeclarationContact
        {
            RetailerId = retailer.Id,
            ContactName = input.ContactName,
            Phone = input.Phone,
            Email = input.Email,
            CreatedAt = now,
            UpdatedAt = now
        });
        store.AddAssignment(new RetailerSalesAssignment
        {
            Id = Guid.NewGuid(),
            RetailerId = retailer.Id,
            SalesGroupId = salesGroupId,
            AssignedAt = now,
            IsActive = true
        });
        await ApplyLocationAsync(retailer.Id, latitude, longitude, providerPlaceId, now, cancellationToken);
        var activeMlors = mlorDeclarations is null
            ? (await ActiveMlorAsync(retailer.Id, cancellationToken)).Select(item => item.Mlor).ToArray()
            : await ReplaceMlorDeclarationsAsync(retailer, actorUserId, mlorDeclarations, now, cancellationToken);
        if (submission != ReviewSubmission.Draft)
        {
            if (submission == ReviewSubmission.RequireMlor) EnsureMlorReadyForReview(activeMlors);
            retailer.Status = RetailerStatuses.PendingApproval;
        }
        AddAudit(retailer.Id, actorUserId, submission == ReviewSubmission.PendingWithoutMlorCheck
                ? "RetailerCreatedByAdmin" : "RetailerDeclarationSaved", null,
            GeneralInformationAuditJson(retailer, input.ContactName, input.Phone, input.Email), null, now);
        await store.SaveChangesAsync(cancellationToken);
        return await GetResultAsync(retailer.Id, cancellationToken);
    }

    public async Task<RetailerDetails> UpdateDeclarationAsync(
        Guid retailerId, Guid actorUserId, string name, string contactName, string phone,
        string email, string? address, string retailerType, decimal forecastRevenue,
        decimal storeSizeSquareMeters, decimal purchasingCapacity, int purchaseFrequencyPerMonth,
        int requestedCreditTermDays, string? assessmentNote,
        decimal? latitude, decimal? longitude, string? providerPlaceId,
        IReadOnlyCollection<RetailerMlorData>? mlorDeclarations, bool submitForReview,
        CancellationToken cancellationToken)
    {
        var retailer = await store.FindForUpdateAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        if (retailer.DeclaredByUserId != actorUserId)
            throw RetailerOperationException.Forbidden("Only the declaring Sales user can update this declaration.");
        if (retailer.Status is not (RetailerStatuses.Draft or RetailerStatuses.Rejected))
            throw RetailerOperationException.InvalidTransition("Only draft or rejected declarations can be updated.");

        var now = timeProvider.GetUtcNow();
        var contact = await store.FindDeclarationContactForUpdateAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.InvalidTransition("Retailer declaration contact was not found.");
        var oldValues = GeneralInformationAuditJson(retailer, contact.ContactName, contact.Phone, contact.Email);
        var input = Validate(name, contactName, phone, email, address, retailerType, forecastRevenue,
            storeSizeSquareMeters, purchasingCapacity, purchaseFrequencyPerMonth, requestedCreditTermDays, assessmentNote);
        await EnsureModelTypeAsync(input.RetailerType, retailer.RetailerType, cancellationToken);
        await EnsureNoDuplicateAsync(input, retailerId, cancellationToken);
        contact.ContactName = input.ContactName;
        contact.Phone = input.Phone;
        contact.Email = input.Email;
        contact.UpdatedAt = now;
        Apply(retailer, input, actorUserId, now);
        await ApplyLocationAsync(retailer.Id, latitude, longitude, providerPlaceId, now, cancellationToken);
        var activeMlors = mlorDeclarations is null
            ? (await ActiveMlorAsync(retailer.Id, cancellationToken)).Select(item => item.Mlor).ToArray()
            : await ReplaceMlorDeclarationsAsync(retailer, actorUserId, mlorDeclarations, now, cancellationToken);
        retailer.Status = RetailerStatuses.Draft;
        if (submitForReview)
        {
            EnsureMlorReadyForReview(activeMlors);
            retailer.Status = RetailerStatuses.PendingApproval;
        }
        retailer.ReviewedByUserId = null;
        retailer.ReviewedAt = null;
        retailer.ReviewReason = null;
        AddAudit(retailer.Id, actorUserId, "RetailerDeclarationUpdated", oldValues,
            GeneralInformationAuditJson(retailer, contact.ContactName, contact.Phone, contact.Email), null, now);
        await store.SaveChangesAsync(cancellationToken);
        return await GetResultAsync(retailerId, cancellationToken);
    }

    public async Task<RetailerDetails> UpdateProfileAsync(
        Guid retailerId, Guid actorUserId, string actorRole, UpdateRetailerProfileData data,
        CancellationToken cancellationToken)
    {
        var retailer = await store.FindForUpdateAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        var input = Validate(data.Name, data.ContactName, data.Phone, data.Email, data.Address,
            data.RetailerType, data.ForecastRevenue, data.StoreSizeSquareMeters, data.PurchasingCapacity,
            data.PurchaseFrequencyPerMonth, data.RequestedCreditTermDays, data.AssessmentNote);
        await EnsureModelTypeAsync(input.RetailerType, retailer.RetailerType, cancellationToken);
        await EnsureNoDuplicateAsync(input, retailerId, cancellationToken);
        UserAccount? account = null;
        RetailerDeclarationContact? contact = null;
        if (retailer.UserAccountId.HasValue)
        {
            account = await store.FindContactAccountForUpdateAsync(retailer.UserAccountId.Value, cancellationToken)
                ?? throw RetailerOperationException.InvalidTransition("Linked retailer account was not found.");
            if (account.Role != SystemRoles.Retailer)
                throw RetailerOperationException.InvalidTransition("Linked account must have the Retailer role.");
        }
        else
        {
            contact = await store.FindDeclarationContactForUpdateAsync(retailerId, cancellationToken)
                ?? throw RetailerOperationException.InvalidTransition("Retailer declaration contact was not found.");
        }

        var now = timeProvider.GetUtcNow();
        var oldValues = GeneralInformationAuditJson(retailer, account?.FullName ?? contact!.ContactName,
            account?.Phone ?? contact?.Phone ?? "", account?.Email ?? contact!.Email);
        await ApplyLocationAsync(retailerId, data.Latitude, data.Longitude, data.ProviderPlaceId, now, cancellationToken);
        Apply(retailer, input, actorUserId, now);
        if (account is not null)
        {
            account.FullName = input.ContactName;
            account.Phone = input.Phone;
            account.Email = input.Email;
            account.UpdatedAt = now;
        }
        else
        {
            contact!.ContactName = input.ContactName;
            contact.Phone = input.Phone;
            contact.Email = input.Email;
            contact.UpdatedAt = now;
        }
        // Deliberately leave code, ownership, review/status, agreed credit terms and MLOR untouched.
        AddAudit(retailerId, actorUserId, "RetailerProfileUpdated", oldValues,
            GeneralInformationAuditJson(retailer, input.ContactName, input.Phone, input.Email), null, now);
        await store.SaveChangesAsync(cancellationToken);
        return await GetResultAsync(retailerId, cancellationToken);
    }

    public async Task<RetailerDetails> SubmitForReviewAsync(
        Guid retailerId, Guid actorUserId, CancellationToken cancellationToken)
    {
        var retailer = await store.FindForUpdateAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        if (retailer.DeclaredByUserId != actorUserId)
            throw RetailerOperationException.Forbidden("Only the declaring Sales user can submit this declaration.");
        if (retailer.Status is not (RetailerStatuses.Draft or RetailerStatuses.Rejected))
            throw RetailerOperationException.InvalidTransition("Only a draft or rejected declaration can be submitted.");
        EnsureMlorReadyForReview(await ActiveMlorAsync(retailerId, cancellationToken));
        retailer.Status = RetailerStatuses.PendingApproval;
        retailer.ReviewedByUserId = null;
        retailer.ReviewedAt = null;
        retailer.ReviewReason = null;
        retailer.UpdatedAt = timeProvider.GetUtcNow();
        AddAudit(retailer.Id, actorUserId, "RetailerDeclarationSubmitted", null,
            JsonSerializer.Serialize(new { retailer.Status }), null, retailer.UpdatedAt);
        await store.SaveChangesAsync(cancellationToken);
        return await GetResultAsync(retailerId, cancellationToken);
    }

    public async Task<RetailerDetails> ReviewAsync(
        Guid retailerId, Guid reviewerUserId, bool approve, int? creditTermDays, decimal? creditLimit,
        string? reason, CancellationToken cancellationToken)
    {
        var retailer = await store.FindForUpdateAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        if (retailer.Status != RetailerStatuses.PendingApproval)
            throw RetailerOperationException.InvalidTransition("Only a pending declaration can be reviewed.");
        EnsureMlorReadyForReview(await ActiveMlorAsync(retailerId, cancellationToken));
        reason = Clean(reason, 2000, "Review reason");
        if (string.IsNullOrWhiteSpace(reason))
            throw RetailerOperationException.Validation("A review reason is required for approval or rejection.");
        if (approve && (!creditTermDays.HasValue || !(await CreditTermDaysAsync(cancellationToken)).Contains(creditTermDays.Value)))
            throw RetailerOperationException.Validation("Admin must select a configured credit term when approving.");
        if (approve && (!creditLimit.HasValue || creditLimit.Value < 0))
            throw RetailerOperationException.Validation("Admin must set a non-negative credit limit when approving.");

        var reviewedAt = timeProvider.GetUtcNow();
        retailer.Status = approve ? RetailerStatuses.Active : RetailerStatuses.Rejected;
        RetailerAccountCreatedEmail? accountCreatedEmail = null;
        if (approve)
        {
            if (!retailer.UserAccountId.HasValue)
            {
                var contact = await store.FindDeclarationContactForUpdateAsync(retailerId, cancellationToken)
                    ?? throw RetailerOperationException.InvalidTransition("Retailer declaration contact was not found.");
                var candidates = await store.FindUnassignedRetailerAccountsAsync(
                    contact.Email.ToLowerInvariant(), contact.Phone, cancellationToken);
                // Reusing one of several matches would leave two accounts with the same email/phone,
                // which breaks phone login and OTP lookup. Ask Admin to resolve the duplicates instead.
                if (candidates.Count > 1)
                    throw RetailerOperationException.Conflict(
                        "Có nhiều tài khoản Retailer chưa liên kết trùng email hoặc số điện thoại của hồ sơ này (" +
                        string.Join(", ", candidates.Select(item => $"{item.Email} / {item.Phone}")) +
                        "). Vui lòng xóa hoặc sửa tài khoản trùng trước khi duyệt.");
                var account = candidates.SingleOrDefault();
                if (account is null)
                {
                    account = new UserAccount
                    {
                        Id = Guid.NewGuid(),
                        IdentityProvider = IdentityProviders.Local,
                        Email = contact.Email,
                        Phone = contact.Phone,
                        FullName = contact.ContactName,
                        Role = SystemRoles.Retailer,
                        IsActive = false,
                        CreatedAt = reviewedAt,
                        UpdatedAt = reviewedAt
                    };
                    store.AddContactAccount(account);
                }
                else
                {
                    account.Email = contact.Email;
                    account.Phone = contact.Phone;
                    account.FullName = contact.ContactName;
                    account.UpdatedAt = reviewedAt;
                }
                retailer.UserAccountId = account.Id;
                store.RemoveDeclarationContact(contact);
                accountCreatedEmail = new RetailerAccountCreatedEmail(
                    account.Email, account.FullName, retailer.Name, string.Empty, contact.Phone);
            }
            var assignment = await store.FindActiveAssignmentForUpdateAsync(retailerId, cancellationToken);
            if (assignment is not null && assignment.ResponsibleSalesUserId is null &&
                await store.CanDeclareForGroupAsync(retailer.DeclaredByUserId, retailer.RegionId, assignment.SalesGroupId, cancellationToken))
            {
                assignment.ResponsibleSalesUserId = retailer.DeclaredByUserId;
                AddAudit(retailerId, reviewerUserId, "RetailerSalesOwnerChanged",
                    JsonSerializer.Serialize(new { salesUserId = (Guid?)null }),
                    JsonSerializer.Serialize(new { salesUserId = assignment.ResponsibleSalesUserId }), null, reviewedAt);
            }
            retailer.Code = await store.NextBusinessCodeAsync(cancellationToken);
            retailer.CreditTermDays = creditTermDays!.Value;
            retailer.CreditLimit = creditLimit!.Value;
        }
        retailer.ReviewedByUserId = reviewerUserId;
        retailer.ReviewedAt = reviewedAt;
        retailer.ReviewReason = reason;
        retailer.UpdatedAt = retailer.ReviewedAt.Value;
        AddAudit(retailer.Id, reviewerUserId, approve ? "RetailerDeclarationApproved" : "RetailerDeclarationRejected",
            null, JsonSerializer.Serialize(new { retailer.Status, retailer.CreditTermDays, retailer.CreditLimit }), reason, retailer.UpdatedAt);
        // Retailer status, business code and the Retailer user account are committed in one
        // SaveChanges (single implicit transaction): either both records exist or neither does.
        await store.SaveChangesAsync(cancellationToken);

        // Only notify after the commit succeeded so an email is never sent for a rolled-back approval.
        if (accountCreatedEmail is not null)
            await NotifyAccountCreatedAsync(retailer.Id, reviewerUserId,
                accountCreatedEmail with { RetailerCode = retailer.Code }, cancellationToken);
        return await GetResultAsync(retailerId, cancellationToken);
    }

    public async Task<RetailerDetails> UpdateCreditTermsAsync(
        Guid retailerId, Guid actorUserId, int creditTermDays, decimal creditLimit,
        string? reason, CancellationToken cancellationToken)
    {
        if (creditLimit < 0)
            throw RetailerOperationException.Validation("Credit limit cannot be negative.");
        var retailer = await store.FindForUpdateAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        if (retailer.Status != RetailerStatuses.Active)
            throw RetailerOperationException.InvalidTransition("Credit terms can be updated only for an active Retailer.");
        if (creditTermDays != retailer.CreditTermDays && !(await CreditTermDaysAsync(cancellationToken)).Contains(creditTermDays))
            throw RetailerOperationException.Validation("Select a configured credit term.");
        reason = Clean(reason, 2000, "Credit-term update reason");
        if (string.IsNullOrWhiteSpace(reason))
            throw RetailerOperationException.Validation("A reason is required when changing credit terms.");
        var before = new { retailer.CreditTermDays, retailer.CreditLimit };
        retailer.CreditTermDays = creditTermDays;
        retailer.CreditLimit = creditLimit;
        retailer.UpdatedAt = timeProvider.GetUtcNow();
        AddAudit(retailer.Id, actorUserId, "RetailerCreditTermsUpdated",
            JsonSerializer.Serialize(before), JsonSerializer.Serialize(new { retailer.CreditTermDays, retailer.CreditLimit }),
            reason, retailer.UpdatedAt);
        await store.SaveChangesAsync(cancellationToken);
        return await GetResultAsync(retailerId, cancellationToken);
    }

    // Preserves the internal call shape used by pre-credit-limit tests and integrations. HTTP
    // review requests always use the overload above and must explicitly supply the limit.
    public Task<RetailerDetails> ReviewAsync(
        Guid retailerId, Guid reviewerUserId, bool approve, int? creditTermDays,
        string? reason, CancellationToken cancellationToken) =>
        ReviewAsync(retailerId, reviewerUserId, approve, creditTermDays, 0m, reason, cancellationToken);

    private async Task NotifyAccountCreatedAsync(
        Guid retailerId, Guid reviewerUserId, RetailerAccountCreatedEmail email,
        CancellationToken cancellationToken)
    {
        string action;
        string? failure = null;
        try
        {
            await emailSender.SendRetailerAccountCreatedAsync(email, cancellationToken);
            action = "RetailerAccountCreatedEmailSent";
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The approval is already committed. A delivery failure must not turn the response into
            // an error; the Retailer can still sign in with phone + empty password and request an OTP.
            action = "RetailerAccountCreatedEmailFailed";
            failure = exception.GetType().Name;
        }

        AddAudit(retailerId, reviewerUserId, action, null,
            JsonSerializer.Serialize(new { Recipient = email.RecipientEmail, Failure = failure }),
            null, timeProvider.GetUtcNow());
        await store.SaveChangesAsync(CancellationToken.None);
    }

    public async Task<RetailerDetails> SetActiveAsync(
        Guid retailerId, bool isActive, Guid actorUserId, CancellationToken cancellationToken)
    {
        var retailer = await store.FindForUpdateAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        var requiredStatus = isActive ? RetailerStatuses.Inactive : RetailerStatuses.Active;
        if (retailer.Status != requiredStatus)
            throw RetailerOperationException.InvalidTransition(
                isActive ? "Only an inactive Retailer can be reactivated." : "Only an active Retailer can be inactivated.");
        if (isActive) EnsureMlorReadyForReview(await ActiveMlorAsync(retailerId, cancellationToken));
        retailer.Status = isActive ? RetailerStatuses.Active : RetailerStatuses.Inactive;
        retailer.UpdatedAt = timeProvider.GetUtcNow();
        AddAudit(retailer.Id, actorUserId,
            isActive ? "RetailerReactivated" : "RetailerInactivated", null,
            JsonSerializer.Serialize(new { retailer.Status }), null, retailer.UpdatedAt);
        await store.SaveChangesAsync(cancellationToken);
        return await GetResultAsync(retailerId, cancellationToken);
    }

    public async Task<RetailerOrderEligibility> CheckOrderEligibilityAsync(
        Guid salesUserId, Guid retailerId, CancellationToken cancellationToken)
    {
        var retailer = await store.FindViewAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        var reasons = new List<string>();
        if (!await store.IsActiveSalesUserAsync(salesUserId, cancellationToken))
            reasons.Add("Only an active Sales user can create a Retailer order.");
        if (retailer.Retailer.Status != RetailerStatuses.Active)
            reasons.Add("Retailer must be approved and active before ordering.");
        if (retailer.Retailer.CreditTermDays < 0)
            reasons.Add("Retailer credit term is invalid.");

        var access = reasons.Count == 0
            ? await store.FindTerritoryAccessAsync(salesUserId, retailerId, cancellationToken)
            : null;
        if (reasons.Count == 0 && access is null)
            reasons.Add("Retailer is outside the Sales user's assigned territory.");

        return new RetailerOrderEligibility(salesUserId, retailerId, reasons.Count == 0,
            access?.SalesGroupId, access?.SalesGroupCode, retailer.Retailer.Status,
            retailer.Retailer.CreditTermDays, reasons);
    }

    public async Task<RetailerMlorResolutionResult> ResolveMlorAsync(
        Guid retailerId, Guid productId, Guid actorUserId, string actorRole,
        CancellationToken cancellationToken)
    {
        await GetAsync(retailerId, actorUserId, actorRole, cancellationToken);
        var product = await store.FindProductAsync(productId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Product was not found.");
        var active = await ActiveMlorAsync(retailerId, cancellationToken);
        var skuRule = active.SingleOrDefault(item => item.Mlor.ProductId == productId);
        if (skuRule is not null)
            return ToResolution(retailerId, productId, "Sku", skuRule, null);

        var categories = (await store.ListCategoriesAsync(cancellationToken)).ToDictionary(item => item.Id);
        var currentCategoryId = product.ProductCategoryId;
        var visited = new HashSet<Guid>();
        while (visited.Add(currentCategoryId))
        {
            var categoryRule = active.SingleOrDefault(item => item.Mlor.ProductCategoryId == currentCategoryId);
            if (categoryRule is not null)
                return ToResolution(retailerId, productId, "Category", categoryRule, currentCategoryId);
            if (!categories.TryGetValue(currentCategoryId, out var category) || !category.ParentCategoryId.HasValue)
                break;
            currentCategoryId = category.ParentCategoryId.Value;
        }

        // Category-level default MLOR before the system default.
        if (CategoryDefaultMlor.Resolve(product.ProductCategoryId, categories) is { } categoryDefault)
            return new RetailerMlorResolutionResult(retailerId, productId, CategoryDefaultMlor.Scope, null,
                categoryDefault.DefaultMlorVersion, categoryDefault.Id, categoryDefault.DefaultMlorRatio!.Value,
                null, timeProvider.GetUtcNow());

        var defaultConfiguration = await store.FindCurrentConfigurationAsync(
            BusinessConfigurationKeys.DefaultMlorRatio, cancellationToken)
            ?? throw RetailerOperationException.InvalidTransition("No default MLOR configuration is active.");
        using var document = JsonDocument.Parse(defaultConfiguration.ConfigValue);
        if (!document.RootElement.TryGetDecimal(out var defaultRatio) || defaultRatio <= 0 || defaultRatio >= 1)
            throw RetailerOperationException.InvalidTransition("The default MLOR configuration is invalid.");
        return new RetailerMlorResolutionResult(retailerId, productId, "Default", null,
            defaultConfiguration.Version, null, defaultRatio, null, timeProvider.GetUtcNow());
    }

    private async Task<RetailerView> RequireViewAsync(Guid id, CancellationToken cancellationToken) =>
        await store.FindViewAsync(id, cancellationToken)
        ?? throw RetailerOperationException.NotFound("Retailer was not found.");

    private async Task EnsureNoDuplicateAsync(
        RetailerInput input, Guid? excludedRetailerId, CancellationToken cancellationToken)
    {
        // Checked one value at a time so the error names the field the user has to change.
        // The unused contact argument is a value validation never lets through (not digits, no "@"),
        // so it cannot match a stored phone or email - not even an account saved with an empty phone.
        const string noMatch = "-";
        var name = input.Name.ToLowerInvariant();
        var phone = input.Phone.ToLowerInvariant();
        var email = input.Email.ToLowerInvariant();
        if (await store.FindDuplicateAsync(name, phone, null, null, excludedRetailerId, cancellationToken) is not null ||
            await store.ContactAccountExistsAsync(input.Phone, noMatch, excludedRetailerId, cancellationToken))
            throw RetailerOperationException.Duplicate("phone",
                "Số điện thoại này đã được dùng cho một điểm bán hoặc tài khoản khác. Vui lòng nhập số điện thoại khác.");
        if (await store.FindDuplicateAsync(name, null, email, null, excludedRetailerId, cancellationToken) is not null ||
            await store.ContactAccountExistsAsync(noMatch, input.Email, excludedRetailerId, cancellationToken))
            throw RetailerOperationException.Duplicate("email",
                "Email này đã được dùng cho một điểm bán hoặc tài khoản khác. Vui lòng nhập email khác.");
        if (input.Address is not null &&
            await store.FindDuplicateAsync(name, null, null, input.Address.ToLowerInvariant(), excludedRetailerId, cancellationToken) is { } sameStore)
            throw RetailerOperationException.Duplicate("name",
                $"Đã có điểm bán cùng tên và địa chỉ trong hệ thống (mã {sameStore.Code}).");
    }

    private static RetailerInput Validate(
        string name, string? contactName, string? phone, string? email, string? address,
        string retailerType, decimal forecastRevenue, decimal storeSizeSquareMeters,
        decimal purchasingCapacity, int purchaseFrequencyPerMonth, int creditTermDays,
        string? assessmentNote)
    {
        name = Clean(name, 200, "Retailer name")
            ?? throw RetailerOperationException.Validation("Retailer name is required.");
        if (name.Length < 2) throw RetailerOperationException.Validation("Retailer name must contain at least 2 characters.");
        contactName = Clean(contactName, 150, "Contact name")
            ?? throw RetailerOperationException.Validation("Contact name is required.");
        phone = Clean(phone, 20, "Phone");
        phone = phone is null ? null : new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (phone is null || phone.Length != 10 || phone[0] != '0')
            throw RetailerOperationException.Validation("Phone must contain 10 digits and start with 0.");
        email = Clean(email, 150, "Email")?.ToLowerInvariant()
            ?? throw RetailerOperationException.Validation("Email is required.");
        try { _ = new System.Net.Mail.MailAddress(email); }
        catch (FormatException) { throw RetailerOperationException.Validation("Email is invalid."); }
        address = Clean(address, 2000, "Address");
        assessmentNote = Clean(assessmentNote, 4000, "Assessment note");
        retailerType = retailerType.Trim();
        if (retailerType.Length is < 1 or > 30)
            throw RetailerOperationException.Validation("Retailer type is invalid.");
        if (forecastRevenue < 0 || purchasingCapacity < 0 || storeSizeSquareMeters <= 0)
            throw RetailerOperationException.Validation("Revenue and capacity cannot be negative, and store size must be positive.");
        if (purchaseFrequencyPerMonth <= 0)
            throw RetailerOperationException.Validation("Purchase frequency must be greater than zero.");
        if (creditTermDays is < 0 or > 3650)
            throw RetailerOperationException.Validation("Credit term must be between 0 and 3650 days.");
        return new(name, contactName, phone, email, address, retailerType, forecastRevenue,
            storeSizeSquareMeters, purchasingCapacity, purchaseFrequencyPerMonth, creditTermDays, assessmentNote);
    }

    private static void Apply(Retailer retailer, RetailerInput input, Guid assessorId, DateTimeOffset now)
    {
        retailer.Name = input.Name;
        retailer.Address = input.Address;
        retailer.RetailerType = input.RetailerType;
        retailer.ForecastRevenue = input.ForecastRevenue;
        retailer.StoreSizeSquareMeters = input.StoreSizeSquareMeters;
        retailer.PurchasingCapacity = input.PurchasingCapacity;
        retailer.PurchaseFrequencyPerMonth = input.PurchaseFrequencyPerMonth;
        retailer.RequestedCreditTermDays = input.RequestedCreditTermDays;
        retailer.AssessmentNote = input.AssessmentNote;
        retailer.AssessedByUserId = assessorId;
        retailer.AssessedAt = now;
        retailer.UpdatedAt = now;
    }

    private static string? NormalizeStatusFilter(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return null;
        var valid = new[] { RetailerStatuses.Draft, RetailerStatuses.PendingApproval, RetailerStatuses.Active, RetailerStatuses.Rejected, RetailerStatuses.Inactive };
        return valid.FirstOrDefault(item => item.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw RetailerOperationException.Validation("Retailer status is invalid.");
    }

    private static string? Clean(string? value, int maxLength, string label)
    {
        value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (value?.Length > maxLength) throw RetailerOperationException.Validation($"{label} cannot exceed {maxLength} characters.");
        return value;
    }

    private RetailerDetails ToDetails(RetailerView view, IReadOnlyCollection<RetailerMlorView> mlors)
    {
        var item = view.Retailer;
        var storefrontImageUrl = string.IsNullOrWhiteSpace(item.StorefrontImageBlobKey)
            ? null
            : images.GetReadUrl(ImageCategory.RetailerStorefront, item.StorefrontImageBlobKey);
        var generalInformation = new RetailerGeneralInformation(item.Name, view.ContactName, view.Phone,
            view.Email, item.Address, view.Location?.Latitude, view.Location?.Longitude,
            view.Location?.ProviderPlaceId, view.Location?.Version ?? 0, item.RetailerType,
            item.ForecastRevenue ?? 0, item.StoreSizeSquareMeters ?? 0,
            item.PurchasingCapacity ?? 0, item.PurchaseFrequencyPerMonth, item.RequestedCreditTermDays,
            item.AssessmentNote);
        var declarations = mlors.Select(ToMlorResult).OrderBy(value => value.Scope)
            .ThenBy(value => value.CategoryCode ?? value.ProductSku, StringComparer.Ordinal).ToArray();
        return new(item.Id, item.RegionId, view.SalesGroupId, view.SalesGroupCode, item.Code, item.Name,
            view.ContactName, view.Phone, view.Email, item.Address,
            view.Location?.Latitude, view.Location?.Longitude, view.Location?.ProviderPlaceId,
            view.Location?.Version ?? 0, item.Status, item.RetailerType,
            item.ForecastRevenue ?? 0, item.StoreSizeSquareMeters ?? 0,
            item.PurchasingCapacity ?? 0, item.PurchaseFrequencyPerMonth, item.CreditTermDays, item.CreditLimit,
            item.RequestedCreditTermDays,
            item.AssessmentNote, item.DeclaredByUserId,
            item.UserAccountId,
            item.ReviewedByUserId, item.ReviewedAt, item.ReviewReason, item.CreatedAt, item.UpdatedAt,
            storefrontImageUrl, generalInformation, declarations, declarations.Length > 0,
            view.DeclaredByName, view.ResponsibleSalesName);
    }

    /// <summary>
    /// Uploads or replaces a retailer's storefront photo. Only metadata (the blob key) is stored; the
    /// old blob is deleted after the new key is saved. Does not change retailer status or activation.
    /// </summary>
    public async Task<RetailerDetails> SetStorefrontImageAsync(
        Guid retailerId, Guid actorUserId, string actorRole,
        Storage.ImageUpload upload, CancellationToken cancellationToken)
    {
        var retailer = await store.FindForUpdateAsync(retailerId, cancellationToken)
            ?? throw RetailerOperationException.NotFound("Retailer was not found.");
        // Sales may upload only for a declaration they own; Retailers only for their own account.
        if (actorRole == SystemRoles.Sales && retailer.DeclaredByUserId != actorUserId)
            throw RetailerOperationException.Forbidden("You can only update images for your own declarations.");
        if (actorRole == SystemRoles.Retailer && retailer.UserAccountId != actorUserId)
            throw RetailerOperationException.Forbidden("You can only update your own storefront image.");

        var previousKey = retailer.StorefrontImageBlobKey;
        var stored = await images.ValidateAndUploadAsync(
            ImageCategory.RetailerStorefront, upload, cancellationToken);
        retailer.StorefrontImageBlobKey = stored.BlobKey;
        retailer.UpdatedAt = timeProvider.GetUtcNow();
        await store.SaveChangesAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(previousKey))
            await images.DeleteAsync(ImageCategory.RetailerStorefront, previousKey, cancellationToken);
        return await GetResultAsync(retailerId, cancellationToken);
    }

    private async Task<RetailerDetails> GetResultAsync(Guid retailerId, CancellationToken cancellationToken)
    {
        var view = await RequireViewAsync(retailerId, cancellationToken);
        var mlors = await store.ListMlorDeclarationsAsync([retailerId], false, false, cancellationToken);
        return ToDetails(view, mlors) with { SalesHistory = await store.ListSalesHistoryAsync(retailerId, cancellationToken) };
    }

    private async Task<Dictionary<Guid, IReadOnlyCollection<RetailerMlorView>>> ListMlorLookupAsync(
        IEnumerable<Guid> retailerIds, bool includeInactive, CancellationToken cancellationToken)
    {
        var ids = retailerIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        return (await store.ListMlorDeclarationsAsync(ids, includeInactive, false, cancellationToken))
            .GroupBy(item => item.Mlor.RetailerId)
            .ToDictionary(group => group.Key, group => (IReadOnlyCollection<RetailerMlorView>)group.ToArray());
    }

    private Task<IReadOnlyCollection<RetailerMlorView>> ActiveMlorAsync(
        Guid retailerId, CancellationToken cancellationToken) =>
        store.ListMlorDeclarationsAsync([retailerId], false, false, cancellationToken);

    private async Task<IReadOnlyCollection<RetailerProductMlor>> ReplaceMlorDeclarationsAsync(
        Retailer retailer, Guid actorUserId, IReadOnlyCollection<RetailerMlorData> definitions,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        definitions ??= [];
        var normalized = new List<RetailerMlorData>(definitions.Count);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            var hasCategory = definition.ProductCategoryId.HasValue;
            var hasProduct = definition.ProductId.HasValue;
            if (hasCategory == hasProduct)
                throw RetailerOperationException.Validation("Each MLOR declaration must select exactly one Category or SKU scope.");
            if (definition.MinimumLifeRatio <= 0 || definition.MinimumLifeRatio >= 1)
                throw RetailerOperationException.Validation("MLOR ratio must be greater than 0 and less than 1.");

            if (hasCategory)
            {
                var category = await store.FindCategoryAsync(definition.ProductCategoryId!.Value, cancellationToken)
                    ?? throw RetailerOperationException.NotFound("MLOR Category was not found.");
                if (!category.IsActive)
                    throw RetailerOperationException.Validation("MLOR Category must be active.");
                if (definition.MinimumLifeHours.HasValue)
                    throw RetailerOperationException.Validation("Minimum life hours can only be set for an SKU scope.");
            }
            else
            {
                var product = await store.FindProductAsync(definition.ProductId!.Value, cancellationToken)
                    ?? throw RetailerOperationException.NotFound("MLOR SKU was not found.");
                if (product.Status == "Inactive")
                    throw RetailerOperationException.Validation("MLOR SKU must not be inactive.");
                if (definition.MinimumLifeHours is < 0 || definition.MinimumLifeHours > product.ShelfLifeHours)
                    throw RetailerOperationException.Validation("Minimum life hours must be within the SKU shelf life.");
            }

            var key = hasCategory ? $"category:{definition.ProductCategoryId}" : $"sku:{definition.ProductId}";
            if (!keys.Add(key))
                throw RetailerOperationException.Validation("A declaration cannot contain duplicate MLOR scopes.");
            normalized.Add(definition);
        }

        var history = await store.ListMlorDeclarationsAsync([retailer.Id], true, true, cancellationToken);
        var retainedIds = new HashSet<Guid>();
        var active = new List<RetailerProductMlor>(normalized.Count);
        foreach (var definition in normalized)
        {
            var scopedHistory = history.Where(item => SameScope(item.Mlor, definition)).Select(item => item.Mlor).ToArray();
            var current = scopedHistory.SingleOrDefault(item => item.IsActive);
            if (current is not null && current.MinimumLifeRatio == definition.MinimumLifeRatio &&
                current.MinimumLifeHours == definition.MinimumLifeHours)
            {
                retainedIds.Add(current.Id);
                active.Add(current);
                continue;
            }
            if (current is not null)
            {
                current.IsActive = false;
                current.EffectiveTo = now;
            }
            var next = new RetailerProductMlor
            {
                Id = Guid.NewGuid(),
                RetailerId = retailer.Id,
                ProductCategoryId = definition.ProductCategoryId,
                ProductId = definition.ProductId,
                MinimumLifeRatio = definition.MinimumLifeRatio,
                MinimumLifeHours = definition.MinimumLifeHours,
                Version = scopedHistory.Length == 0 ? 1 : scopedHistory.Max(item => item.Version) + 1,
                UpdatedByUserId = actorUserId,
                EffectiveFrom = now,
                IsActive = true
            };
            store.AddMlor(next);
            active.Add(next);
        }

        foreach (var obsolete in history.Select(item => item.Mlor)
            .Where(item => item.IsActive && !retainedIds.Contains(item.Id) &&
                !active.Any(candidate => candidate.Id == item.Id)))
        {
            obsolete.IsActive = false;
            obsolete.EffectiveTo = now;
        }

        AddAudit(retailer.Id, actorUserId, "RetailerMlorDeclarationsReplaced", null,
            JsonSerializer.Serialize(active.Select(item => new
            {
                item.Id,
                item.ProductCategoryId,
                item.ProductId,
                item.MinimumLifeRatio,
                item.MinimumLifeHours,
                item.Version
            })), null, now);
        return active;
    }

    private static bool SameScope(RetailerProductMlor item, RetailerMlorData definition) =>
        item.ProductCategoryId == definition.ProductCategoryId && item.ProductId == definition.ProductId;

    private static void EnsureMlorReadyForReview(IReadOnlyCollection<RetailerMlorView> mlors) =>
        EnsureMlorReadyForReview(mlors.Select(item => item.Mlor).ToArray());

    private static void EnsureMlorReadyForReview(IReadOnlyCollection<RetailerProductMlor> mlors)
    {
        if (mlors.Count == 0 || mlors.Any(item => !item.IsActive ||
            (item.ProductCategoryId.HasValue == item.ProductId.HasValue) ||
            item.MinimumLifeRatio <= 0 || item.MinimumLifeRatio >= 1))
            throw RetailerOperationException.Validation(
                "A Retailer declaration requires at least one valid Category or SKU MLOR entry before review or activation.");
    }

    private void AddAudit(Guid retailerId, Guid actorUserId, string action,
        string? oldValues, string? newValues, string? reason, DateTimeOffset createdAt) =>
        store.AddAuditLog(new AuditLog
        {
            Id = Guid.NewGuid(),
            UserAccountId = actorUserId,
            EntityName = nameof(Retailer),
            EntityId = retailerId,
            Action = action,
            OldValues = oldValues,
            NewValues = newValues,
            Reason = reason,
            CreatedAt = createdAt
        });

    private static string GeneralInformationAuditJson(
        Retailer retailer, string contactName, string phone, string email) => JsonSerializer.Serialize(new
    {
        retailer.Name,
        ContactName = contactName,
        Phone = phone,
        Email = email,
        retailer.Address,
        retailer.RetailerType,
        retailer.ForecastRevenue,
        retailer.StoreSizeSquareMeters,
        retailer.PurchasingCapacity,
        retailer.PurchaseFrequencyPerMonth,
        retailer.RequestedCreditTermDays,
        retailer.AssessmentNote,
        retailer.Status
    });

    private static RetailerMlorDeclarationResult ToMlorResult(RetailerMlorView view) => new(
        view.Mlor.Id, view.Mlor.RetailerId,
        view.Mlor.ProductId.HasValue ? "Sku" : "Category",
        view.Mlor.ProductCategoryId, view.CategoryCode, view.CategoryName,
        view.Mlor.ProductId, view.ProductSku, view.ProductName,
        view.Mlor.MinimumLifeRatio, view.Mlor.MinimumLifeHours, view.Mlor.Version,
        view.Mlor.UpdatedByUserId, view.Mlor.EffectiveFrom, view.Mlor.EffectiveTo,
        view.Mlor.IsActive);

    private RetailerMlorResolutionResult ToResolution(
        Guid retailerId, Guid productId, string scope, RetailerMlorView view, Guid? categoryId) => new(
        retailerId, productId, scope, view.Mlor.Id, view.Mlor.Version, categoryId,
        view.Mlor.MinimumLifeRatio, view.Mlor.MinimumLifeHours, timeProvider.GetUtcNow());

    private sealed record RetailerInput(
        string Name, string ContactName, string Phone, string Email, string? Address,
        string RetailerType, decimal ForecastRevenue, decimal StoreSizeSquareMeters,
        decimal PurchasingCapacity, int PurchaseFrequencyPerMonth, int RequestedCreditTermDays,
        string? AssessmentNote);

    private async Task ApplyLocationAsync(
        Guid retailerId, decimal? latitude, decimal? longitude, string? providerPlaceId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (latitude.HasValue != longitude.HasValue)
            throw RetailerOperationException.Validation("Latitude and longitude must be supplied together.");
        if (!latitude.HasValue) return;
        if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw RetailerOperationException.Validation("Retailer coordinates are outside the valid range.");
        var location = await store.FindLocationForUpdateAsync(retailerId, cancellationToken);
        if (location is null)
        {
            location = new MapLocation
            {
                Id = Guid.NewGuid(),
                RetailerId = retailerId,
                Provider = "Manual",
                Version = 1,
                CreatedAt = now
            };
            store.AddLocation(location);
        }
        else
        {
            location.Version++;
        }
        location.Latitude = latitude.Value;
        location.Longitude = longitude!.Value;
        location.ProviderPlaceId = string.IsNullOrWhiteSpace(providerPlaceId) ? null : providerPlaceId.Trim();
        location.NormalizedAt = null;
        location.UpdatedAt = now;
    }
}

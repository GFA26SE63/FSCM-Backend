using System.Text.Json;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Retailers;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.UnitTests.Storage;

namespace FSCM.UnitTests.Retailers;

internal sealed class RetailerFixture : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2027, 1, 10, 3, 0, 0, TimeSpan.Zero);
    internal static readonly Guid Id = Guid.Parse("b1000000-0000-0000-0000-000000000001");
    internal static readonly Guid Actor = Guid.Parse("b1000000-0000-0000-0000-000000000002");
    internal static readonly Guid Region = Guid.Parse("b1000000-0000-0000-0000-000000000003");
    internal static readonly Guid Group = Guid.Parse("b1000000-0000-0000-0000-000000000004");
    internal static readonly Guid Category = Guid.Parse("b1000000-0000-0000-0000-000000000005");
    internal static readonly Guid Parent = Guid.Parse("b1000000-0000-0000-0000-000000000006");
    internal static readonly Guid ProductId = Guid.Parse("b1000000-0000-0000-0000-000000000007");
    internal static readonly Guid AccountId = Guid.Parse("b1000000-0000-0000-0000-000000000008");
    private readonly CancellationTokenSource cancellation = new();
    internal CancellationToken Token => cancellation.Token;
    internal RetailerCaseStore Store { get; } = new();
    internal RetailerCaseEmail Email { get; } = new();
    internal FakeImageStorage Images { get; } = new();
    internal RetailerService Service => new(Store, new Clock(), Email, Images.ToUploadService());
    internal Retailer Row => Store.Row!;
    internal RetailerFixture(string status = RetailerStatuses.Draft)
    {
        Store.Row = new() { Id = Id, RegionId = Region, Code = status is RetailerStatuses.Active or RetailerStatuses.Inactive ? "00000001" : "KB-0001",
            Name = "Corner store", Status = status, RetailerType = RetailerTypes.GroceryStore, Address = "10 Main Street", ForecastRevenue = 1000, StoreSizeSquareMeters = 20,
            PurchasingCapacity = 500, PurchaseFrequencyPerMonth = 4, CreditTermDays = 7, CreditLimit = 5000, RequestedCreditTermDays = 14, AssessmentNote = "Survey",
            DeclaredByUserId = Actor, UserAccountId = status is RetailerStatuses.Active or RetailerStatuses.Inactive ? AccountId : null, CreatedAt = Now.AddDays(-20), UpdatedAt = Now.AddDays(-3) };
        Store.Contact = new() { RetailerId = Id, ContactName = "Contact", Phone = "0901234567", Email = "contact@example.test", CreatedAt = Now.AddDays(-20), UpdatedAt = Now.AddDays(-3) };
        Store.Assignment = new() { Id = Guid.NewGuid(), RetailerId = Id, SalesGroupId = Group, AssignedAt = Now.AddDays(-20), IsActive = true };
        Store.Accounts.Add(Account(AccountId));
        Store.Categories.AddRange([new() { Id = Parent, Code = "CAT-01", Name = "Beverages", IsActive = true }, new() { Id = Category, ParentCategoryId = Parent, Code = "CAT-02", Name = "Milk", IsActive = true }]);
        Store.Product = new() { Id = ProductId, ProductCategoryId = Category, Sku = "SKU01", Name = "Milk", Status = "Published", Unit = "Carton", ShelfLifeHours = 1440 };
        Mlor();
    }
    internal static UserAccount Account(Guid id, string email = "contact@example.test", string phone = "0901234567")
    {
        var role = new RoleDefinition { Id = Guid.Parse("b1000000-0000-0000-0000-000000000009"), Code = SystemRoles.Retailer, Name = "Retailer", BaseRole = SystemRoles.Retailer, IsSystem = true };
        return new() { Id = id, Email = email, Phone = phone, FullName = "Contact", Role = SystemRoles.Retailer, RoleDefinitionId = role.Id, RoleDefinition = role,
            IdentityProvider = IdentityProviders.Local, IsActive = false, CreatedAt = Now.AddDays(-30), UpdatedAt = Now.AddDays(-3) };
    }
    internal RetailerProductMlor Mlor(Guid? product = null, Guid? category = null, decimal ratio = .25m)
    {
        var row = new RetailerProductMlor { Id = Guid.NewGuid(), RetailerId = Id, ProductId = product, ProductCategoryId = product.HasValue ? null : category ?? Category,
            MinimumLifeRatio = ratio, Version = 2, IsActive = true, UpdatedByUserId = Actor, EffectiveFrom = Now.AddDays(-10) };
        Store.Mlors.Add(row); return row;
    }
    internal void Config(string key, string json, int version = 3) => Store.Configurations.Add(new() { Id = Guid.NewGuid(), ConfigKey = key, ConfigValue = json, Version = version, IsActive = true, EffectiveFrom = Now.AddDays(-1) });
    internal Task<RetailerDetails> Submit() => Service.SubmitForReviewAsync(Id, Actor, Token);
    internal Task<RetailerDetails> Status(bool active = false) => Service.SetActiveAsync(Id, active, Actor, Token);
    internal Task<RetailerDetails> Credit(int days = 14, decimal limit = 1000, string? reason = " assessed ") => Service.UpdateCreditTermsAsync(Id, Actor, days, limit, reason, Token);
    internal Task<RetailerDetails> Review(bool approve = true, int? days = 14, decimal? limit = 1000, string? reason = " reviewed ") => Service.ReviewAsync(Id, Actor, approve, days, limit, reason, Token);
    internal Task<RetailerOrderEligibility> Eligibility() => Service.CheckOrderEligibilityAsync(Actor, Id, Token);
    internal Task<RetailerMlorResolutionResult> Resolve() => Service.ResolveMlorAsync(Id, ProductId, Actor, SystemRoles.Sales, Token);
    internal UpdateRetailerProfileData ProfileData => new(" Updated store ", " Updated contact ", "090 222-3333", " UPDATED@example.test ", " 20 New Street ",
        RetailerTypes.GroceryStore, 2000, 30, 600, 6, 30, " New survey ", null, null, null);
    internal Task<RetailerDetails> Profile(UpdateRetailerProfileData? data = null) => Service.UpdateProfileAsync(Id, Actor, SystemRoles.Admin, data ?? ProfileData, Token);
    internal void Fresh()
    {
        Store.Row = null; Store.Contact = null; Store.Assignment = null; Store.Accounts.Clear(); Store.Mlors.Clear();
    }
    internal Task<RetailerDetails> Declare(UpdateRetailerProfileData? data = null, IReadOnlyCollection<RetailerMlorData>? mlors = null, bool submit = false)
    {
        data ??= ProfileData;
        return Service.DeclareAsync(Actor, Region, Group, data.Name, data.ContactName, data.Phone, data.Email, data.Address, data.RetailerType,
            data.ForecastRevenue, data.StoreSizeSquareMeters, data.PurchasingCapacity, data.PurchaseFrequencyPerMonth, data.RequestedCreditTermDays, data.AssessmentNote,
            data.Latitude, data.Longitude, data.ProviderPlaceId, mlors, submit, Token);
    }
    internal Task<RetailerDetails> AdminCreate(UpdateRetailerProfileData? data = null, IReadOnlyCollection<RetailerMlorData>? mlors = null)
    {
        data ??= ProfileData;
        return Service.CreateByAdminAsync(Actor, Region, Group, data.Name, data.ContactName, data.Phone, data.Email, data.Address, data.RetailerType,
            data.ForecastRevenue, data.StoreSizeSquareMeters, data.PurchasingCapacity, data.PurchaseFrequencyPerMonth, data.AssessmentNote,
            data.Latitude, data.Longitude, data.ProviderPlaceId, mlors, Token);
    }
    internal Task<RetailerDetails> Edit(UpdateRetailerProfileData? data = null, IReadOnlyCollection<RetailerMlorData>? mlors = null, bool submit = false)
    {
        data ??= ProfileData;
        return Service.UpdateDeclarationAsync(Id, Actor, data.Name, data.ContactName, data.Phone, data.Email, data.Address, data.RetailerType,
            data.ForecastRevenue, data.StoreSizeSquareMeters, data.PurchasingCapacity, data.PurchaseFrequencyPerMonth, data.RequestedCreditTermDays, data.AssessmentNote,
            data.Latitude, data.Longitude, data.ProviderPlaceId, mlors, submit, Token);
    }
    internal Task<IReadOnlyCollection<RetailerDetails>> List(string? status = null) => Service.ListAsync(Actor, SystemRoles.Sales, status, Token);
    internal Task<RetailerDetails> Read() => Service.GetAsync(Id, Actor, SystemRoles.Sales, Token);
    internal Task<RetailerPage> Search(string? status = null, string? text = null, string? scope = null, int page = 1, int size = 20, Guid[]? ids = null) => Service.SearchAsync(Actor, SystemRoles.Sales, status, text, scope, page, size, Token, ids);
    internal RetailerView Other(string code = "00000002", string name = "South shop", string status = RetailerStatuses.Active, bool mine = false)
    {
        var row = new Retailer { Id = Guid.Parse("b1000000-0000-0000-0000-000000000012"), RegionId = Region, Code = code, Name = name, Status = status,
            RetailerType = RetailerTypes.GroceryStore, Address = "South district", DeclaredByUserId = mine ? Actor : Guid.Parse("b1000000-0000-0000-0000-000000000010"),
            CreatedAt = Now.AddDays(-19), UpdatedAt = Now.AddDays(-2) };
        var view = new RetailerView(row, "Other contact", "0909999999", "other@example.test", Group, "SG01", null); Store.OtherViews.Add(view); return view;
    }
    internal async Task Error(Func<Task> action, string code, string message)
    { var error = await Assert.ThrowsAsync<RetailerOperationException>(action); Assert.Equal(code, error.Code); Assert.Equal(message, error.Message); NoWrites(); }
    internal void NoWrites()
    { Assert.Equal(0, Store.Saves); Assert.Empty(Store.Audits); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.RemovedContacts); Assert.Empty(Store.AddedLocations); Assert.Empty(Store.AddedRetailers); Assert.Empty(Store.AddedContacts); Assert.Empty(Store.AddedAssignments); Assert.Empty(Store.AddedMlors); Assert.Empty(Email.Sent); Assert.Empty(Images.Blobs); Assert.Empty(Images.Deleted); Tokens(); }
    internal void Tokens(bool notified = false)
    {
        var saves = Store.Calls.Where(c => c.Method == "SaveChangesAsync").ToArray();
        foreach (var call in Store.Calls)
            Assert.Equal(notified && call.Equals(saves.Last()) ? CancellationToken.None : Token, call.Token);
        Assert.All(Email.Sent, e => Assert.Equal(Token, e.Token));
    }
    internal void Details(RetailerDetails result, string status, int days = 7, decimal limit = 5000, string? owner = null)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(Region, result.RegionId); Assert.Equal(Group, result.SalesGroupId); Assert.Equal("SG01", result.SalesGroupCode);
        Assert.Equal("Corner store", result.Name); Assert.Equal(status, result.Status); Assert.Equal(days, result.CreditTermDays); Assert.Equal(limit, result.CreditLimit);
        Assert.Equal("Contact", result.ContactName); Assert.Equal("0901234567", result.Phone); Assert.Equal("contact@example.test", result.Email); Assert.Equal("10 Main Street", result.Address);
        Assert.Equal(RetailerTypes.GroceryStore, result.RetailerType); Assert.Equal(1000m, result.ForecastRevenue); Assert.Equal(20m, result.StoreSizeSquareMeters); Assert.Equal(500m, result.PurchasingCapacity); Assert.Equal(4, result.PurchaseFrequencyPerMonth);
        Assert.Equal(Actor, result.DeclaredByUserId); Assert.Equal(Now.AddDays(-20), result.CreatedAt); Assert.Equal(Now, result.UpdatedAt); Assert.Equal("Survey", result.AssessmentNote); Assert.Equal(14, result.RequestedCreditTermDays);
        Assert.Null(result.StorefrontImageUrl); Assert.Equal("Sales person", result.DeclaredByName); Assert.Equal(owner, result.ResponsibleSalesName);
        var history = Assert.Single(result.SalesHistory!); Assert.Equal(Actor, history.SalesUserId); Assert.Equal("Sales person", history.SalesName); Assert.Equal(Store.Assignment?.ResponsibleSalesUserId == Actor, history.IsActive);
    }
    internal AuditLog Audit(string action)
    {
        var row = Assert.Single(Store.Audits.Where(a => a.Action == action)); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(Id, row.EntityId); Assert.Equal("Retailer", row.EntityName); Assert.Equal(Actor, row.UserAccountId); Assert.Equal(Now, row.CreatedAt); return row;
    }
    internal void Submitted(RetailerDetails result)
    {
        Details(result, RetailerStatuses.PendingApproval); Assert.Equal(RetailerStatuses.PendingApproval, Row.Status); Assert.Null(Row.ReviewedAt); Assert.Null(Row.ReviewedByUserId); Assert.Null(Row.ReviewReason); Assert.Equal(Now, Row.UpdatedAt);
        var audit = Audit("RetailerDeclarationSubmitted"); Assert.Null(audit.OldValues); Assert.Null(audit.Reason); Assert.Equal("{\"Status\":\"PendingApproval\"}", audit.NewValues);
        Assert.Equal(1, Store.Saves); Assert.Single(Store.Audits); Assert.Empty(Store.AddedAccounts); Assert.Empty(Email.Sent); Assert.Empty(Store.RemovedContacts); Assert.True(result.CanSubmitForReview); Tokens();
    }
    internal void StatusChanged(RetailerDetails result, bool active)
    {
        var status = active ? RetailerStatuses.Active : RetailerStatuses.Inactive; Details(result, status); Assert.Equal(status, Row.Status); Assert.Equal(Now, Row.UpdatedAt); Assert.Equal(AccountId, Row.UserAccountId);
        Assert.False(Store.Accounts.Single().IsActive); Assert.Equal(Now.AddDays(-3), Store.Accounts.Single().UpdatedAt);
        var audit = Audit(active ? "RetailerReactivated" : "RetailerInactivated"); Assert.Null(audit.OldValues); Assert.Null(audit.Reason); using var doc = JsonDocument.Parse(audit.NewValues!); Assert.Equal(status, doc.RootElement.GetProperty("Status").GetString());
        Assert.Equal(1, Store.Saves); Assert.Single(Store.Audits); Assert.Empty(Email.Sent); Tokens();
    }
    internal void CreditChanged(RetailerDetails result, int days = 14, decimal limit = 1000, string reason = "assessed")
    {
        Details(result, RetailerStatuses.Active, days, limit); Assert.Equal(days, Row.CreditTermDays); Assert.Equal(limit, Row.CreditLimit); Assert.Equal(Now, Row.UpdatedAt);
        var audit = Audit("RetailerCreditTermsUpdated"); Assert.Equal(reason, audit.Reason);
        using var before = JsonDocument.Parse(audit.OldValues!); Assert.Equal(7, before.RootElement.GetProperty("CreditTermDays").GetInt32()); Assert.Equal(5000m, before.RootElement.GetProperty("CreditLimit").GetDecimal());
        using var after = JsonDocument.Parse(audit.NewValues!); Assert.Equal(days, after.RootElement.GetProperty("CreditTermDays").GetInt32()); Assert.Equal(limit, after.RootElement.GetProperty("CreditLimit").GetDecimal());
        Assert.Single(Store.Audits); Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.RemovedContacts); Assert.Empty(Email.Sent); Tokens();
    }
    internal void Reviewed(RetailerDetails result, bool approve = true, decimal limit = 1000, bool reused = false, string reason = "reviewed")
    {
        var status = approve ? RetailerStatuses.Active : RetailerStatuses.Rejected;
        Details(result, status, approve ? 14 : 7, approve ? limit : 5000, approve ? "Sales person" : null);
        Assert.Equal(approve ? "10005000" : "KB-0001", Row.Code); Assert.Equal(approve ? AccountId : (Guid?)null, Row.UserAccountId); Assert.Equal(Actor, Row.ReviewedByUserId); Assert.Equal(Now, Row.ReviewedAt); Assert.Equal(reason, Row.ReviewReason);
        Assert.Equal(status, result.Status); Assert.Equal(Actor, result.ReviewedByUserId); Assert.Equal(Now, result.ReviewedAt); Assert.Equal(reason, result.ReviewReason);
        var audit = Audit(approve ? "RetailerDeclarationApproved" : "RetailerDeclarationRejected"); Assert.Null(audit.OldValues); Assert.Equal(reason, audit.Reason);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal(status, json.RootElement.GetProperty("Status").GetString()); Assert.Equal(approve ? 14 : 7, json.RootElement.GetProperty("CreditTermDays").GetInt32()); Assert.Equal(approve ? limit : 5000, json.RootElement.GetProperty("CreditLimit").GetDecimal());
        Assert.Empty(Store.AddedAccounts);
        if (approve)
        {
            Assert.Equal(Actor, Store.Assignment!.ResponsibleSalesUserId); Assert.False(Store.Accounts.Single().IsActive); Assert.NotNull(Store.Accounts.Single().RoleDefinitionId);
            var owner = Audit("RetailerSalesOwnerChanged"); Assert.Equal("{\"salesUserId\":null}", owner.OldValues); using var ownerJson = JsonDocument.Parse(owner.NewValues!); Assert.Equal(Actor, ownerJson.RootElement.GetProperty("salesUserId").GetGuid());
        }
        if (reused)
        {
            var email = Assert.Single(Email.Sent).Email; Assert.Equal("contact@example.test", email.RecipientEmail); Assert.Equal("Contact", email.RecipientName); Assert.Equal("Corner store", email.RetailerName); Assert.Equal("10005000", email.RetailerCode);
            Assert.Single(Store.RemovedContacts); Assert.Null(Store.Contact); Assert.Equal(Now, Store.Accounts.Single().UpdatedAt); Assert.Equal(2, Store.Saves); Assert.Equal(3, Store.Audits.Count);
            Audit("RetailerAccountCreatedEmailSent"); Tokens(true);
            var saves = Store.Calls.Select((call, index) => (call, index)).Where(x => x.call.Method == "SaveChangesAsync").ToArray(); Assert.Equal(Token, saves[0].call.Token); Assert.Equal(CancellationToken.None, saves[1].call.Token);
        }
        else
        {
            Assert.Empty(Email.Sent); Assert.Empty(Store.RemovedContacts); Assert.Equal(1, Store.Saves); Assert.Equal(approve ? 2 : 1, Store.Audits.Count); Tokens();
        }
    }
    internal void Profiled(RetailerDetails result, string status = RetailerStatuses.Active, string name = "Updated store")
    {
        Assert.Equal(Id, result.Id); Assert.Equal(name, result.Name); Assert.Equal(name, Row.Name); Assert.Equal("Updated contact", result.ContactName); Assert.Equal("0902223333", result.Phone); Assert.Equal("updated@example.test", result.Email);
        Assert.Equal("20 New Street", result.Address); Assert.Equal(2000m, result.ForecastRevenue); Assert.Equal(30m, result.StoreSizeSquareMeters); Assert.Equal(600m, result.PurchasingCapacity); Assert.Equal(6, result.PurchaseFrequencyPerMonth); Assert.Equal(30, result.RequestedCreditTermDays); Assert.Equal("New survey", result.AssessmentNote);
        Assert.Equal(status, result.Status); Assert.Equal(status, Row.Status); Assert.Equal(status == RetailerStatuses.Active ? "00000001" : "KB-0001", Row.Code); Assert.Equal(7, result.CreditTermDays); Assert.Equal(5000m, result.CreditLimit); Assert.Equal(Region, result.RegionId); Assert.Equal(Actor, result.DeclaredByUserId);
        Assert.Equal(Now.AddDays(-20), result.CreatedAt); Assert.Equal(Now, result.UpdatedAt); Assert.Equal(Actor, Row.AssessedByUserId); Assert.Equal(Now, Row.AssessedAt);
        if (Row.UserAccountId.HasValue)
        {
            var account = Store.Accounts.Single(a => a.Id == AccountId); Assert.Equal(AccountId, Row.UserAccountId); Assert.Equal("Updated contact", account.FullName); Assert.Equal("0902223333", account.Phone); Assert.Equal("updated@example.test", account.Email);
            Assert.Equal(SystemRoles.Retailer, account.Role); Assert.NotNull(account.RoleDefinitionId); Assert.False(account.IsActive); Assert.Equal(Now, account.UpdatedAt); Assert.Equal(Now.AddDays(-30), account.CreatedAt);
        }
        else
        { Assert.Equal("Updated contact", Store.Contact!.ContactName); Assert.Equal("0902223333", Store.Contact.Phone); Assert.Equal("updated@example.test", Store.Contact.Email); Assert.Equal(Now, Store.Contact.UpdatedAt); }
        var mlor = Assert.Single(Store.Mlors); Assert.Equal(2, mlor.Version); Assert.True(mlor.IsActive); Assert.Equal(.25m, mlor.MinimumLifeRatio); Assert.Equal(Now.AddDays(-10), mlor.EffectiveFrom);
        var audit = Audit("RetailerProfileUpdated"); Assert.Null(audit.Reason);
        using var before = JsonDocument.Parse(audit.OldValues!); Assert.Equal("Corner store", before.RootElement.GetProperty("Name").GetString()); Assert.Equal("contact@example.test", before.RootElement.GetProperty("Email").GetString());
        using var after = JsonDocument.Parse(audit.NewValues!); Assert.Equal(name, after.RootElement.GetProperty("Name").GetString()); Assert.Equal("updated@example.test", after.RootElement.GetProperty("Email").GetString()); Assert.Equal(2000m, after.RootElement.GetProperty("ForecastRevenue").GetDecimal());
        Assert.Single(Store.Audits); Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedAccounts); Assert.Empty(Store.RemovedContacts); Assert.Empty(Email.Sent); Tokens();
    }
    internal void ReadDetails(RetailerDetails result)
    {
        Assert.Equal(Id, result.Id); Assert.Equal(Row.Code, result.Code); Assert.Equal("Corner store", result.Name); Assert.Equal(Region, result.RegionId); Assert.Equal(Group, result.SalesGroupId); Assert.Equal("SG01", result.SalesGroupCode);
        Assert.Equal("Contact", result.ContactName); Assert.Equal("0901234567", result.Phone); Assert.Equal("contact@example.test", result.Email); Assert.Equal("10 Main Street", result.Address); Assert.Equal(Row.Status, result.Status);
        Assert.Equal(7, result.CreditTermDays); Assert.Equal(5000m, result.CreditLimit); Assert.Equal(1000m, result.ForecastRevenue); Assert.Equal(20m, result.StoreSizeSquareMeters); Assert.Equal(500m, result.PurchasingCapacity); Assert.Equal(4, result.PurchaseFrequencyPerMonth);
        Assert.Equal(Now.AddDays(-20), result.CreatedAt); Assert.Equal(Now.AddDays(-3), result.UpdatedAt); Assert.Equal(Actor, result.DeclaredByUserId); Assert.Equal(14, result.RequestedCreditTermDays); Assert.Equal("Survey", result.AssessmentNote);
        Assert.Equal("Corner store", result.GeneralInformation.Name); Assert.Equal("Contact", result.GeneralInformation.ContactName); Assert.Equal(1000m, result.GeneralInformation.ForecastRevenue); NoWrites();
    }
    internal void Created(RetailerDetails result, string status = RetailerStatuses.Draft, bool admin = false, string name = "Updated store", decimal revenue = 2000)
    {
        var row = Assert.Single(Store.AddedRetailers); Assert.Same(row, Store.Row); Assert.NotEqual(Guid.Empty, row.Id); Assert.Equal(row.Id, result.Id); Assert.Equal("KB-0100", row.Code); Assert.Equal(name, row.Name); Assert.Equal(status, row.Status);
        Assert.Equal(Region, row.RegionId); Assert.Equal(Actor, row.DeclaredByUserId); Assert.Null(row.UserAccountId); Assert.Equal(0, row.CreditTermDays); Assert.Equal(0m, row.CreditLimit); Assert.Equal(admin ? 0 : 30, row.RequestedCreditTermDays);
        Assert.Equal(revenue, row.ForecastRevenue); Assert.Equal(30m, row.StoreSizeSquareMeters); Assert.Equal(600m, row.PurchasingCapacity); Assert.Equal(6, row.PurchaseFrequencyPerMonth); Assert.Equal("New survey", row.AssessmentNote); Assert.Equal("20 New Street", row.Address); Assert.Equal(RetailerTypes.GroceryStore, row.RetailerType);
        Assert.Equal(Actor, row.AssessedByUserId); Assert.Equal(Now, row.AssessedAt); Assert.Equal(Now, row.CreatedAt); Assert.Equal(Now, row.UpdatedAt); Assert.Null(row.ReviewedAt); Assert.Null(row.ReviewReason);
        var contact = Assert.Single(Store.AddedContacts); Assert.Equal(row.Id, contact.RetailerId); Assert.Equal("Updated contact", contact.ContactName); Assert.Equal("0902223333", contact.Phone); Assert.Equal("updated@example.test", contact.Email); Assert.Equal(Now, contact.CreatedAt); Assert.Equal(Now, contact.UpdatedAt);
        var assignment = Assert.Single(Store.AddedAssignments); Assert.NotEqual(Guid.Empty, assignment.Id); Assert.Equal(row.Id, assignment.RetailerId); Assert.Equal(Group, assignment.SalesGroupId); Assert.True(assignment.IsActive); Assert.Null(assignment.ResponsibleSalesUserId); Assert.Equal(Now, assignment.AssignedAt); Assert.Null(assignment.UnassignedAt);
        Assert.Equal(name, result.Name); Assert.Equal(status, result.Status); Assert.Equal("Updated contact", result.ContactName); Assert.Equal("0902223333", result.Phone); Assert.Equal("updated@example.test", result.Email); Assert.Equal(admin ? 0 : 30, result.RequestedCreditTermDays); Assert.Equal(0, result.CreditTermDays); Assert.Equal(0m, result.CreditLimit);
        var audit = Assert.Single(Store.Audits.Where(a => a.Action == (admin ? "RetailerCreatedByAdmin" : "RetailerDeclarationSaved"))); Assert.Equal(row.Id, audit.EntityId); Assert.Equal(Actor, audit.UserAccountId); Assert.Equal("Retailer", audit.EntityName); Assert.Equal(Now, audit.CreatedAt); Assert.Null(audit.OldValues);
        using var json = JsonDocument.Parse(audit.NewValues!); Assert.Equal(name, json.RootElement.GetProperty("Name").GetString()); Assert.Equal("updated@example.test", json.RootElement.GetProperty("Email").GetString()); Assert.Equal(revenue, json.RootElement.GetProperty("ForecastRevenue").GetDecimal());
        Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedAccounts); Assert.Empty(Email.Sent); Assert.Empty(Store.RemovedContacts); Tokens();
    }
    internal void Edited(RetailerDetails result, string status = RetailerStatuses.Draft, bool replaced = false)
    {
        Assert.Equal(Id, result.Id); Assert.Equal("Updated store", result.Name); Assert.Equal(status, result.Status); Assert.Equal(status, Row.Status); Assert.Equal("KB-0001", Row.Code); Assert.Equal(7, Row.CreditTermDays); Assert.Equal(5000m, Row.CreditLimit); Assert.Equal(30, Row.RequestedCreditTermDays);
        Assert.Equal("Updated contact", result.ContactName); Assert.Equal("0902223333", result.Phone); Assert.Equal("updated@example.test", result.Email); Assert.Equal("20 New Street", result.Address); Assert.Equal(2000m, result.ForecastRevenue); Assert.Equal(30m, result.StoreSizeSquareMeters); Assert.Equal(600m, result.PurchasingCapacity);
        Assert.Equal(Actor, Row.DeclaredByUserId); Assert.Null(Row.UserAccountId); Assert.Equal(Actor, Row.AssessedByUserId); Assert.Equal(Now, Row.AssessedAt); Assert.Equal(Now.AddDays(-20), Row.CreatedAt); Assert.Equal(Now, Row.UpdatedAt); Assert.Null(Row.ReviewedAt); Assert.Null(Row.ReviewedByUserId); Assert.Null(Row.ReviewReason);
        var audit = Audit("RetailerDeclarationUpdated"); using var before = JsonDocument.Parse(audit.OldValues!); Assert.Equal("Corner store", before.RootElement.GetProperty("Name").GetString()); using var after = JsonDocument.Parse(audit.NewValues!); Assert.Equal("Updated store", after.RootElement.GetProperty("Name").GetString()); Assert.Equal("updated@example.test", after.RootElement.GetProperty("Email").GetString());
        Assert.Equal(replaced ? 2 : 1, Store.Audits.Count); Assert.Equal(1, Store.Saves); Assert.Empty(Store.AddedRetailers); Assert.Empty(Store.AddedContacts); Assert.Empty(Store.AddedAssignments); Assert.Empty(Store.AddedAccounts); Assert.Empty(Email.Sent); Tokens();
    }
    public void Dispose() => cancellation.Dispose();
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
}

internal sealed class RetailerCaseStore : IRetailerStore
{
    internal Retailer? Row { get; set; }
    internal RetailerDeclarationContact? Contact { get; set; }
    internal RetailerSalesAssignment? Assignment { get; set; }
    internal Product? Product { get; set; }
    internal List<UserAccount> Accounts { get; } = [];
    internal List<ProductCategory> Categories { get; } = [];
    internal List<RetailerProductMlor> Mlors { get; } = [];
    internal List<SystemConfiguration> Configurations { get; } = [];
    internal List<AuditLog> Audits { get; } = [];
    internal List<UserAccount> AddedAccounts { get; } = [];
    internal List<RetailerDeclarationContact> RemovedContacts { get; } = [];
    internal List<RetailerView> OtherViews { get; } = [];
    internal MapLocation? Location { get; set; }
    internal List<MapLocation> AddedLocations { get; } = [];
    internal List<Retailer> AddedRetailers { get; } = [];
    internal List<RetailerDeclarationContact> AddedContacts { get; } = [];
    internal List<RetailerSalesAssignment> AddedAssignments { get; } = [];
    internal List<RetailerProductMlor> AddedMlors { get; } = [];
    internal bool ActiveGroup { get; set; } = true;
    internal List<(string Method, object? Argument, CancellationToken Token)> Calls { get; } = [];
    internal bool Visible { get; set; } = true;
    internal bool ActiveSales { get; set; } = true;
    internal bool Territory { get; set; } = true;
    internal string? FailingMethod { get; set; }
    internal object? FailingArgument { get; set; }
    internal Exception? Failure { get; set; }
    internal int Saves { get; private set; }
    private void Call(string method, object? value, CancellationToken ct)
    { Calls.Add((method, value, ct)); if (method == FailingMethod && (FailingArgument is null || Equals(FailingArgument, value))) throw Failure ?? new IOException("retailer store failed"); }
    private RetailerView? View(Guid id)
    {
        if (Row?.Id != id || Assignment?.IsActive != true) return null;
        var account = Accounts.SingleOrDefault(a => a.Id == Row.UserAccountId);
        return new(Row, account?.FullName ?? Contact?.ContactName ?? "", account?.Phone ?? Contact?.Phone ?? "", account?.Email ?? Contact?.Email ?? "",
            RetailerFixture.Group, "SG01", Location, "Sales person", Assignment.ResponsibleSalesUserId.HasValue ? "Sales person" : null);
    }
    public Task<Retailer?> FindForUpdateAsync(Guid id, CancellationToken ct) { Call(nameof(FindForUpdateAsync), id, ct); return Task.FromResult(Row?.Id == id ? Row : null); }
    public Task<RetailerView?> FindViewAsync(Guid id, CancellationToken ct) { Call(nameof(FindViewAsync), id, ct); return Task.FromResult(View(id)); }
    private RetailerView[] VisibleRows(Guid actor, string role, string? status)
    {
        IEnumerable<RetailerView> rows = OtherViews;
        if (Row is not null && View(Row.Id) is { } own) rows = rows.Append(own);
        return rows.Where(v => Visible && (status is null || v.Retailer.Status == status) &&
            (role != SystemRoles.Sales && role != SystemRoles.SalesManager || role == SystemRoles.Sales && v.Retailer.DeclaredByUserId == actor || Territory && actor == RetailerFixture.Actor))
            .OrderBy(v => v.Retailer.Code, StringComparer.Ordinal).ToArray();
    }
    public Task<IReadOnlyCollection<RetailerView>> ListAsync(Guid actor, string role, string? status, CancellationToken ct)
    { Call(nameof(ListAsync), (actor, role, status), ct); return Task.FromResult<IReadOnlyCollection<RetailerView>>(VisibleRows(actor, role, status)); }
    public Task<IReadOnlyCollection<RetailerView>> ListSelectedAsync(Guid actor, string role, Guid[] ids, CancellationToken ct)
    { Call(nameof(ListSelectedAsync), (actor, role, ids), ct); return Task.FromResult<IReadOnlyCollection<RetailerView>>(VisibleRows(actor, role, null).Where(v => ids.Contains(v.Retailer.Id)).ToArray()); }
    public Task<IReadOnlyCollection<RetailerMlorView>> ListMlorDeclarationsAsync(IReadOnlyCollection<Guid> ids, bool inactive, bool tracking, CancellationToken ct)
    {
        Call(nameof(ListMlorDeclarationsAsync), (ids.ToArray(), inactive, tracking), ct);
        return Task.FromResult<IReadOnlyCollection<RetailerMlorView>>(Mlors.Where(m => ids.Contains(m.RetailerId) && (inactive || m.IsActive)).OrderBy(m => m.RetailerId).ThenByDescending(m => m.EffectiveFrom)
            .Select(m => { var category = Categories.SingleOrDefault(c => c.Id == m.ProductCategoryId); var product = Product?.Id == m.ProductId ? Product : null; return new RetailerMlorView(m, category?.Code, category?.Name, product?.Sku, product?.Name); }).ToArray());
    }
    public Task<IReadOnlyCollection<RetailerSalesHistoryItem>> ListSalesHistoryAsync(Guid id, CancellationToken ct)
    { Call(nameof(ListSalesHistoryAsync), id, ct); return Task.FromResult<IReadOnlyCollection<RetailerSalesHistoryItem>>(Row?.Id == id ? [new(RetailerFixture.Actor, "Sales person", Assignment?.ResponsibleSalesUserId == RetailerFixture.Actor)] : []); }
    public Task<SystemConfiguration?> FindCurrentConfigurationAsync(string key, CancellationToken ct)
    { Call(nameof(FindCurrentConfigurationAsync), key, ct); return Task.FromResult(Configurations.SingleOrDefault(c => c.ConfigKey == key && c.IsActive)); }
    public Task<bool> IsActiveSalesUserAsync(Guid id, CancellationToken ct)
    { Call(nameof(IsActiveSalesUserAsync), id, ct); return Task.FromResult(id == RetailerFixture.Actor && ActiveSales); }
    public Task<RetailerTerritoryAccess?> FindTerritoryAccessAsync(Guid user, Guid id, CancellationToken ct)
    { Call(nameof(FindTerritoryAccessAsync), (user, id), ct); return Task.FromResult<RetailerTerritoryAccess?>(user == RetailerFixture.Actor && Row?.Id == id && Territory ? new(RetailerFixture.Group, "SG01") : null); }
    public Task<Product?> FindProductAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindProductAsync), id, ct); return Task.FromResult(Product?.Id == id ? Product : null); }
    public Task<IReadOnlyCollection<ProductCategory>> ListCategoriesAsync(CancellationToken ct)
    { Call(nameof(ListCategoriesAsync), null, ct); return Task.FromResult<IReadOnlyCollection<ProductCategory>>(Categories.ToArray()); }
    public void AddAuditLog(AuditLog audit) => Audits.Add(audit);
    public Task<RetailerDeclarationContact?> FindDeclarationContactForUpdateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindDeclarationContactForUpdateAsync), id, ct); return Task.FromResult(Contact?.RetailerId == id ? Contact : null); }
    public Task<IReadOnlyList<UserAccount>> FindUnassignedRetailerAccountsAsync(string email, string phone, CancellationToken ct)
    { Call(nameof(FindUnassignedRetailerAccountsAsync), (email, phone), ct); return Task.FromResult<IReadOnlyList<UserAccount>>(Accounts.Where(a => a.Role == SystemRoles.Retailer && !a.IsActive && a.Id != Row?.UserAccountId && (a.Email.Equals(email, StringComparison.OrdinalIgnoreCase) || a.Phone == phone)).ToArray()); }
    public Task<RetailerSalesAssignment?> FindActiveAssignmentForUpdateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindActiveAssignmentForUpdateAsync), id, ct); return Task.FromResult(Assignment?.RetailerId == id && Assignment.IsActive ? Assignment : null); }
    public Task<bool> CanDeclareForGroupAsync(Guid user, Guid region, Guid group, CancellationToken ct)
    { Call(nameof(CanDeclareForGroupAsync), (user, region, group), ct); return Task.FromResult(user == RetailerFixture.Actor && region == RetailerFixture.Region && group == RetailerFixture.Group && ActiveSales && Territory && ActiveGroup); }
    public Task<string> NextBusinessCodeAsync(CancellationToken ct) { Call(nameof(NextBusinessCodeAsync), null, ct); return Task.FromResult("10005000"); }
    public void AddContactAccount(UserAccount account) { Accounts.Add(account); AddedAccounts.Add(account); }
    public void RemoveDeclarationContact(RetailerDeclarationContact contact) { RemovedContacts.Add(contact); Contact = null; }
    public Task<UserAccount?> FindContactAccountForUpdateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindContactAccountForUpdateAsync), id, ct); return Task.FromResult(Accounts.SingleOrDefault(a => a.Id == id)); }
    public Task<Retailer?> FindDuplicateAsync(string name, string? phone, string? email, string? address, Guid? excludedRetailerId, CancellationToken ct)
    {
        Call(nameof(FindDuplicateAsync), (name, phone, email, address, excludedRetailerId), ct);
        IEnumerable<RetailerView> rows = OtherViews;
        if (Row is not null && View(Row.Id) is { } own) rows = rows.Append(own);
        return Task.FromResult(rows.FirstOrDefault(v => v.Retailer.Id != excludedRetailerId &&
            (phone is not null && v.Phone == phone || email is not null && v.Email.ToLowerInvariant() == email ||
            address is not null && v.Retailer.Name.ToLowerInvariant() == name && v.Retailer.Address?.ToLowerInvariant() == address))?.Retailer);
    }
    public Task<bool> ContactAccountExistsAsync(string phone, string email, Guid? excludedRetailerId, CancellationToken ct)
    {
        Call(nameof(ContactAccountExistsAsync), (phone, email, excludedRetailerId), ct);
        return Task.FromResult(Accounts.Any(a => !(Row is not null && excludedRetailerId.HasValue && Row.Id == excludedRetailerId && (Row.UserAccountId == a.Id || Contact is not null && (Contact.Email.Equals(a.Email, StringComparison.OrdinalIgnoreCase) || Contact.Phone == a.Phone))) &&
            (a.Phone == phone || a.Email.Equals(email, StringComparison.OrdinalIgnoreCase))) ||
            Contact is not null && Contact.RetailerId != excludedRetailerId && (Contact.Phone == phone || Contact.Email.Equals(email, StringComparison.OrdinalIgnoreCase)));
    }
    public Task<MapLocation?> FindLocationForUpdateAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindLocationForUpdateAsync), id, ct); return Task.FromResult(Location?.RetailerId == id ? Location : null); }
    public void AddLocation(MapLocation location) { Location = location; AddedLocations.Add(location); }
    public Task<bool> IsActiveSalesGroupInRegionAsync(Guid region, Guid group, CancellationToken ct)
    { Call(nameof(IsActiveSalesGroupInRegionAsync), (region, group), ct); return Task.FromResult(ActiveGroup && region == RetailerFixture.Region && group == RetailerFixture.Group); }
    public Task<ProductCategory?> FindCategoryAsync(Guid id, CancellationToken ct)
    { Call(nameof(FindCategoryAsync), id, ct); return Task.FromResult(Categories.SingleOrDefault(c => c.Id == id)); }
    public Task<string> NextDeclarationCodeAsync(CancellationToken ct) { Call(nameof(NextDeclarationCodeAsync), null, ct); return Task.FromResult("KB-0100"); }
    public void Add(Retailer row) { Row = row; AddedRetailers.Add(row); }
    public void AddDeclarationContact(RetailerDeclarationContact contact) { Contact = contact; AddedContacts.Add(contact); }
    public void AddAssignment(RetailerSalesAssignment assignment) { Assignment = assignment; AddedAssignments.Add(assignment); }
    public void AddMlor(RetailerProductMlor row) { Mlors.Add(row); AddedMlors.Add(row); }
    public Task SaveChangesAsync(CancellationToken ct) { Saves++; Call(nameof(SaveChangesAsync), null, ct); return Task.CompletedTask; }
}

internal sealed class RetailerCaseEmail : ITransactionalEmailSender
{
    internal List<(RetailerAccountCreatedEmail Email, CancellationToken Token)> Sent { get; } = [];
    internal Exception? Failure { get; set; }
    public Task SendRetailerAccountCreatedAsync(RetailerAccountCreatedEmail email, CancellationToken cancellationToken)
    { if (Failure is not null) throw Failure; Sent.Add((email, cancellationToken)); return Task.CompletedTask; }
    public Task SendRetailerActivationOtpAsync(string recipientEmail, string recipientName, string otp, CancellationToken cancellationToken) => throw new InvalidOperationException("Retailer commands do not issue OTP.");
    public Task SendPasswordResetAsync(string recipientEmail, string recipientName, string resetLink, int lifetimeMinutes, CancellationToken cancellationToken) => throw new InvalidOperationException("Retailer commands do not reset passwords.");
}

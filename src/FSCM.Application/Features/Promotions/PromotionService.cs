using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using FSCM.Application.Common;
using FSCM.Application.Features.Retailers;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.Promotions;

public sealed class PromotionService(IPromotionStore store, TimeProvider timeProvider)
{
    public async Task<IReadOnlyCollection<PromotionResult>> ListAsync(
        bool includeInactive, CancellationToken cancellationToken) =>
        (await store.ListPromotionsAsync(includeInactive, cancellationToken)).Select(ToResult).ToArray();

    public async Task<PromotionResult> GetAsync(Guid id, CancellationToken cancellationToken) =>
        ToResult(await store.FindPromotionViewAsync(id, cancellationToken)
            ?? throw PromotionOperationException.NotFound("Promotion was not found."));

    public async Task<PromotionResult> CreateAsync(
        CreatePromotionData data, Guid actorUserId, CancellationToken cancellationToken)
    {
        var normalized = await ValidateCampaignAsync(data.Name, data.MinimumQuantity,
            data.DiscountPercent, data.StartAt, data.EndAt, data.ProductIds,
            data.CategoryIds, data.RetailerIds, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var startAt = ValidateNewPeriod(data.StartAt, data.EndAt, now);
        var endAt = data.EndAt.ToUniversalTime();
        var promotion = new Promotion
        {
            Id = Guid.NewGuid(),
            Code = await store.NextPromotionCodeAsync(cancellationToken),
            Name = normalized.Name,
            PromotionType = PromotionTypes.Campaign,
            MinimumQuantity = data.MinimumQuantity,
            DiscountPercent = data.DiscountPercent,
            StartAt = startAt,
            EndAt = endAt,
            IsActive = false,
            IsDraft = true,
            CreatedByUserId = actorUserId,
            CreatedAt = now,
            UpdatedAt = now
        };
        store.AddPromotion(promotion);
        AddScopeLinks(promotion.Id, normalized.ProductIds, normalized.CategoryIds, normalized.RetailerIds);
        AddAudit(promotion.Id, actorUserId, PromotionAuditActions.Created, null,
            new { promotion.Code, promotion.Name, promotion.DiscountPercent, promotion.StartAt, promotion.EndAt }, now);
        await store.SaveChangesAsync(cancellationToken);
        return await GetAsync(promotion.Id, cancellationToken);
    }

    public async Task<IReadOnlyCollection<PromotionResult>> CreateCampaignGroupAsync(
        CreateCampaignGroupData data, Guid actorUserId, CancellationToken cancellationToken)
    {
        if (data.RequestId == Guid.Empty)
            throw PromotionOperationException.Validation("A campaign request identifier is required.");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data))));
        var previous = await store.FindCampaignSubmissionAsync(data.RequestId, cancellationToken);
        if (previous is not null) return Replay(previous);
        var now = timeProvider.GetUtcNow();
        var startAt = ValidateNewPeriod(data.StartAt, data.EndAt, now);
        var campaign = await ValidateCampaignRulesAsync(data.CampaignMode, data.Name, data.MinimumQuantity, data.DiscountPercent,
            startAt, data.EndAt, data.ProductIds, data.CategoryIds, data.RetailerIds, data.ProductRules, cancellationToken);
        var scope = campaign.Scope;
        var promotion = new Promotion { Id = Guid.NewGuid(), Code = await store.NextPromotionCodeAsync(cancellationToken),
            Name = scope.Name, PromotionType = PromotionTypes.Campaign, MinimumQuantity = campaign.MinimumQuantity,
            DiscountPercent = campaign.DiscountPercent, StartAt = startAt, EndAt = data.EndAt.ToUniversalTime(),
            IsActive = data.ActivateOnSave, IsDraft = !data.ActivateOnSave, CampaignMode = data.CampaignMode, CreatedByUserId = actorUserId, CreatedAt = now, UpdatedAt = now };
        store.AddPromotion(promotion);
        AddScopeLinks(promotion.Id, scope.ProductIds, scope.CategoryIds, scope.RetailerIds, data.ProductRules);
        AddAudit(promotion.Id, actorUserId, PromotionAuditActions.Created, null,
            new { promotion.Code, promotion.Name, promotion.MinimumQuantity, promotion.DiscountPercent,
                promotion.StartAt, promotion.EndAt, promotion.IsActive, data.CampaignMode, data.ProductRules }, now);
        if (data.ActivateOnSave)
            AddAudit(promotion.Id, actorUserId, PromotionAuditActions.Activated, new { IsActive = false }, new { IsActive = true, promotion.StartAt }, now);
        PromotionResult[] results = [ToResult(new PromotionView(promotion, scope.ProductIds, scope.CategoryIds, scope.RetailerIds, data.ProductRules))];
        store.AddCampaignSubmission(data.RequestId, new(actorUserId, hash, results), now);
        try { await store.SaveChangesAsync(cancellationToken); }
        catch (PromotionOperationException exception) when (exception.Code == "conflict")
        {
            // A simultaneous retry may have won the unique request-key insert.
            var committed = await store.FindCampaignSubmissionAsync(data.RequestId, cancellationToken);
            if (committed is null) throw;
            return Replay(committed);
        }
        return results;

        IReadOnlyCollection<PromotionResult> Replay(CampaignSubmission submission)
        {
            if (submission.ActorUserId != actorUserId || submission.RequestHash != hash)
                throw PromotionOperationException.Conflict("This request identifier was already used for a different campaign submission.");
            return submission.Promotions;
        }
    }

    private async Task<((string Name, Guid[] ProductIds, Guid[] CategoryIds, Guid[] RetailerIds) Scope,
        decimal MinimumQuantity, decimal DiscountPercent)> ValidateCampaignRulesAsync(
        string mode, string name, decimal sharedMinimum, decimal sharedDiscount, DateTimeOffset startAt, DateTimeOffset endAt,
        IReadOnlyCollection<Guid> productIds, IReadOnlyCollection<Guid> categoryIds, IReadOnlyCollection<Guid> retailerIds,
        IReadOnlyCollection<CampaignProductRuleData> rules, CancellationToken cancellationToken)
    {
        var perSku = mode == "PerSku";
        if (perSku)
        {
            if (rules.Count == 0 || categoryIds.Count != 0 ||
                rules.Select(rule => rule.ProductId).Distinct().Count() != rules.Count ||
                !productIds.ToHashSet().SetEquals(rules.Select(rule => rule.ProductId)))
                throw PromotionOperationException.Validation("Per-SKU campaigns need distinct product rules matching the selected products and no category scope.");

            foreach (var rule in rules)
            {
                ValidateMinimumQuantity(rule.MinimumQuantity);
                ValidateDiscount(rule.DiscountPercent, 100m, "Campaign");
            }
        }
        else if (mode != "ProductGroup" || rules.Count != 0)
            throw PromotionOperationException.Validation("Campaign mode or product rules are invalid.");

        var minimumQuantity = perSku ? rules.Min(rule => rule.MinimumQuantity) : sharedMinimum;
        var discountPercent = perSku ? rules.Max(rule => rule.DiscountPercent) : sharedDiscount;
        var scope = await ValidateCampaignAsync(name, minimumQuantity, discountPercent,
            startAt, endAt, productIds, categoryIds, retailerIds, cancellationToken);
        if ((await store.FindProductsAsync(scope.ProductIds, cancellationToken)).Any(product => product.Status != ProductStatuses.Published) ||
            (await store.FindCategoriesAsync(scope.CategoryIds, cancellationToken)).Any(category => !category.IsActive) ||
            (await store.FindRetailersAsync(scope.RetailerIds, cancellationToken)).Any(retailer => retailer.Status != RetailerStatuses.Active))
            throw PromotionOperationException.Validation("Campaign scopes must reference published products, active categories and active retailers.");

        return (scope, minimumQuantity, discountPercent);
    }

    public async Task<PromotionResult> UpdateDraftAsync(
        Guid id, UpdateCampaignDraftData data, Guid actorUserId, CancellationToken cancellationToken)
    {
        var promotion = await store.FindPromotionAsync(id, cancellationToken)
            ?? throw PromotionOperationException.NotFound("Promotion was not found.");
        if (promotion.PromotionType != PromotionTypes.Campaign || !promotion.IsDraft || promotion.IsActive)
            throw PromotionOperationException.Conflict("Only draft campaigns can be edited here.");
        if (promotion.UpdatedAt != data.ExpectedUpdatedAt)
            throw PromotionOperationException.Conflict("This draft changed. Reload it before saving.");

        var now = timeProvider.GetUtcNow();
        var start = data.ActivateOnSave ? EffectiveDates.StartFromNow(data.StartAt, now) : data.StartAt.ToUniversalTime();
        var campaign = await ValidateCampaignRulesAsync(data.CampaignMode, data.Name, data.MinimumQuantity, data.DiscountPercent,
            start, data.EndAt, data.ProductIds, data.CategoryIds, data.RetailerIds, data.ProductRules, cancellationToken);
        var scope = campaign.Scope;
        var before = await GetAsync(id, cancellationToken);
        var previousProducts = await store.ListPromotionProductsAsync(id, cancellationToken);
        var newRules = data.ProductRules.ToDictionary(rule => rule.ProductId);
        foreach (var link in previousProducts.Where(link => scope.ProductIds.Contains(link.ProductId)))
        {
            var rule = newRules.GetValueOrDefault(link.ProductId);
            link.MinimumQuantity = rule?.MinimumQuantity;
            link.DiscountPercent = rule?.DiscountPercent;
        }

        store.RemovePromotionProducts(previousProducts.Where(link => !scope.ProductIds.Contains(link.ProductId)));
        var previousCategories = await store.ListPromotionCategoriesAsync(id, cancellationToken);
        var previousRetailers = await store.ListPromotionRetailersAsync(id, cancellationToken);
        store.RemovePromotionCategories(previousCategories.Where(link => !scope.CategoryIds.Contains(link.ProductCategoryId)));
        store.RemovePromotionRetailers(previousRetailers.Where(link => !scope.RetailerIds.Contains(link.RetailerId)));
        AddScopeLinks(id, scope.ProductIds.Except(previousProducts.Select(link => link.ProductId)),
            scope.CategoryIds.Except(previousCategories.Select(link => link.ProductCategoryId)),
            scope.RetailerIds.Except(previousRetailers.Select(link => link.RetailerId)), data.ProductRules);

        promotion.Name = scope.Name;
        promotion.MinimumQuantity = campaign.MinimumQuantity;
        promotion.DiscountPercent = campaign.DiscountPercent;
        promotion.StartAt = start;
        promotion.EndAt = data.EndAt.ToUniversalTime();
        promotion.CampaignMode = data.CampaignMode;
        promotion.IsDraft = !data.ActivateOnSave;
        promotion.IsActive = data.ActivateOnSave;
        promotion.UpdatedAt = now;
        var updated = ToResult(new PromotionView(promotion, scope.ProductIds, scope.CategoryIds, scope.RetailerIds, data.ProductRules));
        AddAudit(id, actorUserId, PromotionAuditActions.Updated, before, updated, now);
        if (data.ActivateOnSave)
            AddAudit(id, actorUserId, PromotionAuditActions.Activated, new { before.IsDraft, before.IsActive },
                new { promotion.IsDraft, promotion.IsActive }, now);
        await store.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<PromotionResult> UpdateAsync(
        Guid id, UpdatePromotionData data, Guid actorUserId, CancellationToken cancellationToken)
    {
        var promotion = await store.FindPromotionAsync(id, cancellationToken)
            ?? throw PromotionOperationException.NotFound("Promotion was not found.");
        if (promotion.PromotionType != PromotionTypes.Campaign)
            throw PromotionOperationException.Validation("Batch discounts must be managed through the batch discount API.");
        if (promotion.IsActive)
            throw PromotionOperationException.Conflict("Deactivate a campaign before editing it.");
        var now = timeProvider.GetUtcNow();
        var startAt = ValidateNewPeriod(data.StartAt, data.EndAt, now);
        var normalized = await ValidateCampaignAsync(data.Name, data.MinimumQuantity,
            data.DiscountPercent, data.StartAt, data.EndAt, data.ProductIds,
            data.CategoryIds, data.RetailerIds, cancellationToken);
        var oldProducts = await store.ListPromotionProductsAsync(id, cancellationToken);
        if (oldProducts.Any(link => link.MinimumQuantity.HasValue))
            throw PromotionOperationException.Validation("Per-SKU campaigns require SKU-specific rules and cannot be edited with shared campaign settings.");
        var oldCategories = await store.ListPromotionCategoriesAsync(id, cancellationToken);
        var oldRetailers = await store.ListPromotionRetailersAsync(id, cancellationToken);
        var oldValues = new
        {
            promotion.Name,
            promotion.MinimumQuantity,
            promotion.DiscountPercent,
            promotion.StartAt,
            promotion.EndAt,
            ProductIds = oldProducts.Select(item => item.ProductId),
            CategoryIds = oldCategories.Select(item => item.ProductCategoryId),
            RetailerIds = oldRetailers.Select(item => item.RetailerId)
        };
        promotion.Name = normalized.Name;
        promotion.MinimumQuantity = data.MinimumQuantity;
        promotion.DiscountPercent = data.DiscountPercent;
        promotion.StartAt = startAt;
        promotion.EndAt = data.EndAt.ToUniversalTime();
        promotion.UpdatedAt = timeProvider.GetUtcNow();

        store.RemovePromotionProducts(oldProducts);
        store.RemovePromotionCategories(oldCategories);
        store.RemovePromotionRetailers(oldRetailers);
        AddScopeLinks(id, normalized.ProductIds, normalized.CategoryIds, normalized.RetailerIds);
        AddAudit(id, actorUserId, PromotionAuditActions.Updated, oldValues,
            new
            {
                promotion.Name,
                promotion.MinimumQuantity,
                promotion.DiscountPercent,
                promotion.StartAt,
                promotion.EndAt,
                ProductIds = normalized.ProductIds,
                CategoryIds = normalized.CategoryIds,
                RetailerIds = normalized.RetailerIds
            }, promotion.UpdatedAt);
        await store.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public Task<PromotionResult> ActivateAsync(Guid id, Guid actorUserId, CancellationToken cancellationToken) =>
        SetCampaignActiveAsync(id, true, actorUserId, cancellationToken);

    public Task<PromotionResult> DeactivateAsync(Guid id, Guid actorUserId, CancellationToken cancellationToken) =>
        SetCampaignActiveAsync(id, false, actorUserId, cancellationToken);

    public async Task<IReadOnlyCollection<BatchDiscountSuggestionResult>> ListBatchSuggestionsAsync(
        Guid? warehouseId, Guid? productId, CancellationToken cancellationToken)
    {
        var today = EffectiveDates.VietnamDate(timeProvider.GetUtcNow());
        return (await store.ListBatchDiscountCandidatesAsync(warehouseId, productId, cancellationToken))
            .Where(item => item.AvailableQuantity > 0 && item.Batch.ExpirationDate >= today)
            .Select(item =>
            {
                var remainingDays = item.Batch.ExpirationDate.DayNumber - today.DayNumber;
                var shelfLifeDays = item.Product.ShelfLifeHours / 24m;
                var remainingPercent = shelfLifeDays <= 0 ? 0m :
                    Math.Round(Math.Clamp(remainingDays / shelfLifeDays * 100m, 0m, 100m), 2);
                var suggestion = remainingPercent switch
                {
                    <= 30m => 15m,
                    <= 40m => 10m,
                    <= 60m => 5m,
                    _ => 0m
                };
                return new BatchDiscountSuggestionResult(item.Batch.Id, item.Batch.BatchCode,
                    item.Warehouse.Id, item.Warehouse.Code, item.Product.Id, item.Product.Sku,
                    item.Product.Name, item.Batch.ExpirationDate, item.AvailableQuantity,
                    remainingDays, remainingPercent, suggestion, item.CurrentDiscountPercent);
            })
            .OrderBy(item => item.ExpirationDate)
            .ThenBy(item => item.BatchCode, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<IReadOnlyCollection<BatchDiscountResult>> ListBatchDiscountsAsync(
        Guid? warehouseId, Guid? productId, bool includeInactive, CancellationToken cancellationToken) =>
        (await store.ListBatchDiscountsAsync(warehouseId, productId, includeInactive, cancellationToken))
        .Select(ToResult).ToArray();

    public async Task<BatchDiscountResult> GetBatchDiscountAsync(Guid id, CancellationToken cancellationToken) =>
        ToResult(await store.FindBatchDiscountAsync(id, cancellationToken)
            ?? throw PromotionOperationException.NotFound("Batch discount was not found."));

    public async Task<BatchDiscountResult> ApplyBatchDiscountAsync(
        Guid batchId, ApplyBatchDiscountData data, Guid actorUserId, CancellationToken cancellationToken)
    {
        ValidateDiscount(data.DiscountPercent, 50m, "Batch discount");
        ValidatePeriod(data.StartAt, data.EndAt);
        var batch = await store.FindBatchAsync(batchId, cancellationToken)
            ?? throw PromotionOperationException.NotFound("Batch was not found.");
        var now = timeProvider.GetUtcNow();
        var today = EffectiveDates.VietnamDate(now);
        if (batch.ExpirationDate < today)
            throw PromotionOperationException.Conflict("Expired batches cannot receive a discount.");
        var startAt = ValidateNewPeriod(data.StartAt, data.EndAt, now);
        var endAt = data.EndAt.ToUniversalTime();
        if (await store.HasOverlappingBatchDiscountAsync(batchId, startAt, endAt, null, cancellationToken))
            throw PromotionOperationException.Conflict("The batch already has a discount in the requested validity period.");

        var promotion = new Promotion
        {
            Id = Guid.NewGuid(),
            Code = await store.NextPromotionCodeAsync(cancellationToken),
            Name = $"Chiết khấu lô {batch.BatchCode}",
            PromotionType = PromotionTypes.BatchDiscount,
            MinimumQuantity = 1m,
            DiscountPercent = data.DiscountPercent,
            StartAt = startAt,
            EndAt = endAt,
            IsActive = true,
            CreatedByUserId = actorUserId,
            CreatedAt = now,
            UpdatedAt = now
        };
        var assignment = new BatchPromotion
        {
            Id = Guid.NewGuid(),
            BatchId = batchId,
            PromotionId = promotion.Id,
            AssignedByUserId = actorUserId,
            IsActive = true,
            AssignedAt = now
        };
        store.AddPromotion(promotion);
        store.AddBatchPromotion(assignment);
        AddAudit(assignment.Id, actorUserId, PromotionAuditActions.BatchDiscountApplied, null,
            new
            {
                BatchId = batchId,
                promotion.Code,
                promotion.DiscountPercent,
                promotion.StartAt,
                promotion.EndAt
            }, now, "BatchPromotion");
        await store.SaveChangesAsync(cancellationToken);
        return await GetBatchDiscountAsync(assignment.Id, cancellationToken);
    }

    public async Task<BatchDiscountResult> RemoveBatchDiscountAsync(
        Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var view = await store.FindBatchDiscountAsync(id, cancellationToken)
            ?? throw PromotionOperationException.NotFound("Batch discount was not found.");
        if (!view.Assignment.IsActive)
            return ToResult(view);
        var now = timeProvider.GetUtcNow();
        view.Assignment.IsActive = false;
        view.Assignment.RemovedAt = now;
        view.Promotion.IsActive = false;
        view.Promotion.UpdatedAt = now;
        AddAudit(view.Assignment.Id, actorUserId, PromotionAuditActions.BatchDiscountRemoved,
            new { IsActive = true }, new { IsActive = false, RemovedAt = now }, now,
            "BatchPromotion");
        await store.SaveChangesAsync(cancellationToken);
        return await GetBatchDiscountAsync(id, cancellationToken);
    }

    public async Task<PriceSnapshotResult> CalculatePriceAsync(
        Guid productId, decimal quantity, Guid? batchId, Guid? retailerId,
        DateTimeOffset? at, CancellationToken cancellationToken)
    {
        if (quantity <= 0 || quantity != decimal.Truncate(quantity))
            throw PromotionOperationException.Validation("Quantity must be a positive whole number of cartons.");
        var pricedAt = (at ?? timeProvider.GetUtcNow()).ToUniversalTime();
        var productView = await store.FindPriceProductAsync(productId, pricedAt, cancellationToken)
            ?? throw PromotionOperationException.NotFound("Published product or effective price was not found.");
        Batch? batch = null;
        if (batchId.HasValue)
        {
            batch = await store.FindPriceBatchAsync(batchId.Value, cancellationToken)
                ?? throw PromotionOperationException.NotFound("Batch was not found.");
            if (batch.ProductId != productId)
                throw PromotionOperationException.Validation("Batch does not belong to the requested product.");
            if (batch.ExpirationDate < EffectiveDates.VietnamDate(pricedAt))
                throw PromotionOperationException.Conflict("Expired batches cannot be priced for sale.");
        }

        var eligible = new List<AppliedPromotionSnapshot>();
        var campaigns = await store.ListEligibleCampaignsAsync(productId,
            productView.Product.ProductCategoryId, retailerId, quantity, pricedAt, cancellationToken);
        eligible.AddRange(campaigns.Select(item => ToSnapshot(item.Promotion, item.RuleFor(productId)))
            .Where(item => item.MinimumQuantity <= quantity));
        if (batch is not null)
        {
            var discounts = await store.ListEligibleBatchDiscountsAsync(batch.Id, quantity, pricedAt, cancellationToken);
            eligible.AddRange(discounts.Select(item => ToSnapshot(item.Promotion)));
        }

        // Approved stacking rule: promotions never compound. The highest discount wins;
        // an equal batch-specific discount wins over a campaign, then code is the stable tie-breaker.
        var ordered = eligible.OrderByDescending(item => item.DiscountPercent)
            .ThenByDescending(item => item.PromotionType == PromotionTypes.BatchDiscount)
            .ThenBy(item => item.Code, StringComparer.Ordinal).ToArray();
        var applied = ordered.FirstOrDefault();
        var unitPrice = productView.Price.UnitPrice;
        var gross = Math.Round(unitPrice * quantity, 0, MidpointRounding.AwayFromZero);
        var discountPercent = applied?.DiscountPercent ?? 0m;
        var discountAmount = Math.Round(gross * discountPercent / 100m, 0, MidpointRounding.AwayFromZero);
        var net = gross - discountAmount;
        return new PriceSnapshotResult(productId, productView.Product.Sku, productView.Product.Name,
            batch?.Id, batch?.BatchCode, retailerId, quantity, unitPrice, gross,
            discountPercent, discountAmount, Math.Round(net / quantity, 2), net,
            applied, ordered, pricedAt, batch is null, productView.Price.Id,
            productView.Price.EffectiveFrom, productView.Price.EffectiveTo);
    }

    public Task<PriceSnapshotResult> CalculateIndicativePriceAsync(
        Guid productId, decimal quantity, Guid? retailerId,
        DateTimeOffset? at, CancellationToken cancellationToken) =>
        CalculatePriceAsync(productId, quantity, null, retailerId, at, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, PriceSnapshotResult>> CalculateIndicativePricesAsync(
        IReadOnlyCollection<PromotionPriceLineInput> lines, Guid retailerId,
        DateTimeOffset at, CancellationToken cancellationToken)
    {
        var pricedAt = at.ToUniversalTime();
        var products = new Dictionary<Guid, PriceProductView>();
        var candidates = new Dictionary<Guid, IReadOnlyCollection<PromotionView>>();
        foreach (var line in lines)
        {
            if (line.Quantity <= 0 || line.Quantity != decimal.Truncate(line.Quantity))
                throw PromotionOperationException.Validation("Quantity must be a positive whole number of cartons.");
            var product = await store.FindPriceProductAsync(line.ProductId, pricedAt, cancellationToken)
                ?? throw PromotionOperationException.NotFound("Published product or effective price was not found.");
            products[line.ProductId] = product;
            candidates[line.ProductId] = await store.ListEligibleCampaignsAsync(
                line.ProductId, product.Product.ProductCategoryId, retailerId,
                decimal.MaxValue, pricedAt, cancellationToken);
        }

        var totals = new Dictionary<Guid, decimal>();
        // Quantity is calculated from matching lines in this order only; it never crosses orders.
        foreach (var promotion in candidates.Values.SelectMany(x => x).GroupBy(x => x.Promotion.Id))
        {
            totals[promotion.Key] = lines.Where(line => candidates.TryGetValue(line.ProductId, out var eligible) &&
                    eligible.Any(item => item.Promotion.Id == promotion.Key)).Sum(line => line.Quantity);
        }

        var quantitiesBySku = lines.GroupBy(line => line.ProductId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));
        var result = new Dictionary<Guid, PriceSnapshotResult>();
        foreach (var line in lines)
        {
            var product = products[line.ProductId];
            var eligible = candidates[line.ProductId]
                .Where(item => item.RuleFor(line.ProductId) is { } rule
                    ? quantitiesBySku[line.ProductId] >= rule.MinimumQuantity
                    : totals[item.Promotion.Id] >= item.Promotion.MinimumQuantity)
                .Select(item => ToSnapshot(item.Promotion, item.RuleFor(line.ProductId))).ToArray();
            var applied = eligible.OrderByDescending(item => item.DiscountPercent)
                .ThenBy(item => item.Code, StringComparer.Ordinal).FirstOrDefault();
            var gross = Math.Round(product.Price.UnitPrice * line.Quantity, 0, MidpointRounding.AwayFromZero);
            var discount = Math.Round(gross * (applied?.DiscountPercent ?? 0m) / 100m, 0,
                MidpointRounding.AwayFromZero);
            var net = gross - discount;
            result[line.ProductId] = new PriceSnapshotResult(line.ProductId, product.Product.Sku,
                product.Product.Name, null, null, retailerId, line.Quantity, product.Price.UnitPrice,
                gross, applied?.DiscountPercent ?? 0m, discount, Math.Round(net / line.Quantity, 2), net,
                applied, eligible, pricedAt, true, product.Price.Id, product.Price.EffectiveFrom,
                product.Price.EffectiveTo);
        }
        return result;
    }

    private async Task<PromotionResult> SetCampaignActiveAsync(
        Guid id, bool isActive, Guid actorUserId, CancellationToken cancellationToken)
    {
        var promotion = await store.FindPromotionAsync(id, cancellationToken)
            ?? throw PromotionOperationException.NotFound("Promotion was not found.");
        if (promotion.PromotionType != PromotionTypes.Campaign)
            throw PromotionOperationException.Validation("Batch discounts must be managed through the batch discount API.");
        var now = timeProvider.GetUtcNow();
        if (isActive && promotion.EndAt <= now)
            throw PromotionOperationException.Conflict("An expired promotion cannot be activated.");
        if (promotion.IsActive == isActive)
            return await GetAsync(id, cancellationToken);
        var oldValue = promotion.IsActive;
        var oldStart = promotion.StartAt;
        if (isActive)
        {
            promotion.StartAt = EffectiveDates.StartFromNow(promotion.StartAt, now);
            promotion.IsDraft = false;
        }
        promotion.IsActive = isActive;
        promotion.UpdatedAt = timeProvider.GetUtcNow();
        AddAudit(id, actorUserId, isActive ? PromotionAuditActions.Activated : PromotionAuditActions.Deactivated,
            new { IsActive = oldValue, StartAt = oldStart }, new { promotion.IsActive, promotion.StartAt }, promotion.UpdatedAt);
        await store.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    private async Task<(string Name, Guid[] ProductIds, Guid[] CategoryIds, Guid[] RetailerIds)> ValidateCampaignAsync(
        string name, decimal minimumQuantity, decimal discountPercent,
        DateTimeOffset startAt, DateTimeOffset endAt, IReadOnlyCollection<Guid> productIds,
        IReadOnlyCollection<Guid> categoryIds, IReadOnlyCollection<Guid> retailerIds,
        CancellationToken cancellationToken)
    {
        var normalizedName = name.Trim();
        if (normalizedName.Length is < 3 or > 200)
            throw PromotionOperationException.Validation("Promotion name must contain between 3 and 200 characters.");
        ValidateMinimumQuantity(minimumQuantity);
        ValidateDiscount(discountPercent, 100m, "Campaign discount");
        ValidatePeriod(startAt, endAt);
        var distinctProducts = productIds.Distinct().ToArray();
        var distinctCategories = categoryIds.Distinct().ToArray();
        var distinctRetailers = retailerIds.Distinct().ToArray();
        if (distinctProducts.Length == 0 && distinctCategories.Length == 0)
            throw PromotionOperationException.Validation("A campaign must target at least one SKU or product category.");
        if ((await store.FindProductsAsync(distinctProducts, cancellationToken)).Count != distinctProducts.Length)
            throw PromotionOperationException.NotFound("One or more campaign products were not found.");
        if ((await store.FindCategoriesAsync(distinctCategories, cancellationToken)).Count != distinctCategories.Length)
            throw PromotionOperationException.NotFound("One or more campaign categories were not found.");
        if ((await store.FindRetailersAsync(distinctRetailers, cancellationToken)).Count != distinctRetailers.Length)
            throw PromotionOperationException.NotFound("One or more campaign retailers were not found.");
        return (normalizedName, distinctProducts, distinctCategories, distinctRetailers);
    }

    private static void ValidateMinimumQuantity(decimal minimumQuantity)
    {
        if (minimumQuantity <= 0 || minimumQuantity > 999999999999999m || minimumQuantity != decimal.Truncate(minimumQuantity))
            throw PromotionOperationException.Validation("Minimum quantity must be a positive whole number of cartons.");
    }

    private static void ValidateDiscount(decimal discountPercent, decimal maximum, string label)
    {
        if (discountPercent < 1m || discountPercent > maximum || decimal.Round(discountPercent, 2) != discountPercent)
            throw PromotionOperationException.Validation($"{label} must be between 1% and {maximum}%.");
    }

    private static void ValidatePeriod(DateTimeOffset startAt, DateTimeOffset endAt)
    {
        if (endAt <= startAt)
            throw PromotionOperationException.Validation("Validity end must be later than validity start.");
    }

    private static DateTimeOffset ValidateNewPeriod(DateTimeOffset startAt, DateTimeOffset endAt, DateTimeOffset now)
    {
        if (EffectiveDates.IsBeforeToday(startAt, now))
            throw PromotionOperationException.Validation("Validity start cannot be before today (Vietnam time).");
        var effectiveStart = EffectiveDates.StartFromNow(startAt, now);
        ValidatePeriod(effectiveStart, endAt);
        return effectiveStart;
    }

    private void AddScopeLinks(Guid promotionId, IEnumerable<Guid> products,
        IEnumerable<Guid> categories, IEnumerable<Guid> retailers, IEnumerable<CampaignProductRuleData>? rules = null)
    {
        var rulesByProduct = rules?.ToDictionary(rule => rule.ProductId);
        foreach (var id in products)
        {
            var rule = rulesByProduct?.GetValueOrDefault(id);
            store.AddPromotionProduct(new PromotionProduct { Id = Guid.NewGuid(), PromotionId = promotionId, ProductId = id,
                MinimumQuantity = rule?.MinimumQuantity, DiscountPercent = rule?.DiscountPercent });
        }
        foreach (var id in categories)
            store.AddPromotionCategory(new PromotionCategory { Id = Guid.NewGuid(), PromotionId = promotionId, ProductCategoryId = id });
        foreach (var id in retailers)
            store.AddPromotionRetailer(new PromotionRetailer { Id = Guid.NewGuid(), PromotionId = promotionId, RetailerId = id });
    }

    private void AddAudit(Guid entityId, Guid actorUserId, string action, object? oldValues,
        object? newValues, DateTimeOffset now, string entityName = "Promotion") =>
        store.AddAuditLog(new AuditLog
        {
            Id = Guid.NewGuid(),
            UserAccountId = actorUserId,
            EntityName = entityName,
            EntityId = entityId,
            Action = action,
            OldValues = oldValues is null ? null : JsonSerializer.Serialize(oldValues),
            NewValues = newValues is null ? null : JsonSerializer.Serialize(newValues),
            CreatedAt = now
        });

    private static PromotionResult ToResult(PromotionView view) => new(
        view.Promotion.Id, view.Promotion.Code, view.Promotion.Name,
        view.Promotion.PromotionType, view.Promotion.MinimumQuantity,
        view.Promotion.DiscountPercent, view.Promotion.StartAt, view.Promotion.EndAt,
        view.Promotion.IsActive, view.Promotion.CreatedByUserId, view.Promotion.CreatedAt,
        view.Promotion.UpdatedAt, view.ProductIds, view.CategoryIds, view.RetailerIds,
        view.Promotion.CampaignMode ?? (view.ProductRules is { Count: > 0 } ? "PerSku" : null), view.ProductRules ?? [], view.Promotion.IsDraft);

    private static BatchDiscountResult ToResult(BatchDiscountView view) => new(
        view.Assignment.Id, view.Batch.Id, view.Batch.BatchCode, view.Warehouse.Id,
        view.Warehouse.Code, view.Product.Id, view.Product.Sku, view.Product.Name,
        view.Batch.ExpirationDate, view.Promotion.Id, view.Promotion.Code,
        view.Promotion.DiscountPercent, view.Promotion.StartAt, view.Promotion.EndAt,
        view.Assignment.IsActive && view.Promotion.IsActive, view.Assignment.AssignedByUserId,
        view.Assignment.AssignedAt, view.Assignment.RemovedAt);

    private static AppliedPromotionSnapshot ToSnapshot(Promotion promotion, CampaignProductRuleData? rule = null) =>
        new(promotion.Id, promotion.Code, promotion.Name,
            promotion.PromotionType, rule?.DiscountPercent ?? promotion.DiscountPercent, rule?.MinimumQuantity ?? promotion.MinimumQuantity,
            promotion.StartAt, promotion.EndAt);
}

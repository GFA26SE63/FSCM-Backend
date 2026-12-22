using HotChocolate.Types;
using HotChocolate.Data;
using HotChocolate.Data.Filters;
using HotChocolate.Data.Sorting;
using FSCM.Domain.Entities;
using FSCM.Application.Features.Storage;

namespace FSCM.API.GraphQL;

public sealed class DomainEntityObjectType<TEntity> : ObjectType<TEntity>
    where TEntity : class
{
    protected override void Configure(IObjectTypeDescriptor<TEntity> descriptor)
    {
        descriptor.Name($"{typeof(TEntity).Name}Entity");
        descriptor.Description($"Service-backed read-only entity view for {typeof(TEntity).Name}.");
        if (typeof(TEntity) == typeof(Product))
        {
            // The key must survive EF projection even when clients select only the signed URL.
            descriptor.Field(typeof(TEntity).GetProperty(nameof(Product.ImageBlobKey))!).IsProjected();
            descriptor.Field("imageUrl").Type<StringType>().Resolve(context =>
            {
                var key = ((Product)(object)context.Parent<TEntity>()).ImageBlobKey;
                return string.IsNullOrWhiteSpace(key) ? null
                    : context.Service<ImageUploadService>().GetReadUrl(ImageCategory.ProductImage, key);
            });
        }
        if (typeof(TEntity) == typeof(LoyaltyReward))
        {
            // Signing a stored reference is local work, not another detail/database request per reward.
            descriptor.Field(typeof(TEntity).GetProperty(nameof(LoyaltyReward.ImageUrl))!).IsProjected();
            descriptor.Field("resolvedImageUrl").Type<StringType>().Resolve(context =>
            {
                var reference = ((LoyaltyReward)(object)context.Parent<TEntity>()).ImageUrl;
                return reference?.StartsWith("reward/", StringComparison.Ordinal) == true
                    ? context.Service<ImageUploadService>().GetReadUrl(ImageCategory.LoyaltyRewardImage, reference)
                    : reference;
            });
        }
        foreach (var property in typeof(TEntity).GetProperties().Where(property =>
                     property.Name.Contains("Hash", StringComparison.Ordinal) ||
                     property.Name.EndsWith("OperationKey", StringComparison.Ordinal) ||
                     (typeof(TEntity) == typeof(AllocationRun) && property.Name == nameof(AllocationRun.AlgorithmSettings)) ||
                     (typeof(TEntity) == typeof(Allocation) &&
                         property.Name is nameof(Allocation.BillingPricePartsJson) or nameof(Allocation.BillingWaveLineId)) ||
                     (typeof(TEntity) == typeof(Shipment) && property.Name == nameof(Shipment.DeliveryOutcomeJson))))
        {
            descriptor.Field(property).Ignore();
        }
    }
}

// Raw snapshots are available only from the staff trace endpoint. Exclude them from generic
// query predicates and sorting as well as from field selection.
public sealed class AllocationRunFilterInput : FilterInputType<AllocationRun>
{
    protected override void Configure(IFilterInputTypeDescriptor<AllocationRun> descriptor) =>
        descriptor.Ignore(run => run.AlgorithmSettings);
}

public sealed class AllocationRunSortInput : SortInputType<AllocationRun>
{
    protected override void Configure(ISortInputTypeDescriptor<AllocationRun> descriptor) =>
        descriptor.Ignore(run => run.AlgorithmSettings);
}

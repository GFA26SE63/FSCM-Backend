using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using FSCM.Application.Features.Notifications;
using FSCM.Domain.Authorization;

namespace FSCM.UnitTests.Contracts;

// Test infrastructure: these checks enforce metadata for mapped methods. They do not claim
// that production methods without a mapping have been reviewed or covered.
[Trait("TestScope", "Unit-case metadata infrastructure")]
public sealed class UnitCaseMetadataTests
{
    [Fact]
    public void Mapped_methods_preserve_reviewed_case_counts_and_completed_classifications()
    {
        var cases = Cases().ToArray();
        Assert.NotEmpty(cases);
        Assert.All(PartialCaseCounts.Keys, signature => Assert.Contains(cases, c => c.ProductionMethod == signature));
        Assert.All(cases.GroupBy(c => c.ProductionMethod), group =>
        {
            var partial = PartialCaseCounts.TryGetValue(group.Key, out var count);
            var expected = partial ? count : 10;
            Assert.True(group.Count() == expected, $"{group.Key}: expected {expected} logical cases, found {group.Count()}.");
            Assert.All(group, c => Assert.Contains(c.Classification, new[] { "A", "B", "N" }));
            if (!partial)
                Assert.Equal(new[] { "A", "B", "N" }, group.Select(c => c.Classification).Distinct().Order().ToArray());
        });
    }

    [Fact]
    public void Mapped_case_identifiers_are_present_and_unique_across_the_unit_suite()
    {
        var cases = Cases().ToArray();
        Assert.All(cases, c => Assert.False(string.IsNullOrWhiteSpace(c.Id), $"Missing CaseId: {c.Test}"));
        Assert.Equal(cases.Length, cases.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Mapped_signatures_resolve_to_current_production_methods_including_overloads()
    {
        var types = new[]
        {
            typeof(NotificationService).Assembly,
            typeof(SystemRoles).Assembly,
            typeof(FSCM.API.Contracts.Identity.LoginRequest).Assembly,
            typeof(FSCM.Infrastructure.Identity.BcryptPasswordHasher).Assembly,
            typeof(FSCM.Persistence.WarehouseWork.FactoryHttpGateway).Assembly
        }.Distinct().SelectMany(assembly => assembly.GetTypes()).ToArray();
        var nullability = new NullabilityInfoContext();
        Assert.All(Cases().Select(c => c.ProductionMethod).Distinct(), signature =>
        {
            var open = signature.IndexOf('(');
            Assert.True(open > 0, $"Invalid production signature: {signature}");
            var prefix = signature[..open];
            var separator = prefix.LastIndexOf('.');
            var owner = prefix[..separator];
            var name = prefix[(separator + 1)..];
            var owners = types.Where(t => t.Name == owner || t.FullName == owner).ToArray();
            // "ctor" identifies a source constructor; compiler-generated record members remain excluded.
            var candidates = name == "ctor"
                ? owners.SelectMany(t => t.GetConstructors(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)).Cast<MethodBase>().ToArray()
                : owners.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    .Where(m => MethodName(m) == name).Cast<MethodBase>().ToArray();
            Assert.True(candidates.Any(method => Compact($"{owner}.{name}({string.Join(", ", method.GetParameters().Select(p => Parameter(p, nullability)))})")
                == CanonicalDefaults(Compact(signature), method.DeclaringType!)), $"Unresolved production signature: {signature}");
        });
    }

    [Fact]
    public void Mapped_cases_use_executable_facts_or_explicit_inline_rows_without_skips()
    {
        foreach (var method in TestMethods())
        {
            if (Production(method) is null) continue;
            var attributes = method.GetCustomAttributesData();
            var fact = Assert.Single(attributes, a => a.AttributeType == typeof(FactAttribute) || a.AttributeType == typeof(TheoryAttribute));
            Assert.DoesNotContain(fact.NamedArguments, a => a.MemberName == nameof(FactAttribute.Skip) && a.TypedValue.Value is not null);
            if (fact.AttributeType == typeof(TheoryAttribute))
            {
                Assert.NotEmpty(attributes.Where(a => a.AttributeType == typeof(InlineDataAttribute)));
                Assert.DoesNotContain(attributes, a => a.AttributeType == typeof(MemberDataAttribute) || a.AttributeType == typeof(ClassDataAttribute));
            }
        }
    }

    // These targets already document partial review or fewer independent reader/helper paths.
    // Freeze their current coverage explicitly: they are not claimed to satisfy the ten-case
    // review standard. Do not fabricate abnormal/boundary cases for nonvalidating helpers.
    // Completing a review means adding meaningful cases and removing its entry here.
    private static readonly IReadOnlyDictionary<string, int> PartialCaseCounts = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["WriteOffService.ListAttachmentsAsync(Guid writeOffId, CancellationToken ct)"] = 6,
        ["WriteOffService.RemoveAttachmentAsync(Guid writeOffId, Guid attachmentId, CancellationToken ct)"] = 6,
        ["ReceiptInspection.Read(string json)"] = 5,
        ["FactoryReceiptExpectation.get_AllReceived()"] = 5,
        ["BackgroundJobSettings.Validate(string key, JsonElement value)"] = 5,
        ["WarehouseConfigurationService.ListConfigurationHistoryAsync(string key, CancellationToken cancellationToken)"] = 7,
        ["WarehouseConfigurationService.DeactivateMlorAsync(Guid mlorId, Guid updatedByUserId, CancellationToken cancellationToken)"] = 5,
        ["WarehouseConfigurationService.GetWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken)"] = 7,
        ["WarehouseConfigurationService.ListTransitRulesAsync(Guid warehouseId, bool includeInactive, CancellationToken cancellationToken)"] = 7,
        ["WarehouseConfigurationService.ListTransitRulesByWarehouseIdsAsync(IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken)"] = 6,
        ["TransitTableService.GetCurrentAsync(CancellationToken cancellationToken)"] = 3,
        ["TransitTableService.GetVersionAsync(int version, CancellationToken cancellationToken)"] = 3,
        ["TerritoryService.GetRegionAsync(Guid regionId, CancellationToken cancellationToken)"] = 3,
        ["TerritoryService.GetSalesGroupAsync(Guid salesGroupId, CancellationToken cancellationToken)"] = 3,
        ["ImageValidation.NormalizeContentType(string contentType)"] = 9,
        ["ImageValidation.ExtensionFor(string contentType)"] = 9,
        ["ShipmentService.IsPaymentSettled(SalesOrder order, string? paymentStatus)"] = 7,
        ["ShelfLifeDiscountService.GetCurrentAsync(CancellationToken cancellationToken)"] = 3,
        ["ShelfLifeDiscountService.GetVersionAsync(int version, CancellationToken cancellationToken)"] = 3,
        ["WarehouseLogisticsReportBuilder.Validate(WarehouseLogisticsReportQuery query)"] = 8,
        ["PromotionService.GetBatchDiscountAsync(Guid id, CancellationToken cancellationToken)"] = 5,
        ["PromotionService.ListBatchDiscountsAsync(Guid? warehouseId, Guid? productId, bool includeInactive, CancellationToken cancellationToken)"] = 4,
        ["PromotionService.RemoveBatchDiscountAsync(Guid id, Guid actorUserId, CancellationToken cancellationToken)"] = 6,
        ["PromotionService.GetAsync(Guid id, CancellationToken cancellationToken)"] = 5,
        ["PromotionService.ListAsync(bool includeInactive, CancellationToken cancellationToken)"] = 4,
        ["FiscalCalendar.IsClosed(FiscalYearSetting year, DateTimeOffset now)"] = 6,
        ["FiscalCalendar.Previous(IReadOnlyCollection<FiscalYearSetting> years, FiscalYearSetting target)"] = 6,
        ["FiscalCalendar.Cutoff(FiscalYearSetting target, FiscalYearSetting previous)"] = 6,
        // Ten scheduling combinations exist, but this nonvalidating helper has no abnormal business branch.
        ["DeliveryPreparationSettings.OpensAt(DateOnly? date, DateTimeOffset? slotStart = null)"] = 10,
        ["ProductionForecast.Today(TimeProvider clock)"] = 2,
        ["ProductionForecast.NextMonth(DateOnly today)"] = 1,
        ["ProductionForecast.Prorate(ProductionPlan plan, DateOnly month, ForecastResult forecast)"] = 5,
        ["PayOsLinkLifetime.ExpiredAtAsync(IPayOsLinkLifetimeSource? source, TimeProvider timeProvider, CancellationToken cancellationToken)"] = 6,
        ["DeliveryOperationsRules.DeadlinePassed(DateOnly? deadline, DateTimeOffset now)"] = 4,
        ["DeliveryOperationsRules.ValidateTerms(DeliveryPlanTerms terms)"] = 8,
        ["DeliveryWaveRules.RequireCoordination(DeliveryPlan plan)"] = 6,
        ["DeliveryWaveRules.IsQuoteVisible(SalesOrder order)"] = 4,
        ["MobileSnapshotService.GetAsync(Guid salesUserId, CancellationToken cancellationToken)"] = 4,
        ["LoyaltyService.GetAsync(Guid id, CancellationToken cancellationToken)"] = 5,
        ["OrderLoyaltyEligibility.Capture(Guid retailerId, DateTimeOffset at, IEnumerable<LoyaltyProgram> programs)"] = 8,
        ["RewardService.GetAsync(Guid id, CancellationToken cancellationToken)"] = 8,
        ["InventoryService.GetReceiptAsync(Guid receiptId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)"] = 5,
        ["InventoryService.GetExpiryHealthAsync(bool schedulerEnabled, string scheduleTimeZone, string scheduleLocalTime, CancellationToken cancellationToken)"] = 5,
        ["InventoryLockService.GetAsync(Guid lockId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)"] = 6,
        ["InventoryLockService.ListAsync(Guid actorUserId, string actorRole, Guid? warehouseId, Guid? batchId, string? status, CancellationToken cancellationToken)"] = 7,
        ["OtpChannels.Normalize(string? value)"] = 8,
        ["RetailerOtpPolicy.FromSnapshot(string json)"] = 4,
        ["DeliveryService.GetByOrderAsync(Guid orderId, Guid actorUserId, string actorRole, CancellationToken cancellationToken)"] = 7,
        ["DeliveryService.SetDriverActiveAsync(Guid id, bool isActive, string actorRole, CancellationToken cancellationToken)"] = 7,
        ["DeliveryService.SetVehicleActiveAsync(Guid id, bool isActive, string actorRole, CancellationToken cancellationToken)"] = 7,
        ["ComplaintService.CancelAsync(Guid id, Guid actor, CancellationToken ct)"] = 7,
        ["ComplaintService.GetAsync(Guid id, Guid actor, string role, CancellationToken ct)"] = 3,
        ["ComplaintReasonTree.Active()"] = 1,
        ["CatalogService.InactivateProductAsync(Guid productId, CancellationToken cancellationToken)"] = 6,
        ["CatalogService.GetCategoryAsync(Guid categoryId, CancellationToken cancellationToken)"] = 3,
        ["CatalogService.GetProductAsync(Guid productId, CancellationToken cancellationToken)"] = 6,
        ["CatalogService.ListPriceHistoryAsync(Guid productId, CancellationToken cancellationToken)"] = 5,
        ["CatalogService.ListPriceHistoryByProductIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)"] = 6,
        ["AllocationRunService.RunNowAsync(DateTimeOffset? cutoffAt, CancellationToken cancellationToken)"] = 4,
        ["PurchaseOrderCutoffs.IsCutoff(DateTimeOffset cutoff)"] = 7,
    };

    private sealed record Case(string ProductionMethod, string Classification, string Id, string Test);

    private static IEnumerable<MethodInfo> TestMethods() => typeof(UnitCaseMetadataTests).Assembly.GetTypes()
        .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        .Where(m => m.IsDefined(typeof(FactAttribute), true));

    private static string? Trait(IEnumerable<CustomAttributeData> attributes, string name) => attributes
        .Where(a => a.AttributeType == typeof(TraitAttribute) && (string?)a.ConstructorArguments[0].Value == name)
        .Select(a => (string?)a.ConstructorArguments[1].Value).SingleOrDefault();

    private static string? Production(MethodInfo method) => Trait(method.GetCustomAttributesData(), "ProductionMethod")
        ?? Trait(method.DeclaringType!.GetCustomAttributesData(), "ProductionMethod");

    private static IEnumerable<Case> Cases()
    {
        foreach (var method in TestMethods())
        {
            var production = Production(method);
            if (production is null) continue;
            var attributes = method.GetCustomAttributesData();
            var classification = Trait(attributes, "Classification") ?? "";
            var test = $"{method.DeclaringType!.FullName}.{method.Name}";
            if (!method.IsDefined(typeof(TheoryAttribute), true))
                yield return new(production, classification, Trait(attributes, "CaseId") ?? "", test);
            else
                foreach (var row in attributes.Where(a => a.AttributeType == typeof(InlineDataAttribute)))
                {
                    var values = (IReadOnlyCollection<CustomAttributeTypedArgument>)row.ConstructorArguments.Single().Value!;
                    yield return new(production, classification, values.FirstOrDefault().Value as string ?? "", test);
                }
        }
    }

    private static string MethodName(MethodInfo method) => method.Name + (method.IsGenericMethodDefinition
        ? "<" + string.Join(",", method.GetGenericArguments().Select(t => t.Name)) + ">" : "");

    private static string Compact(string value) => Regex.Replace(value, @"\s+", "");

    private static string Parameter(ParameterInfo parameter, NullabilityInfoContext context)
    {
        var byRef = parameter.ParameterType.IsByRef;
        var prefix = parameter.IsOut ? "out " : byRef ? "ref " : "";
        if (parameter.Position == 0 && parameter.Member.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false))
            prefix = "this " + prefix;
        var type = byRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;
        var result = $"{prefix}{TypeName(type, context.Create(parameter))} {parameter.Name}";
        if (parameter.HasDefaultValue)
            result += " = " + DefaultLiteral(type, parameter.DefaultValue);
        return result;
    }

    private static string DefaultLiteral(Type type, object? value)
    {
        if (value is null) return type.IsValueType && Nullable.GetUnderlyingType(type) is null ? "default" : "null";
        if (type.IsEnum) return type.Name + "." + Enum.GetName(type, value);
        if (value is bool flag) return flag ? "true" : "false";
        if (value is string text) return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }

    private static string CanonicalDefaults(string signature, Type owner)
    {
        // Reflection exposes evaluated defaults, whereas source can use a public const name.
        // Substitute only complete default expressions, not parameter/type names or arbitrary text.
        foreach (var constantOwner in new[] { owner, typeof(FSCM.Domain.Authorization.SystemRoles) }.Distinct())
        foreach (var field in constantOwner.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(f => f.IsLiteral))
        {
            var literal = DefaultLiteral(field.FieldType, field.GetRawConstantValue());
            var symbols = new[] { constantOwner.Name + "." + field.Name, constantOwner.FullName + "." + field.Name };
            if (constantOwner == owner) symbols = symbols.Append(field.Name).ToArray();
            foreach (var symbol in symbols)
                foreach (var end in new[] { ",", ")" })
                    signature = signature.Replace("=" + symbol + end, "=" + literal + end, StringComparison.Ordinal);
        }
        return signature;
    }

    private static string TypeName(Type type, NullabilityInfo? info)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null) return TypeName(underlying, null) + "?";
        if (type.IsArray) return TypeName(type.GetElementType()!, info?.ElementType) + "[]" + (info?.ReadState == NullabilityState.Nullable ? "?" : "");
        var alias = type == typeof(string) ? "string" : type == typeof(int) ? "int" : type == typeof(bool) ? "bool"
            : type == typeof(decimal) ? "decimal" : type == typeof(byte) ? "byte" : type == typeof(long) ? "long" : type.Name;
        if (type.IsGenericType)
            alias = type.Name[..type.Name.IndexOf('`')] + "<" + string.Join(", ", type.GenericTypeArguments.Select((t, i) => TypeName(t, info?.GenericTypeArguments.ElementAtOrDefault(i)))) + ">";
        return alias + (!type.IsValueType && info?.ReadState == NullabilityState.Nullable ? "?" : "");
    }
}

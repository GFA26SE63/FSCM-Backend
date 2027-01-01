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
    public void Each_mapped_production_method_has_exactly_ten_cases_and_all_three_classifications()
    {
        var cases = Cases().ToArray();
        Assert.NotEmpty(cases);
        foreach (var group in cases.GroupBy(c => c.ProductionMethod))
        {
            Assert.True(group.Count() == 10, $"{group.Key}: expected 10 logical cases, found {group.Count()}.");
            Assert.Equal(new[] { "A", "B", "N" }, group.Select(c => c.Classification).Distinct().Order().ToArray());
        }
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
        foreach (var signature in Cases().Select(c => c.ProductionMethod).Distinct())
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
                    .Where(m => m.Name == name).Cast<MethodBase>().ToArray();
            Assert.Contains(candidates, method => Compact($"{owner}.{name}({string.Join(", ", method.GetParameters().Select(p => Parameter(p, nullability)))})")
                == CanonicalDefaults(Compact(signature), method.DeclaringType!));
        }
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

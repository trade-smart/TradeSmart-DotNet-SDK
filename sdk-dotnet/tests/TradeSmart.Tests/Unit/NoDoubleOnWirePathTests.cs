using System.Reflection;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// No price, money or volume passes through binary floating point on the way to or from the wire (contract §7.3):
/// by reflection, no <see cref="double"/> or <see cref="float"/> field, property, parameter or return
/// value in <c>Core.Wire</c>, <c>Core.Transport</c>, <c>Core.Endpoints</c> or <c>Analytics</c> (nested and compiler-made types
/// included), in a model or parameter record, or in <see cref="PriceInput"/>, except the pinned members below. The
/// <c>Greeks</c> namespace is the one namespace exempt as a whole (with its reason): it is never scanned, and a test
/// proves it still carries doubles, so the exemption cannot outlive its need.
/// </summary>
public sealed class NoDoubleOnWirePathTests
{
    private const string Root = "TradeSmartOnline.Sdk";

    /// <summary>
    /// The namespaces scanned in full: every member of every type. <c>Analytics</c> is not on the wire, but its values
    /// are <see cref="decimal"/> by design (contract §11): a double there must be a deliberate allowed entry.
    /// </summary>
    private static readonly string[] WirePath =
        [Root + ".Core.Wire", Root + ".Core.Transport", Root + ".Core.Endpoints", Root + ".Analytics"];

    /// <summary>The namespaces whose public properties are scanned (the models and the parameter records).</summary>
    private static readonly string[] Records = [Root + ".Models", Root + ".Params"];

    /// <summary>The allowed members (<c>Type.Member</c>), each with its reason.</summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["PriceInput.op_Implicit(Double)"] =
            "the double conversion: read through its shortest round-trip text, never its binary expansion",
        ["PriceInput.op_Implicit(Single)"] = "[Obsolete(error: true)]: a float price does not compile",
        ["PriceInput..ctor"] = "holds the double of the double conversion until PriceText reads its shortest text",
        ["PriceInput.Binary"] = "the double of the double conversion, read only by PriceText",
        ["PriceInput.get_Binary"] = "the double of the double conversion, read only by PriceText",
        ["PriceInput.<Binary>k__BackingField"] = "the double of the double conversion, read only by PriceText",
        ["HandlerFactory.Duration"] = "a timeout in seconds (ClientConfig, contract floats), never a price",
        ["OptionGreeksParams.Rate"] =
            "an annual interest rate for the Greeks maths (contract §10.7: a float), never sent; prices stay PriceInput",
        ["OptionGreeksParams.DividendYield"] =
            "an annual dividend yield for the Greeks maths (contract §10.7: a float), never sent; prices stay PriceInput",
    };

    /// <summary>The namespaces exempt as a whole (never in the scanned lists), each with its reason.</summary>
    private static readonly Dictionary<string, string> ExemptNamespaces = new(StringComparer.Ordinal)
    {
        [Root + ".Greeks"] =
            "option Greeks and implied volatility are model maths on double by design (contract §10: floats in, floats"
            + " or null out); nothing in the namespace reaches the wire, and prices sent to the API stay decimal",
    };

    /// <summary>
    /// Internal namespaces off the wire path that hold doubles by design (never in the scanned lists), each with its
    /// reason. A namespace not listed here, in <see cref="WirePath"/>, <see cref="Records"/> or
    /// <see cref="ExemptNamespaces"/> is simply not scanned; this list names the ones known to carry doubles.
    /// </summary>
    private static readonly Dictionary<string, string> OffWireNamespaces = new(StringComparer.Ordinal)
    {
        [Root + ".Core.Options"] =
            "the option-contract, carry and Greeks-flow steps feed the Greeks maths, which take and give doubles (rates,"
            + " year fractions, the carry factor, given prices); quoted prices arrive as decimals and nothing here is sent",
    };

    private static readonly Assembly Library = typeof(TradeSmart).Assembly;

    private static bool IsBinary(Type type)
    {
        Type plain = Nullable.GetUnderlyingType(type) ?? type;
        while (plain.HasElementType)
        {
            plain = plain.GetElementType()!;
        }

        return plain == typeof(double) || plain == typeof(float)
            || (plain.IsGenericType && plain.GetGenericArguments().Any(IsBinary));
    }

    /// <summary>The declaring type's name, without its namespace or the nesting of a compiler-made type.</summary>
    private static string Owner(Type type)
    {
        Type outer = type;
        while (outer.DeclaringType is not null)
        {
            outer = outer.DeclaringType;
        }

        return outer.Name;
    }

    private static IEnumerable<string> BinaryMembers(Type type, bool publicPropertiesOnly)
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;
        if (publicPropertiesOnly)
        {
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            {
                if (IsBinary(property.PropertyType))
                {
                    yield return Owner(type) + "." + property.Name;
                }
            }

            yield break;
        }

        foreach (FieldInfo field in type.GetFields(All).Where(f => IsBinary(f.FieldType)))
        {
            yield return Owner(type) + "." + field.Name;
        }

        foreach (PropertyInfo property in type.GetProperties(All).Where(p => IsBinary(p.PropertyType)))
        {
            yield return Owner(type) + "." + property.Name;
        }

        foreach (MethodBase method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
        {
            bool returns = method is MethodInfo info && IsBinary(info.ReturnType);
            ParameterInfo[] parameters = method.GetParameters();
            if (returns || parameters.Any(p => IsBinary(p.ParameterType)))
            {
                yield return method.Name == "op_Implicit"
                    ? Owner(type) + ".op_Implicit(" + parameters[0].ParameterType.Name + ")"
                    : Owner(type) + "." + method.Name;
            }
        }
    }

    private static List<string> Found()
    {
        var found = new List<string>();
        foreach (Type type in Library.GetTypes())
        {
            string ns = type.Namespace ?? "";
            if (WirePath.Any(path => ns == path || ns.StartsWith(path + ".", StringComparison.Ordinal)))
            {
                found.AddRange(BinaryMembers(type, publicPropertiesOnly: false));
            }
            else if (Records.Contains(ns))
            {
                found.AddRange(BinaryMembers(type, publicPropertiesOnly: true));
            }
        }

        found.AddRange(BinaryMembers(typeof(PriceInput), publicPropertiesOnly: false));
        return found;
    }

    [Fact]
    public void NoDoubleOrFloatOnTheWirePathExceptThePinnedMembers()
    {
        List<string> unexpected = [.. Found().Where(member => !Allowed.ContainsKey(member)).Distinct().Order(StringComparer.Ordinal)];

        Assert.Empty(unexpected);
    }

    [Fact]
    public void EveryPinnedMemberStillExists()
    {
        HashSet<string> found = [.. Found()];

        Assert.All(Allowed.Keys, member => Assert.Contains(member, found));
    }

    [Fact]
    public void OnlyTheGreeksNamespaceIsExempt() =>
        Assert.Equal([Root + ".Greeks"], ExemptNamespaces.Keys);

    [Fact]
    public void TheExemptNamespacesAreNotScannedAndStillCarryDoubles()
    {
        foreach ((string ns, string reason) in ExemptNamespaces)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason), ns + " has no reason");
            Assert.DoesNotContain(ns, Records);
            Assert.DoesNotContain(WirePath, path => ns == path || ns.StartsWith(path + ".", StringComparison.Ordinal));
            Type[] types = [.. Library.GetTypes().Where(t => t.Namespace == ns)];
            Assert.NotEmpty(types);
            Assert.NotEmpty(types.SelectMany(t => BinaryMembers(t, publicPropertiesOnly: false)));
        }
    }

    [Fact]
    public void OnlyCoreOptionsIsListedOffTheWirePath() =>
        Assert.Equal([Root + ".Core.Options"], OffWireNamespaces.Keys);

    [Fact]
    public void TheOffWireNamespacesAreNotScannedAndStillCarryDoubles()
    {
        foreach ((string ns, string reason) in OffWireNamespaces)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason), ns + " has no reason");
            Assert.DoesNotContain(ns, Records);
            Assert.DoesNotContain(ns, ExemptNamespaces.Keys);
            Assert.DoesNotContain(WirePath, path => ns == path || ns.StartsWith(path + ".", StringComparison.Ordinal));
            Type[] types = [.. Library.GetTypes().Where(t => t.Namespace == ns)];
            Assert.NotEmpty(types);
            Assert.NotEmpty(types.SelectMany(t => BinaryMembers(t, publicPropertiesOnly: false)));
        }
    }

    [Fact]
    public void TheScanSeesTheWirePathTypes()
    {
        // A namespace rename would otherwise make the scan pass on nothing.
        Assert.All(WirePath, path => Assert.Contains(Library.GetTypes(), t => t.Namespace == path));
        Assert.All(Records, path => Assert.Contains(Library.GetTypes(), t => t.Namespace == path));
    }

    [Fact]
    public void TheScanFindsADouble()
    {
        Assert.True(IsBinary(typeof(double?)));
        Assert.True(IsBinary(typeof(float[])));
        Assert.True(IsBinary(typeof(IReadOnlyList<double>)));
        Assert.False(IsBinary(typeof(decimal?)));
    }

    [Fact]
    public void TheFloatConversionDoesNotCompile()
    {
        MethodInfo conversion = typeof(PriceInput).GetMethods()
            .Single(m => m.Name == "op_Implicit" && m.GetParameters()[0].ParameterType == typeof(float));

        Assert.True(conversion.GetCustomAttribute<ObsoleteAttribute>()?.IsError);
    }
}

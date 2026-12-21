using System.Reflection;
using System.Reflection.Emit;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The public surface: the namespaces of <c>TradeSmart.dll</c>'s exported types are exactly the seven pinned below,
/// and the exported types of each are exactly the pinned lists, so an accidental public type fails here until it is
/// pinned on purpose. The deliberate oddities are pinned too: <see cref="TimeInput"/>'s three
/// <c>[Obsolete(error: true)]</c> conversions, <see cref="PriceInput"/>'s float one, and the oblivious
/// <c>~override Equals(object)</c> lines of the open enums and <c>ScripKey</c> in the public API file.
/// </summary>
public sealed class PublicSurfaceTests
{
    private const string Root = "TradeSmartOnline.Sdk";

    /// <summary>Namespace (relative to the root, <c>""</c> for the root) to its exported types (nested as <c>A+B</c>).</summary>
    private static readonly Dictionary<string, string[]> Surface = new(StringComparer.Ordinal)
    {
        [""] =
        [
            "AccessToken", "ClientConfig", "PriceInput", "Prices", "Rejections", "SdkVersion", "Secret", "TimeInput", "TradeSmart",
            "TradeSmartEnvironment",
            "TradeSmartOptions",
        ],
        ["Analytics"] = ["Analytics", "BuildupReading", "MaxPain"],
        ["Enums"] =
        [
            "Buildup", "BuildupExtensions", "Exchange", "GttAlertType", "GttValidity", "OrderStatus", "OrderType",
            "Product", "TransactionType", "Validity",
        ],
        ["Errors"] =
        [
            "ApiException", "AuthenticationException", "ConfigurationException", "FieldError", "KeyFileException",
            "NetworkException",
            "NotFoundException", "OrderRejectedException", "OrderStatusUnknownException", "PriceBandException", "RateLimitException",
            "RequestTimeoutException", "RequestValidationException", "ResponseParseException", "ServerException",
            "SubscriptionLimitException", "TradeSmartException", "TransportException",
        ],
        ["Greeks"] = ["Greeks", "OptionGreeks", "OptionPricing"],
        ["Models"] =
        [
            "Candle", "ChainRow", "ConnectAck", "DailyCandle", "DepthAck", "DepthFeed", "Gtt", "HeartbeatAck", "Holding",
            "HoldingInstrument", "Limits", "OcoLegRow", "OcoSide", "OcoTrigger", "OptionChainSnapshot", "OptionContract",
            "Order", "OrderAck", "OrderHistoryEntry", "OrderMargin", "OrderUpdate", "Position", "PositionAck",
            "PositionUpdate", "ProductInfo", "Quote", "ScripMatch", "SecurityInfo", "SlicedOrderData", "SlicedOrderResult", "StreamMessage",
            "TouchlineAck", "TouchlineFeed", "Trade", "TriggeredGtt", "UnknownMessage", "UnsubscribeAck", "UserDetails",
        ],
        ["Params"] =
        [
            "DownloadInstrumentsParams", "Expect", "HistoricalDataParams", "HoldingsParams", "ModifyGttParams",
            "ModifyOcoParams", "ModifyOrderParams", "OcoLeg", "OptionGreeksParams", "OrderMarginParams", "PlaceGttParams", "PlaceOcoParams",
            "PlaceOrderParams", "PlaceSlicedOrderParams", "RequestParams",
        ],
        ["Streaming"] =
        [
            "LiveOptionChain", "OptionChainParams", "ScripKey", "StreamState", "StreamStateExtensions", "TradeSmartStream",
            "TradeSmartStreamOptions",
        ],
        ["Testing"] =
        [
            "Drill", "DrillKind", "Drills", "Instrument", "OfflineBroker", "OfflineOrder", "OfflineRequest",
        ],
    };

    /// <summary>The namespaces nothing else in the library may reference: the offline broker and the login tool.</summary>
    private static readonly string[] OptIn = [Root + ".Testing", Root + ".Core.Testing", Root + ".Core.Cli"];

    /// <summary>The tracked public API files, shipped then unshipped.</summary>
    private static readonly string[] PublicApiFiles = ["PublicAPI.Shipped.txt", "PublicAPI.Unshipped.txt"];

    /// <summary>The oblivious lines of <c>PublicAPI.Shipped.txt</c> and <c>PublicAPI.Unshipped.txt</c> (the open enums' and ScripKey's Equals).</summary>
    private static readonly string[] ObliviousLines =
    [
        "~override TradeSmartOnline.Sdk.Enums.Exchange.Equals(object obj) -> bool",
        "~override TradeSmartOnline.Sdk.Enums.GttAlertType.Equals(object obj) -> bool",
        "~override TradeSmartOnline.Sdk.Enums.GttValidity.Equals(object obj) -> bool",
        "~override TradeSmartOnline.Sdk.Enums.OrderStatus.Equals(object obj) -> bool",
        "~override TradeSmartOnline.Sdk.Enums.OrderType.Equals(object obj) -> bool",
        "~override TradeSmartOnline.Sdk.Enums.Product.Equals(object obj) -> bool",
        "~override TradeSmartOnline.Sdk.Enums.TransactionType.Equals(object obj) -> bool",
        "~override TradeSmartOnline.Sdk.Enums.Validity.Equals(object obj) -> bool",
        "~override TradeSmartOnline.Sdk.Streaming.ScripKey.Equals(object obj) -> bool",
    ];

    private static readonly Type[] Exported = typeof(TradeSmart).Assembly.GetExportedTypes();

    private static string Relative(string? ns) => ns == Root ? "" : ns![(Root.Length + 1)..];

    /// <summary>A type's name inside its namespace (<c>Outer+Inner</c> for a nested type).</summary>
    private static string Name(Type type) => type.FullName![(type.Namespace!.Length + 1)..];

    [Fact]
    public void TheNamespacesAreExactlyTheNinePublicOnes()
    {
        string[] namespaces = [.. Exported.Select(t => t.Namespace!).Distinct().Order(StringComparer.Ordinal)];

        Assert.Equal(
            [
                Root, Root + ".Analytics", Root + ".Enums", Root + ".Errors", Root + ".Greeks", Root + ".Models", Root + ".Params",
                Root + ".Streaming", Root + ".Testing",
            ],
            namespaces);
    }

    /// <summary>
    /// Contract §16 "Isolation" (and the login tool's rule): constructing a client or a stream never loads a
    /// <c>Testing</c> or <c>Core.Cli</c> type, because no type outside those namespaces refers to one, in a signature,
    /// a field, a base type or a method body (every metadata token of every IL body is resolved).
    /// </summary>
    [Fact]
    public void NoClientOrStreamTypeRefersToTheTestingOrCliNamespaces()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Type type in typeof(TradeSmart).Assembly.GetTypes().Where(t => !IsOptIn(t)))
        {
            foreach (string reference in References(type).Where(IsOptInName))
            {
                found.Add(type.FullName + " -> " + reference);
            }
        }

        Assert.Empty(found);
        Assert.True(IsOptIn(typeof(Testing.OfflineBroker)));
    }

    /// <summary>The scan sees a reference from a body: the offline broker's own body names its routes.</summary>
    [Fact]
    public void TheReferenceScanSeesMethodBodies() =>
        Assert.Contains(References(typeof(Testing.OfflineBroker)), name => name.StartsWith(Root + ".Core.Testing.", StringComparison.Ordinal));

    private static bool IsOptInName(string fullName) =>
        OptIn.Any(ns => fullName.StartsWith(ns + ".", StringComparison.Ordinal));

    private static bool IsOptIn(Type type)
    {
        Type outer = type;
        while (outer.DeclaringType is not null)
        {
            outer = outer.DeclaringType;
        }

        return outer.Namespace is { } ns && OptIn.Contains(ns);
    }

    /// <summary>The full names of every type <paramref name="type"/> refers to.</summary>
    private static IEnumerable<string> References(Type type)
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var types = new List<Type?> { type.BaseType };
        types.AddRange(type.GetInterfaces());
        types.AddRange(type.GetFields(All).Select(f => f.FieldType));
        types.AddRange(type.GetProperties(All).Select(p => p.PropertyType));
        foreach (MethodBase method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
        {
            if (method is MethodInfo info)
            {
                types.Add(info.ReturnType);
            }

            types.AddRange(method.GetParameters().Select(p => p.ParameterType));
            types.AddRange(BodyReferences(method));
        }

        return types.Where(t => t is not null).SelectMany(t => Flatten(t!)).Select(t => t.FullName ?? t.Name);
    }

    private static IEnumerable<Type> Flatten(Type type)
    {
        Type plain = type.HasElementType ? type.GetElementType()! : type;
        yield return plain;
        if (plain.IsGenericType)
        {
            foreach (Type argument in plain.GetGenericArguments().SelectMany(Flatten))
            {
                yield return argument;
            }
        }
    }

    /// <summary>The declaring types of every member and type token in the IL body of <paramref name="method"/>.</summary>
    private static IEnumerable<Type> BodyReferences(MethodBase method)
    {
        byte[]? il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            yield break;
        }

        Type[]? typeArguments = method.DeclaringType is { IsGenericType: true } owner ? owner.GetGenericArguments() : null;
        Type[]? methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (int at = 0; at < il.Length;)
        {
            OpCode code = il[at] == 0xFE ? TwoByte[il[at + 1]] : OneByte[il[at]];
            at += code.Size;
            int size = OperandSize(code.OperandType, il, at);
            if (code.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType
                or OperandType.InlineTok)
            {
                int token = BitConverter.ToInt32(il, at);
                MemberInfo? member = method.Module.ResolveMember(token, typeArguments, methodArguments);
                if (member is Type resolved)
                {
                    yield return resolved;
                }
                else if (member?.DeclaringType is { } declaring)
                {
                    yield return declaring;
                }

                if (member is MethodInfo called)
                {
                    yield return called.ReturnType;
                    foreach (Type argument in called.IsGenericMethod ? called.GetGenericArguments() : [])
                    {
                        yield return argument;
                    }
                }
            }

            at += size;
        }
    }

    private static readonly OpCode[] OneByte = new OpCode[256];
    private static readonly OpCode[] TwoByte = new OpCode[256];

    static PublicSurfaceTests()
    {
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var code = (OpCode)field.GetValue(null)!;
            ushort value = unchecked((ushort)code.Value);
            if (code.Size == 1)
            {
                OneByte[value] = code;
            }
            else
            {
                TwoByte[value & 0xFF] = code;
            }
        }
    }

    private static int OperandSize(OperandType operand, byte[] il, int at) => operand switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, at)),
        _ => 4,
    };

    [Fact]
    public void EachNamespaceExportsExactlyThePinnedTypes()
    {
        foreach ((string ns, string[] pinned) in Surface)
        {
            string[] actual = [.. Exported.Where(t => Relative(t.Namespace) == ns).Select(Name).Order(StringComparer.Ordinal)];
            Assert.True(
                pinned.Order(StringComparer.Ordinal).SequenceEqual(actual),
                "namespace '" + ns + "': expected [" + string.Join(", ", pinned) + "] but found [" + string.Join(", ", actual) + "]");
        }
    }

    [Fact]
    public void NoCoreTypeIsPublic() =>
        Assert.DoesNotContain(Exported, t => t.Namespace!.StartsWith(Root + ".Core", StringComparison.Ordinal));

    [Theory]
    [InlineData(typeof(double))]
    [InlineData(typeof(float))]
    [InlineData(typeof(decimal))]
    public void TimeInputsFractionalConversionsDoNotCompile(Type from)
    {
        MethodInfo conversion = typeof(TimeInput).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Explicit" && m.GetParameters()[0].ParameterType == from);

        ObsoleteAttribute obsolete = Assert.IsType<ObsoleteAttribute>(conversion.GetCustomAttribute<ObsoleteAttribute>());
        Assert.True(obsolete.IsError);
    }

    [Fact]
    public void TimeInputHasNoOtherExplicitConversion() =>
        Assert.Equal(3, typeof(TimeInput).GetMethods(BindingFlags.Public | BindingFlags.Static).Count(m => m.Name == "op_Explicit"));

    [Fact]
    public void PriceInputsFloatConversionDoesNotCompile()
    {
        MethodInfo conversion = typeof(PriceInput).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Implicit" && m.GetParameters()[0].ParameterType == typeof(float));

        Assert.True(conversion.GetCustomAttribute<ObsoleteAttribute>()?.IsError);
    }

    [Fact]
    public void ThePublicApiFileHasExactlyThePinnedObliviousLines()
    {
        string folder = Path.Combine(RepoPaths.SdkRoot, "src", "TradeSmart");
        string[] oblivious =
        [
            .. PublicApiFiles
                .SelectMany(name => File.ReadLines(Path.Combine(folder, name)))
                .Where(line => line.StartsWith('~'))
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(ObliviousLines, oblivious);
    }

    [Fact]
    public void EveryOpenEnumOverridesEqualsOnItsWireCode()
    {
        foreach (Type type in Exported.Where(t => t.Namespace == Root + ".Enums" && t.IsValueType && !t.IsEnum))
        {
            MethodInfo equals = type.GetMethod(nameof(Equals), [typeof(object)])!;
            Assert.Equal(type, equals.DeclaringType);
        }
    }
}

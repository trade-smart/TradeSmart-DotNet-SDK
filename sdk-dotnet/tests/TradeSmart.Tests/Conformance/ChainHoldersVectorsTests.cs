using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>chain_holders.json</c> (contract §9.4, §9.9): the touchline key holders of the subscription
/// registry, step by step on a fresh registry. The requests a step sends are the engine's rule over the registry:
/// the client's subscribe sends <c>t</c> for every key given; its unsubscribe sends <c>u</c> for the keys no chain holds
/// (<see cref="Subscriptions.RemoveClientTouchline"/>); a chain sends <c>t</c> for the keys no one held
/// (<see cref="Subscriptions.Acquire"/>) and <c>u</c> for the keys it held last (<see cref="Subscriptions.Release"/>).
/// The engine itself (its locks, frames and tick routing) is covered by <c>LiveOptionChainTests</c>.
/// </summary>
public sealed class ChainHoldersVectorsTests
{
    private const string File = "chain_holders.json";

    public static TheoryData<string> CaseNames() =>
        [.. VectorFiles.LoadSection(File, "cases").Select(c => (string)c["name"]!)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatches(string name)
    {
        OrderedMap vector = VectorFiles.LoadSection(File, "cases").Single(c => (string)c["name"]! == name);
        var steps = ((IReadOnlyList<object?>)vector["steps"]!).Cast<OrderedMap>().ToList();
        var registry = new Subscriptions();
        var holders = new Dictionary<string, object>(StringComparer.Ordinal);
        var named = new SortedSet<string>(StringComparer.Ordinal);
        foreach (OrderedMap step in steps)
        {
            named.UnionWith(Keys(step["keys"]));
        }

        int index = 0;
        foreach (OrderedMap step in steps)
        {
            string op = (string)step["op"]!;
            List<string> keys = Keys(step["keys"]);
            IReadOnlyList<string> t = [];
            IReadOnlyList<string> u = [];
            switch (op)
            {
                case "client_sub":
                    registry.EnsureCapacity(keys, []);
                    registry.AddClientTouchline(keys);
                    t = keys;
                    break;
                case "client_unsub":
                    u = registry.RemoveClientTouchline(keys);
                    break;
                case "chain_acquire":
                    registry.EnsureCapacity(keys, []);
                    t = registry.Acquire(Holder(holders, step), keys);
                    break;
                case "chain_release":
                    u = registry.Release(Holder(holders, step), keys);
                    break;
                default:
                    Assert.Fail("unknown op " + op);
                    break;
            }

            var sent = (OrderedMap)step["expect_sent"]!;
            string where = name + " step " + index++ + " (" + op + ")";
            Assert.True(Set(sent["t"]).SetEquals(t), where + ": t");
            Assert.True(Set(sent["u"]).SetEquals(u), where + ": u");
            Assert.Equal(
                Keys(step["expect_client_delivered"]),
                named.Where(registry.Delivers).ToList());
        }
    }

    [Fact]
    public void TheLimitCountsAKeyHeldByTheClientAndAChainOnce()
    {
        var registry = new Subscriptions();
        object chain = new();
        List<string> client = [.. Enumerable.Range(0, 600).Select(i => "NFO|" + i)];
        List<string> mine = [.. Enumerable.Range(300, 600).Select(i => "NFO|" + i)];
        registry.AddClientTouchline(client);
        registry.EnsureCapacity(mine, []);
        registry.Acquire(chain, mine);

        List<string> more = [.. Enumerable.Range(900, 101).Select(i => "NFO|" + i)];
        Assert.Throws<SubscriptionLimitException>(() => registry.EnsureCapacity(more, []));
        registry.EnsureCapacity(more.Take(100), []);
    }

    [Fact]
    public void TheReplayIsTheSortedUnionOfEveryHolder()
    {
        var registry = new Subscriptions();
        registry.AddClientTouchline(["NFO|3", "NFO|1"]);
        registry.Acquire(new object(), ["NFO|2", "NFO|1"]);

        Assert.Equal(["""{"t":"t","k":"NFO|1#NFO|2#NFO|3"}"""], registry.Replay("TEST123"));
    }

    [Fact]
    public void DropForgetsAHolderWithoutReturningKeys()
    {
        var registry = new Subscriptions();
        object chain = new();
        registry.Acquire(chain, ["NFO|1", "NFO|2"]);

        registry.Drop(chain);

        Assert.Empty(registry.HeldBy(chain));
        Assert.False(registry.IsHeld("NFO|1"));
        Assert.Empty(registry.Replay("TEST123"));
    }

    private static object Holder(Dictionary<string, object> holders, OrderedMap step)
    {
        string name = (string)step["holder"]!;
        if (!holders.TryGetValue(name, out object? holder))
        {
            holder = new object();
            holders[name] = holder;
        }

        return holder;
    }

    private static List<string> Keys(object? value) => [.. ((IReadOnlyList<object?>)value!).Cast<string>()];

    private static HashSet<string> Set(object? value) => new(Keys(value), StringComparer.Ordinal);
}

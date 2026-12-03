// Read-only: option Greeks. First the pure functions (no login, no network), then, when you pass an
// option's trading symbol, the client's OptionGreeks for that option.
//
//   dotnet run --project examples/Greeks
//   dotnet run --project examples/Greeks -- YOUR_NFO_OPTION_SYMBOL
//
// The Greeks are estimates computed by the SDK, not exchange values; never the only basis for a risk
// decision. Nothing here places or changes an order.
using TradeSmartOnline.Sdk;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Greeks;
using TradeSmartOnline.Sdk.Params;

// A call on a future at 24000, strike 24000, 30 days, 6.5 % rate, 18 % volatility.
double years = 30 / 365.0;
Greeks model = OptionPricing.Black76(24000, 24000, years, OptionPricing.DefaultRate, 0.18, "CE");
Console.WriteLine($"Black-76: price {model.Price:F2} delta {model.Delta:F4} gamma {model.Gamma:F6} status {model.Status}");
Console.WriteLine($"  theta {model.Theta:F2}/day vega {model.Vega:F2}/vol point rho {model.Rho:F2}/rate point");

// The volatility that reproduces a traded price (null when none does).
double? iv = OptionPricing.ImpliedVolatility(310.5, 24000, 24000, years, OptionPricing.DefaultRate, "CE");
Console.WriteLine($"Implied volatility of 310.50: {iv:P2}");

// Everything from a traded price, with the expiry-day rules, a status and the tick size.
Greeks fromPrice = OptionPricing.GreeksFromPrice(
    310.5, 24000, 24000, years, OptionPricing.DefaultRate, "CE", "black76", dividendYield: 0, tickSize: 0.05);
Console.WriteLine($"From the price: {fromPrice.Status} iv {fromPrice.Iv:P2} delta {fromPrice.Delta:F4}");

if (args.Length == 0)
{
    Console.WriteLine("Pass an option's trading symbol for its live Greeks.");
    return 0;
}

// The live Greeks: the script master and at most two quotes (the option and its future).
await using var client = TradeSmart.FromEnv();
OptionGreeks live = await client.OptionGreeksAsync(Exchange.NFO, args[0], new OptionGreeksParams { Rate = 0.065 });
Console.WriteLine($"{live.OptionTradingsymbol}: {live.Status} iv {live.Iv:P2} delta {live.Delta:F4} theta {live.Theta:F2}");
Console.WriteLine($"  {live.Model} on {live.UnderlyingTradingsymbol} at {live.Forward} (same expiry: {live.SameExpiryFuture})");
Console.WriteLine($"  expiry {live.Expiry:yyyy-MM-dd HH:mm zzz}, {live.YearsToExpiry * 365:F2} days left");
return 0;

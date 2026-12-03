// Your own login flow: open the login page, then exchange the one-time code for a token.
//
//   dotnet run --project examples/Login
//
// Needs TRADESMART_CLIENT_ID, TRADESMART_APP_KEY and TRADESMART_SECRET_KEY in the environment. After the
// browser login, TradeSmart redirects to your app's Redirect URL with ?code=...; paste that code (or the
// whole address) here. A code works once. The login command (dnx TradeSmart.Tool login) saves a login
// that TradeSmart.FromEnv() reads, which is simpler for a daily login on your own machine.
using TradeSmartOnline.Sdk;

string? clientId = Environment.GetEnvironmentVariable("TRADESMART_CLIENT_ID");
if (string.IsNullOrWhiteSpace(clientId))
{
    Console.Error.WriteLine("Set TRADESMART_CLIENT_ID, TRADESMART_APP_KEY and TRADESMART_SECRET_KEY first.");
    return 2;
}

var options = new TradeSmartOptions
{
    AppKey = Environment.GetEnvironmentVariable("TRADESMART_APP_KEY"),
    SecretKey = Environment.GetEnvironmentVariable("TRADESMART_SECRET_KEY"),
};
using var client = new TradeSmart(clientId.Trim(), options);
Console.WriteLine("Open this address in a browser and log in:");
Console.WriteLine(client.LoginUrl());
Console.Write("Paste the code (or the whole redirect address): ");
string input = Console.ReadLine()?.Trim() ?? "";
string code = input;
if (Uri.TryCreate(input, UriKind.Absolute, out Uri? address))
{
    code = address.Query.TrimStart('?').Split('&')
        .Select(part => part.Split('=', 2))
        .Where(pair => pair.Length == 2 && pair[0] == "code")
        .Select(pair => Uri.UnescapeDataString(pair[1]))
        .FirstOrDefault() ?? "";
}

AccessToken token = await client.GenerateSessionAsync(code);
Console.WriteLine($"Logged in; the token expires at {token.ExpiresAt:yyyy-MM-dd HH:mm zzz}."); // the token itself is never shown
Console.WriteLine($"Profile: {(await client.ProfileAsync()).UserId}");
return 0;

using TradeSmartOnline.Sdk.Core.Calls;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Models;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk.Core.Endpoints;

/// <summary>The user read <c>UserDetails</c> (contract §2.3; Python <c>endpoints/user.py</c>).</summary>
internal static class UserEndpoints
{
    private const string UserDetailsName = "UserDetails";

    /// <summary><c>Profile()</c>: <c>uid</c> only.</summary>
    public static CallSpec<UserDetails> Profile(string uid, SdkLog log) => Reads.Read(
        UserDetailsName,
        Reads.Payload(("uid", uid)),
        Expect.Object,
        allowEmpty: false,
        Reads.Object(UserDetailsName, Reads.Context(log, UserDetailsName), UserDetails.Parse));
}

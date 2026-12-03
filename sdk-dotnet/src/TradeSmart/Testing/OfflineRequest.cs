namespace TradeSmartOnline.Sdk.Testing;

/// <summary>One REST call the offline broker received (contract §16 "Read access").</summary>
/// <param name="Endpoint">The endpoint, such as <c>PlaceOrder</c>.</param>
/// <param name="Payload">The decoded <c>jData</c> payload with secrets masked (contract §13); read-only.</param>
public sealed record OfflineRequest(string Endpoint, IReadOnlyDictionary<string, object?> Payload);

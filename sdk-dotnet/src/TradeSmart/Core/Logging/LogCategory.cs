namespace TradeSmartOnline.Sdk.Core.Logging;

/// <summary>The SDK's loggers (contract §13); <see cref="SdkLog"/> maps each to its category name.</summary>
internal enum LogCategory
{
    /// <summary><c>tradesmart</c>.</summary>
    Root,

    /// <summary><c>tradesmart.transport</c>.</summary>
    Transport,

    /// <summary><c>tradesmart.orders</c>.</summary>
    Orders,

    /// <summary><c>tradesmart.stream</c>.</summary>
    Stream,

    /// <summary><c>tradesmart.instruments</c>.</summary>
    Instruments,
}

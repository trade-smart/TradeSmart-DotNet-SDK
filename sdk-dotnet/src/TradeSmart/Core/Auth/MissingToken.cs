namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// Why a <c>FromEnv</c> client has no usable token (never secret), in three parts so the error of its first call keeps
/// the rules of contract §6.8: the login command at most once and the note at the very end.
/// </summary>
/// <param name="Problem">The reason.</param>
/// <param name="Tail"><c>; &lt;login hint&gt;</c>, or nothing when <paramref name="Problem"/> already names the login command.</param>
/// <param name="Note">The variable note or the sandbox-login pointer (with its leading space), or nothing.</param>
internal sealed record MissingToken(string Problem, string Tail, string Note);

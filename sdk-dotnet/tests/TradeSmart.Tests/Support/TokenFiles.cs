using System.Text;
using System.Text.Json.Nodes;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>Writes token files the way another SDK (or a hand edit) may leave them, for the reader's tests.</summary>
internal static class TokenFiles
{
    /// <summary>A synthetic client id.</summary>
    public const string ClientId = "SYNTH01";

    /// <summary>A synthetic access token.</summary>
    public const string Token = "synthetic-token-0001";

    /// <summary>
    /// Writes a JSON object with the given string fields (a <see langword="null"/> value leaves the key out) to
    /// <paramref name="path"/>, creating its folder; on a Unix host the file is made owner-only (mode 0600) so the
    /// reader's permission check passes.
    /// </summary>
    public static void WriteFields(string path, IReadOnlyDictionary<string, string?> fields)
    {
        var json = new JsonObject();
        foreach ((string key, string? value) in fields)
        {
            if (value is not null)
            {
                json[key] = value;
            }
        }

        WriteText(path, json.ToJsonString());
    }

    /// <summary>A complete login file with the given timestamps (and the synthetic client id and token).</summary>
    public static void WriteLogin(
        string path, string issuedAt, string expiresAt, string clientId = ClientId, string token = Token) =>
        WriteFields(path, new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["access_token"] = token,
            ["issued_at"] = issuedAt,
            ["expires_at"] = expiresAt,
        });

    /// <summary>Writes <paramref name="text"/> (UTF-8, no BOM) to <paramref name="path"/>, owner-only on Unix.</summary>
    public static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (!OperatingSystem.IsWindows())
        {
            System.IO.File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}

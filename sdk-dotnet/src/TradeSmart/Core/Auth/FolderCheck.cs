namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// What a save of the token file or the saved keys does about an existing folder that group or others can access, on
/// Linux and macOS (<see cref="TokenFile.WritePrivate"/>): the SDK's own default folder (<see cref="SdkFolder"/>) is
/// restricted to its owner, any other folder is left unchanged with a warning when group or others can write to it.
/// Each note is given once per check (the login command saves the token and the keys into the same folder).
/// </summary>
internal sealed class FolderCheck
{
    private readonly Action<string> _notice;
    private readonly HashSet<string> _given = new(StringComparer.Ordinal);

    /// <summary>A check for <paramref name="sdkFolder"/>, telling <paramref name="notice"/> what it found or did.</summary>
    /// <param name="sdkFolder">The default location's folder (absolute), or <see langword="null"/> when unknown.</param>
    /// <param name="notice">Receives each note (a full sentence, naming the folder's last segment only).</param>
    public FolderCheck(string? sdkFolder, Action<string> notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        SdkFolder = sdkFolder;
        _notice = notice;
    }

    /// <summary>The SDK's own folder: the default location's <c>tradesmart</c> folder; <see langword="null"/> when unknown.</summary>
    public string? SdkFolder { get; }

    /// <summary>Gives <paramref name="text"/> unless this check gave it already.</summary>
    /// <param name="text">The note.</param>
    public void Notice(string text)
    {
        lock (_given)
        {
            if (!_given.Add(text))
            {
                return;
            }
        }

        _notice(text);
    }
}

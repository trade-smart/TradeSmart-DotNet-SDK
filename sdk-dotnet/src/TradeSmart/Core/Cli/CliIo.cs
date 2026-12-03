using System.Net;
using TradeSmartOnline.Sdk.Core.Auth;

namespace TradeSmartOnline.Sdk.Core.Cli;

/// <summary>
/// Everything the login command takes from its surroundings, injected so that tests never touch the real process,
/// terminal, browser or network: the environment, the output, the prompts, the browser, the clock, the platform's file
/// rules, the client factory and the callback server. This is the seam only: the real console implementation lives in
/// the <c>TradeSmart.Tool</c> program, so nothing in this library writes to the console.
/// </summary>
internal abstract class CliIo
{
    /// <summary>How long the callback server waits for the redirect (contract §6.6 step 1).</summary>
    public static readonly TimeSpan DefaultCallbackTimeout = TimeSpan.FromSeconds(120);

    private FolderCheck? _folderCheck;

    /// <summary>The environment: variables, home folder, platform and current folder.</summary>
    public abstract IEnvironment Environment { get; }

    /// <summary>The normal output.</summary>
    public abstract TextWriter Out { get; }

    /// <summary>The warning and error output.</summary>
    public abstract TextWriter Error { get; }

    /// <summary>Whose file locations, permission rules and shell hints apply (the environment's by default).</summary>
    public virtual Platform Platform => Environment.Platform;

    /// <summary>The clock the token's issue time is read from.</summary>
    public virtual TimeProvider TimeProvider => TimeProvider.System;

    /// <summary>How long to wait for the redirect.</summary>
    public virtual TimeSpan CallbackTimeout => DefaultCallbackTimeout;

    /// <summary>Signalled when the user interrupts the command (Ctrl-C); the waits and the code exchange observe it.</summary>
    public virtual CancellationToken Cancellation => CancellationToken.None;

    /// <summary>
    /// Held while the token or the keys are written: an interrupt lets such a write finish, so no temp file holding a
    /// secret is left behind.
    /// </summary>
    public Lock SaveLock { get; } = new();

    /// <summary>
    /// The folder check of every save in this run (<see cref="TokenFile.FolderCheckFor"/>): its notes go to
    /// <see cref="Error"/>, each once per run.
    /// </summary>
    public FolderCheck FolderCheck => _folderCheck ??= TokenFile.FolderCheckFor(Environment, line => Error.WriteLine(line));

    /// <summary>Asks the user one question and reads one line.</summary>
    /// <param name="question">The prompt, shown without a newline.</param>
    /// <param name="echo"><see langword="false"/> for a secret: what is typed is not shown (when the input is a terminal).</param>
    /// <returns>The line, or <see langword="null"/> when the input has ended.</returns>
    /// <exception cref="OperationCanceledException">The user interrupted the prompt.</exception>
    public abstract string? Prompt(string question, bool echo);

    /// <summary>Opens <paramref name="url"/> in a browser.</summary>
    /// <param name="url">The login page.</param>
    /// <returns>Whether a browser was launched.</returns>
    public abstract bool OpenBrowser(Uri url);

    /// <summary>The client that builds the login URL and exchanges the code (tests point it at a loopback server).</summary>
    /// <param name="clientId">The client id.</param>
    /// <param name="options">The App Key and Secret key.</param>
    /// <returns>The client (disposed by the caller).</returns>
    public virtual TradeSmart CreateClient(string clientId, TradeSmartOptions options) =>
        new(clientId, options, null, Environment, TimeProvider, null);

    /// <summary>Starts the callback server on <paramref name="host"/>:<paramref name="port"/>.</summary>
    /// <param name="host">The address to bind.</param>
    /// <param name="port">The port to bind.</param>
    /// <returns>The listening server.</returns>
    /// <exception cref="System.Net.Sockets.SocketException">The address cannot be bound (a busy port).</exception>
    public virtual CallbackServer StartCallbackServer(IPAddress host, int port) => CallbackServer.Start(host, port);
}

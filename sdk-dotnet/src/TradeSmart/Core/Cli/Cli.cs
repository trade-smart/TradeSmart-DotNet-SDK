using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Cli;

/// <summary>
/// The login command <c>dnx TradeSmart.Tool [login|token-path|logout]</c> (contract §6.6-6.7): log in once a day and
/// save the token for <c>TradeSmart.FromEnv()</c>, shared with the other TradeSmart SDKs' login commands. It never
/// prints the access token, the secret key, the checksum or the login code.
/// </summary>
/// <remarks>Exit codes: <see cref="ExitOk"/> success, <see cref="ExitFailed"/> login failed or cancelled,
/// <see cref="ExitUsage"/> usage or configuration error.</remarks>
internal static class Cli
{
    /// <summary>How the command is run.</summary>
    public const string Prog = "dnx TradeSmart.Tool";

    /// <summary>Success.</summary>
    public const int ExitOk = 0;

    /// <summary>The login failed or was cancelled.</summary>
    public const int ExitFailed = 1;

    /// <summary>A usage or configuration error.</summary>
    public const int ExitUsage = 2;

    /// <summary>Runs the command line.</summary>
    /// <param name="args">The arguments after the program name.</param>
    /// <param name="io">The surroundings.</param>
    /// <returns>The exit code.</returns>
    public static int Run(IReadOnlyList<string> args, CliIo io)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(io);
        CliArgs parsed;
        try
        {
            parsed = CliArgs.Parse(args);
        }
        catch (CliUsageException e)
        {
            io.Error.WriteLine(Prog + ": error: " + e.Message);
            io.Error.WriteLine("Run `" + Prog + " --help` for the options.");
            return ExitUsage;
        }

        if (parsed.Command == CliArgs.Help)
        {
            io.Out.WriteLine(CliArgs.HelpText());
            return ExitOk;
        }

        try
        {
            EnvironmentChoice environment;
            try
            {
                environment = ChooseEnvironment(io, parsed);
            }
            catch (CliUsageException e)
            {
                // Every command, before anything is read, sent or removed.
                io.Error.WriteLine(e.Message);
                return ExitUsage;
            }

            switch (parsed.Command)
            {
                case "token-path":
                    return TokenPath(io, parsed, environment);
                case "logout":
                    return Logout(io, parsed, environment);
                default:
                    return Login.Run(io, parsed, environment);
            }
        }
        catch (OperationCanceledException)
        {
            io.Error.WriteLine("Cancelled.");
            return ExitFailed;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Only the type: a message or a stack could carry a value.
            io.Error.WriteLine("Unexpected error: " + e.GetType().Name);
            return ExitFailed;
        }
    }

    /// <summary>
    /// The command's environment: <c>--sandbox</c>, else <c>TRADESMART_ENVIRONMENT</c>, else production (contract §6.8). A
    /// bad variable, or <c>--sandbox</c> with <c>TRADESMART_ENVIRONMENT=production</c>, is a usage error. The choice also
    /// says whether the variable decided it and whether it is set at all (the notes and suffixes of contract §6.6, §6.8).
    /// </summary>
    private static EnvironmentChoice ChooseEnvironment(CliIo io, CliArgs args)
    {
        TradeSmartEnvironment? variable;
        try
        {
            variable = Environments.SelectedByVariable(io.Environment);
        }
        catch (ConfigurationException e)
        {
            throw new CliUsageException(e.Message);
        }

        if (args.Sandbox)
        {
            return variable == TradeSmartEnvironment.Production
                ? throw new CliUsageException("--sandbox conflicts with " + Environments.Variable + "=production; remove one")
                : new EnvironmentChoice(TradeSmartEnvironment.Sandbox, ByVariable: false, VariableSet: variable is not null);
        }

        return variable is { } named
            ? new EnvironmentChoice(named, ByVariable: true, VariableSet: true)
            : new EnvironmentChoice(TradeSmartEnvironment.Production, ByVariable: false, VariableSet: false);
    }

    private static int TokenPath(CliIo io, CliArgs args, EnvironmentChoice choice)
    {
        if (choice.Note is { } note)
        {
            io.Error.WriteLine(note); // stdout stays the bare path
        }

        try
        {
            io.Out.WriteLine(Login.TokenFilePath(io, args.TokenFile, choice.Environment));
            return ExitOk;
        }
        catch (CliUsageException e)
        {
            io.Error.WriteLine(e.Message);
            return ExitUsage;
        }
    }

    // ---- logout -------------------------------------------------------------------------------------------

    private static int Logout(CliIo io, CliArgs args, EnvironmentChoice choice)
    {
        TradeSmartEnvironment environment = choice.Environment;
        if (choice.Note is { } note)
        {
            io.Error.WriteLine(note);
        }

        string path;
        try
        {
            path = Login.TokenFilePath(io, args.TokenFile, environment);
        }
        catch (CliUsageException e)
        {
            io.Error.WriteLine(e.Message);
            return ExitUsage;
        }

        // Never remove the other environment's login (contract §6.8); nothing is removed, keys included.
        string? refusal = TokenFile.RefuseLogout(
            path, environment, io.Platform, Login.PathArg(path, io.Platform), choice.VariableSet);
        if (refusal is not null)
        {
            io.Error.WriteLine(refusal);
            return ExitFailed;
        }

        int status = RemoveLogin(io, path);
        if (args.ForgetKeys)
        {
            string keysPath = KeyFile.PathFor(path, environment);
            string? clientId = args.ClientId is null ? null : Whitespace.Strip(args.ClientId); // blank: refused
            string? problem = clientId is null ? null : Login.OtherEnvironmentKeys(keysPath, environment);
            if (problem is not null)
            {
                // Forgetting one id would rewrite that file under this name.
                io.Error.WriteLine("Cannot forget the keys of " + clientId + ": " + problem);
                return ExitFailed;
            }

            status = Math.Max(status, ForgetKeys(io, keysPath, clientId, Login.ForgetCommand(io, path, environment)));
        }

        return status;
    }

    /// <summary>Deletes the token file and says so.</summary>
    private static int RemoveLogin(CliIo io, string path)
    {
        bool removed;
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is null && Directory.Exists(path))
            {
                throw new IOException("a folder");
            }

            removed = info.Exists || info.LinkTarget is not null;
            if (removed)
            {
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            io.Error.WriteLine("Could not remove the saved login at " + path + " (" + Login.Reason(e, path) + ").");
            return ExitFailed;
        }

        io.Out.WriteLine(removed ? "Removed the saved login at " + path + "." : "No saved login at " + path + ".");
        return ExitOk;
    }

    /// <summary>Removes the saved keys of <paramref name="clientId"/>, or the whole file when <see langword="null"/>.</summary>
    private static int ForgetKeys(CliIo io, string keysPath, string? clientId, PrintedCommand forgetCommand)
    {
        if (clientId is not null)
        {
            bool forgotten;
            lock (io.SaveLock) // a rewrite's temp file holds the other keys: an interrupt waits for it
            {
                try
                {
                    forgotten = KeyFile.Forget(keysPath, clientId, io.Platform, io.FolderCheck);
                }
                catch (KeyFileException e)
                {
                    io.Error.WriteLine(
                        "Cannot forget the keys of " + clientId + ": " + e.Message + ". Run "
                        + forgetCommand.Backticked(null, io.Platform)
                        + " (without --client-id) to remove the whole file.");
                    return ExitFailed;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    io.Error.WriteLine(
                        "Could not update the saved keys at " + keysPath + " (" + Login.Reason(e, keysPath) + ").");
                    return ExitFailed;
                }
            }

            io.Out.WriteLine(
                forgotten
                    ? "Forgot the saved keys for " + clientId + " in " + keysPath + "."
                    : "No saved keys for " + clientId + " in " + keysPath + ".");
            return ExitOk;
        }

        IReadOnlyList<string>? ids;
        try
        {
            ids = KeyFile.ClientIds(keysPath, io.Platform);
        }
        catch (KeyFileException)
        {
            ids = null; // unusable: removed below without reading or showing it
        }

        bool removed;
        try
        {
            removed = KeyFile.Delete(keysPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            io.Error.WriteLine("Could not remove the saved keys at " + keysPath + " (" + Login.Reason(e, keysPath) + ").");
            return ExitFailed;
        }

        if (!removed)
        {
            io.Out.WriteLine("No saved keys at " + keysPath + ".");
        }
        else if (ids is null)
        {
            io.Out.WriteLine("Removed the unreadable saved keys file " + keysPath + ".");
        }
        else
        {
            io.Out.WriteLine(
                "Forgot the saved keys of every client id (" + string.Join(", ", ids) + "): removed " + keysPath + ".");
        }

        return ExitOk;
    }
}

using TradeSmartOnline.Sdk.Core.Cli;

namespace TradeSmartOnline.Sdk.Tool;

/// <summary>
/// <c>dnx TradeSmart.Tool [login|token-path|logout]</c> (installed: <c>tradesmart ...</c>): wires the real console,
/// environment and browser into the login command and returns its exit code.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        var io = new ConsoleCliIo();
        int finished = 0;

        // Ctrl-C: "Cancelled." and exit code 1, as an interrupted prompt. A write of the token or the keys in progress
        // (CliIo.SaveLock) is let finish first, so no temp file holding a secret is left behind.
        // A real Ctrl-C always ends here: this handler waits for SaveLock and calls Environment.Exit, even while a
        // prompt blocks in Console.ReadKey. ConsoleCliIo leaves CliIo.Cancellation unset; that token, and the
        // "Cancelled." that Cli.Run prints for an OperationCanceledException, are the seam the tests drive.
        Console.CancelKeyPress += (_, e) =>
        {
            if (Volatile.Read(ref finished) != 0)
            {
                return;
            }

            e.Cancel = true;
            lock (io.SaveLock)
            {
                Console.Error.WriteLine();
                Console.Error.WriteLine("Cancelled.");
                Console.Error.Flush();
                Environment.Exit(Cli.ExitFailed);
            }
        };

        int status = Cli.Run(args, io);
        Volatile.Write(ref finished, 1);
        return status;
    }
}

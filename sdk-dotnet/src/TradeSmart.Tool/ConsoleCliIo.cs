using System.Text;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Cli;

namespace TradeSmartOnline.Sdk.Tool;

/// <summary>
/// The real surroundings of the login command: this process's environment, the console's output and error streams,
/// the terminal for prompts (a secret is read key by key without echo) and the system browser.
/// </summary>
internal sealed class ConsoleCliIo : CliIo
{
    private bool _warned;

    /// <inheritdoc/>
    public override IEnvironment Environment { get; } = new ProcessEnvironment();

    /// <inheritdoc/>
    public override TextWriter Out => Console.Out;

    /// <inheritdoc/>
    public override TextWriter Error => Console.Error;

    /// <summary>
    /// Asks on the terminal; a secret is read with <see cref="Console.ReadKey(bool)"/> without echo. When the input is
    /// not a terminal, a plain line is read, after one warning that a secret typed there is shown.
    /// </summary>
    /// <param name="question">The prompt.</param>
    /// <param name="echo"><see langword="false"/> for a secret.</param>
    /// <returns>The answer, or <see langword="null"/> when the input has ended.</returns>
    public override string? Prompt(string question, bool echo)
    {
        if (Console.IsInputRedirected)
        {
            if (!echo && !_warned)
            {
                _warned = true;
                Console.Error.WriteLine("Warning: this input is not a terminal, so what you type is not hidden.");
            }

            Console.Out.Write(question);
            Console.Out.Flush();
            return Console.In.ReadLine();
        }

        Console.Out.Write(question);
        Console.Out.Flush();
        return echo ? Console.ReadLine() : ReadHidden();
    }

    /// <inheritdoc/>
    public override bool OpenBrowser(Uri url) => BrowserOpener.Open(url);

    /// <summary>One line typed without echo; Ctrl-D or Ctrl-Z on an empty line ends the input.</summary>
    private static string? ReadHidden()
    {
        var text = new StringBuilder();
        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Out.WriteLine();
                return text.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0)
                {
                    text.Length--;
                }

                continue;
            }

            if (key.Modifiers.HasFlag(ConsoleModifiers.Control) && key.Key is ConsoleKey.D or ConsoleKey.Z)
            {
                if (text.Length == 0)
                {
                    Console.Out.WriteLine();
                    return null;
                }

                continue;
            }

            if (key.KeyChar != '\0' && !char.IsControl(key.KeyChar))
            {
                text.Append(key.KeyChar);
            }
        }
    }
}

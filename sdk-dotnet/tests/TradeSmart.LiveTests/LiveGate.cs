using System.Reflection;
using Xunit.Sdk;
using Xunit.v3;

namespace TradeSmartOnline.Sdk.LiveTests;

/// <summary>
/// Decides whether a live test runs: skipped (with the reason) unless <c>TRADESMART_LIVE_TESTS=1</c>, and, once opted
/// in, refused (failed) when tests could run in parallel: the assembly must disable test parallelization, the command
/// line must not turn it back on, and no other live test may be running at the same moment. Every live test starts with
/// <c>using var gate = LiveGate.Enter();</c>.
/// </summary>
public static class LiveGate
{
    /// <summary>The opt-in variable; the suite runs only when it is exactly <c>1</c>.</summary>
    public const string OptIn = "TRADESMART_LIVE_TESTS";

    private static int _running;

    /// <summary>Why the suite is skipped, or <see langword="null"/> when the owner opted in.</summary>
    public static string? SkipReason(Func<string, string?> environment) =>
        environment(OptIn) == "1" ? null : OptIn + " is not 1: the read-only live suite is opt-in";

    /// <summary>Why an opted-in run must not go ahead, or <see langword="null"/> when it may.</summary>
    /// <param name="parallelizationDisabled">Whether the assembly disables test parallelization.</param>
    /// <param name="commandLine">The test process's arguments.</param>
    /// <param name="alreadyRunning">How many live tests were running when this one started.</param>
    public static string? Refusal(bool parallelizationDisabled, IReadOnlyList<string> commandLine, int alreadyRunning)
    {
        const string Serial = "the live suite runs serially and refuses parallel execution";
        if (!parallelizationDisabled)
        {
            return Serial + ": the assembly must disable test parallelization";
        }

        for (int i = 0; i < commandLine.Count; i++)
        {
            string argument = commandLine[i];
            string? value = argument.StartsWith("--parallel=", StringComparison.OrdinalIgnoreCase)
                ? argument["--parallel=".Length..]
                : argument.Equals("--parallel", StringComparison.OrdinalIgnoreCase) || argument.Equals("-parallel", StringComparison.OrdinalIgnoreCase)
                    ? (i + 1 < commandLine.Count ? commandLine[i + 1] : "")
                    : null;
            if (value is not null && !value.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return Serial + ": drop the --parallel option";
            }
        }

        return alreadyRunning > 0 ? Serial + ": another live test is running at the same time" : null;
    }

    /// <summary>
    /// Skips the calling test unless the owner opted in, then refuses a parallel run; the returned scope marks the
    /// test as running until it is disposed.
    /// </summary>
    public static IDisposable Enter()
    {
        string? skip = SkipReason(Environment.GetEnvironmentVariable);
        if (skip is not null)
        {
            Assert.Skip(skip);
        }

        int before = Interlocked.Increment(ref _running) - 1;
        var scope = new Scope();
        string? refusal = Refusal(ParallelizationDisabled(typeof(LiveGate).Assembly), Environment.GetCommandLineArgs(), before);
        if (refusal is not null)
        {
            scope.Dispose();
            throw new InvalidOperationException(refusal);
        }

        return scope;
    }

    /// <summary>Whether <paramref name="assembly"/> carries <c>[assembly: Parallelization(Mode = ParallelMode.None)]</c>.</summary>
    public static bool ParallelizationDisabled(Assembly assembly) =>
        assembly.GetCustomAttribute<ParallelizationAttribute>()?.GetMode() == ParallelMode.None;

    private sealed class Scope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}

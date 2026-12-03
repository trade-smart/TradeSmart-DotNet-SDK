namespace TradeSmartOnline.Sdk.LiveDriver;

/// <summary>
/// The live-order driver's entry point: <see cref="Driver.Launch"/> on this process's environment with the real
/// builder (<see cref="Driver.BuildFromEnvironment"/>). <see cref="Driver.Run"/> checks the nonce and both order
/// opt-ins before the builder is called, so without them nothing is built and nothing is sent (exit status 2).
/// </summary>
internal static class Program
{
    private static int Main()
    {
        return Driver.Launch(Driver.ProcessVariables(), Driver.BuildFromEnvironment);
    }
}

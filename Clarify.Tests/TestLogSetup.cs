using System.IO;
using System.Runtime.CompilerServices;
using Clarify.Windows.Services;

namespace Clarify.Windows.Tests;

internal static class TestLogSetup
{
    // Runs as soon as the test assembly loads, before any test logs anything.
#pragma warning disable CA2255
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void SendLogsToTemp() =>
        Logger.LogDirectory = Path.Combine(Path.GetTempPath(), "clarify-test-logs");
}

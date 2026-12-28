using System.Diagnostics;

namespace CSharpFar.App.History;

internal static class HistoryPersistenceDiagnostics
{
    public static void Report(string store, string operation, Exception error) =>
        Trace.TraceError($"History {store} {operation} failed ({error.GetType().Name}).");
}

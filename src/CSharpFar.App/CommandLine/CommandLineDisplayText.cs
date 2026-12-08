namespace CSharpFar.App.CommandLine;

internal static class CommandLineDisplayText
{
    public static string Format(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', '↩');
}

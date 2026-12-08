using System.Text;

namespace CSharpFar.Shell;

internal sealed class TemporaryCmdScript : IDisposable
{
    private readonly DirectoryInfo _directory;
    public string Path { get; }

    private TemporaryCmdScript(DirectoryInfo directory)
    {
        _directory = directory;
        Path = System.IO.Path.Combine(directory.FullName, "script.cmd");
    }

    public static TemporaryCmdScript Create(string command)
    {
        // Use the active console code page, rejecting text that cannot round-trip.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(global::System.Console.InputEncoding.CodePage,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        byte[] bytes = encoding.GetBytes(command.ReplaceLineEndings("\r\n"));
        var script = new TemporaryCmdScript(Directory.CreateTempSubdirectory("csharpfar-"));
        try
        {
            using var stream = new FileStream(script.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes);
            return script;
        }
        catch
        {
            script.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try { _directory.Delete(recursive: true); }
        catch (IOException ex) { global::System.Console.Error.WriteLine(ex.Message); }
        catch (UnauthorizedAccessException ex) { global::System.Console.Error.WriteLine(ex.Message); }
    }
}

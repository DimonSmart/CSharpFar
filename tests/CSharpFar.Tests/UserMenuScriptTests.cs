using CSharpFar.App.Dialogs;
using CSharpFar.App.Editor;
using CSharpFar.App.UserMenu;
using CSharpFar.Core.Abstractions;
using CSharpFar.Core.Models;
using CSharpFar.Shell;
using Xunit;

namespace CSharpFar.Tests;

public sealed class UserMenuScriptTests
{
    [Theory]
    [InlineData("powershell")]
    [InlineData("future-shell")]
    [InlineData(null)]
    public void GlobalAndLocalMenuPreserveScript(string? shell)
    {
        var dir = Directory.CreateTempSubdirectory("csharpfar-test-");
        try
        {
            const string script = "  cd sub\r\n\r\n  echo hello\n";
            var item = new UserMenuItem { Title = "Script", Command = script, Shell = shell };
            var store = new UserMenuStore(dir.FullName);
            store.Save([item]);
            var global = Assert.Single(new UserMenuStore(dir.FullName).Items);
            string localPath = Path.Combine(dir.FullName, ".csharpfar-menu.json");
            UserMenuFile.WriteSafely(localPath, [item]);
            var local = Assert.Single(UserMenuFile.ReadOrNull(localPath)!);
            Assert.True(UserMenuEditorDialog.SameItem(item, global));
            Assert.True(UserMenuEditorDialog.SameItem(item, local));
            Assert.Contains("4 lines", UserMenuItemRules.DisplayText(item));
            Assert.DoesNotContain('\n', UserMenuItemRules.DisplayText(item));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ExplicitProfileOverridesPrefixAndChoosesDialect()
    {
        var parser = new ShellInvocationParser(ShellComposition.CreateRegistry());
        Assert.Null(parser.ResolveProfile("echo hello", null));
        Assert.Equal("powershell", parser.ResolveProfile("pwsh: echo hello", null)!.Id);
        Assert.Equal("bash", parser.ResolveProfile("pwsh: echo hello", "bash")!.Id);
        Assert.Throws<ArgumentException>(() => parser.ResolveProfile("echo", "unknown"));
        Assert.Equal(InputShellDialect.PowerShell,
            CommandTemplateRenderer.Dialect(parser.ResolveProfile("echo", "powershell"), PlatformKind.Linux));
        Assert.Equal(InputShellDialect.Unix,
            CommandTemplateRenderer.Dialect(parser.ResolveProfile("echo", "bash"), PlatformKind.Windows));
    }

    [Fact]
    public void ParametersAcrossLinesUseOneValueAndSelectedDialect()
    {
        var template = CommandTemplateParser.Parse("echo {input:Name}\r\n echo {input:Name}");
        Assert.Single(template.Parameters);
        var profile = new ShellInvocationParser(ShellComposition.CreateRegistry())
            .ResolveProfile(template.Original, "powershell");
        CommandTemplateRenderer.ValidatePlacement(template, PlatformKind.Linux, profile);
        Assert.Equal("echo 'O''Brien'\r\n echo 'O''Brien'",
            CommandTemplateRenderer.Expand(template, new Dictionary<string, string> { ["Name"] = "O'Brien" },
                text => text, CommandTemplateRenderer.Dialect(profile, PlatformKind.Linux)));
    }

    [Fact]
    public void FormEditorPreservesLineEndingsAndSupportsUndoRedo()
    {
        const string original = "first\r\n  second\n";
        var model = new EditorFormTextModel(original);
        Assert.Equal(original, model.Text);
        Assert.Equal(3, model.LineCount);
        model.HandleKey(new ConsoleKeyInfo('x', ConsoleKey.X, false, false, false), 6);
        Assert.Equal(original + "x", model.Text);
        model.HandleKey(new ConsoleKeyInfo('\0', ConsoleKey.Z, false, false, true), 6);
        Assert.Equal(original, model.Text);
        model.HandleKey(new ConsoleKeyInfo('\0', ConsoleKey.Y, false, false, true), 6);
        Assert.Equal(original + "x", model.Text);
    }

    [Theory]
    [InlineData("sh")]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("powershell")]
    [InlineData("cmd")]
    public void RealShellRetainsVariablesAndDirectoryBetweenLines(string shell)
    {
        var registry = ShellComposition.CreateRegistry();
        Assert.True(registry.TryGetById(shell, out var profile));
        var platform = OperatingSystem.IsWindows() ? PlatformKind.Windows :
            OperatingSystem.IsMacOS() ? PlatformKind.MacOs : PlatformKind.Linux;
        if (!profile.Supports(platform)) return;
        var dir = Directory.CreateTempSubdirectory("csharpfar-test-");
        try
        {
            if (shell != "cmd")
            {
                string executable;
                try { executable = profile.CommandLineBuilder.CreateStartInfo("echo hello", dir.FullName).FileName; }
                catch (FileNotFoundException) { return; }
                if (!File.Exists(executable) && ExecutableResolver.FindOnPath([executable]) is null) return;
            }

            Directory.CreateDirectory(Path.Combine(dir.FullName, "sub"));
            string script = shell switch
            {
                "powershell" => "$value = 'retained'\nSet-Location sub\nSet-Content -Path result.txt -Value $value",
                "cmd" => "@echo off\r\nset CSHARPFAR_TEST_VALUE=retained\r\ncd sub\r\n>result.txt echo %CSHARPFAR_TEST_VALUE%",
                _ => "value=retained\ncd sub\nprintf '%s' \"$value\" > result.txt",
            };
            var service = new ShellService(profile.CommandLineBuilder, registry);
            service.Execute(new ShellInvocation(shell, script), dir.FullName);
            Assert.Equal("retained", File.ReadAllText(Path.Combine(dir.FullName, "sub", "result.txt")).Trim());
            Assert.False(File.Exists(Path.Combine(dir.FullName, "result.txt")));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void CmdBatchFileIsRemovedOnDispose()
    {
        var script = TemporaryCmdScript.Create("echo first\n echo second");
        string path = script.Path;
        try
        {
            Assert.True(File.Exists(path));
            Assert.Equal("echo first\r\n echo second", File.ReadAllText(path));
        }
        finally { script.Dispose(); }
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }
}

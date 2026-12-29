using Microsoft.CodeAnalysis.Scripting;
using UndertaleModLib.Scripting;
using UndertaleModLib.Util;
using Xunit;

namespace UndertaleModLibTests;

public class ScriptLintTest
{
    [Fact]
    public void ValidScriptIsCompiledWithoutExecutingItsBody()
    {
        string directory = Directory.CreateTempSubdirectory("mew-lint-").FullName;
        try
        {
            string marker = Path.Combine(directory, "executed.txt");
            string literal = "@\"" + marker.Replace("\"", "\"\"") + "\"";
            string source = "System.IO.File.WriteAllText(" + literal + ", \"executed\"); throw new System.Exception();";
            Assert.Empty(ScriptingUtil.CompileScriptErrors(source, ScriptingUtil.CreateDefaultScriptOptions(), typeof(IScriptInterface)));
            Assert.False(File.Exists(marker));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void InvalidScriptReturnsCompilationErrors()
    {
        var errors = ScriptingUtil.CompileScriptErrors("int value = ;", ScriptOptions.Default, typeof(IScriptInterface));
        Assert.NotEmpty(errors);
        Assert.Contains(errors, error => error.Contains("CS1525"));
    }
}

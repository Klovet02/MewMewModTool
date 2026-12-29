using System.Linq;
using Underanalyzer.Decompiler;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class ParameterRenameIntegrityTest
{
    [Fact]
    public void DeclarationOnlyRenameWarnsOnFormerBoundReferences()
    {
        const string previous = "function trace(arg0 = \"\") { show_debug_message(arg0); return arg0; }";
        const string current = "function trace(_string = \"\") { show_debug_message(arg0); return arg0; }";
        var references = Mewsrc.find_abandoned_parameter_references(previous, current);
        Assert.Equal(2, references.Count);
        Assert.All(references, reference =>
        {
            Assert.Equal("arg0", reference.Name);
            Assert.Equal("arg0", current.Substring(reference.Offset, reference.Name.Length));
        });
        Assert.Equal(current.IndexOf("arg0"), references[0].Offset);
        Assert.Equal(current.LastIndexOf("arg0"), references[1].Offset);
    }

    [Theory]
    [InlineData("function trace(_string) { return _string; }")]
    [InlineData("function trace(_string) { return self.arg0; }")]
    [InlineData("function trace(_string) { return object.arg0; }")]
    [InlineData("function trace(_string) { return { arg0: 1 }; }")]
    [InlineData("function trace(_string) { /* arg0 */ return \"arg0\"; }")]
    [InlineData("function trace(_string) { var arg0 = 1; return arg0; }")]
    [InlineData("function trace(_string) { var a = 0,\n arg0 = 1; return arg0; }")]
    [InlineData("function trace(_string) { var\narg0 = 1; return arg0; }")]
    [InlineData("function trace(_string) { return _string; } function other() { return arg0; }")]
    [InlineData("function trace(_string) { return arg0; } function trace(other) { return arg0; }")]
    [InlineData("function trace(_string) { function nested() { return arg0; } return _string; }")]
    [InlineData("function trace(_string) { with (all) { return arg0; } }")]
    [InlineData("#macro example arg0\nfunction trace(_string) { return arg0; }")]
    [InlineData("function trace(_string, other) { return arg0; }")]
    public void DoesNotGuessAtUncertainOrUnrelatedBindings(string current)
    {
        Assert.Empty(Mewsrc.find_abandoned_parameter_references("function trace(arg0) { return arg0; }", current));
        Assert.Empty(Mewsrc.find_abandoned_parameter_references(null, current));
        Assert.Empty(Mewsrc.find_abandoned_parameter_references(current, current));
    }

    [Fact]
    public void TracksNamedFunctionDespiteOtherEditsAndPartialRename()
    {
        const string previous = "function trace(arg0) { show_debug_message(arg0); return arg0; }";
        const string current = "function unrelated() { with (all) { return arg0; } } function trace(_string) { show_debug_message(_string); var result = arg0; return result; }";
        var reference = Assert.Single(Mewsrc.find_abandoned_parameter_references(previous, current));
        Assert.Equal(current.LastIndexOf("arg0"), reference.Offset);
    }

    [Fact]
    public void DeclarationOnlyRenameCompilesUnboundArgAsInstanceVariable()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var method = data.Strings.MakeString("method");
        data.Functions.Add(new UndertaleFunction { Name = method, NameStringID = data.Strings.IndexOf(method) });
        var root = new UndertaleCode { Name = data.Strings.MakeString("gml_GlobalScript_trace") };
        data.Code.Add(root);
        data.GlobalInitScripts.Add(new UndertaleGlobalInit { Code = root });
        var compiler = new CompileGroup(data);
        void compile(string source)
        {
            compiler.QueueCodeReplace(root, source, true);
            var result = compiler.Compile();
            Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        }
        compile("function trace(arg0) { return arg0; }");
        Assert.DoesNotContain(root.Instructions, i => i.ValueVariable?.Name?.Content == "arg0" && i.ValueVariable.InstanceType == UndertaleInstruction.InstanceType.Self);
        compile("function trace(_string) { return arg0; }");
        Assert.Contains(root.Instructions, i => i.ValueVariable?.Name?.Content == "arg0" && i.ValueVariable.InstanceType == UndertaleInstruction.InstanceType.Self);
        string raw = new DecompileContext(new GlobalDecompileContext(data), root, data.ToolInfo.DecompilerSettings).DecompileToString();
        Assert.Contains("self.arg0", raw);
        compile("function trace(_string) { return _string; }");
        Assert.DoesNotContain(root.Instructions, i => i.ValueVariable?.Name?.Content == "arg0" && i.ValueVariable.InstanceType == UndertaleInstruction.InstanceType.Self);
    }
}

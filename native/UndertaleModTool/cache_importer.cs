using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using UndertaleModTool;
using UndertaleModLib.Scripting;

public static class NativeImporterScriptCache
{
    private sealed class Entry
    {
        internal string Source;
        internal ScriptOptions BaseOptions;
        internal Type GlobalsType;
        internal ScriptRunner<object> Runner;
    }

    private static readonly ConditionalWeakTable<MainWindow, Dictionary<string, Entry>> Cache = new();
    private static readonly AsyncLocal<string> RequestedPath = new();
    private static readonly AsyncLocal<(string Script, string[] Files, string Folder)?> DroppedImport = new();
    private static readonly string[] ImporterNames =
    {
        "ImportGraphics.csx", "ImportSingleSound.csx", "ImportSounds.csx", "ImportShaders.csx", "ImportFonts.csx", "ImportGML.csx", "ImportRooms.csx"
    };
    public static string[] get_dropped_files(string scriptName)
    {
        var drop = DroppedImport.Value;
        return drop.HasValue && string.Equals(drop.Value.Script, scriptName, StringComparison.OrdinalIgnoreCase)
            ? (string[])drop.Value.Files?.Clone() : null;
    }

    public static string get_dropped_folder(string scriptName)
    {
        var drop = DroppedImport.Value;
        return drop.HasValue && string.Equals(drop.Value.Script, scriptName, StringComparison.OrdinalIgnoreCase)
            ? drop.Value.Folder : null;
    }

    internal static async Task run_async(MainWindow main, string path, string[] droppedFiles = null, string droppedFolder = null)
    {
        string previous = RequestedPath.Value;
        var previousDrop = DroppedImport.Value;
        RequestedPath.Value = is_candidate(path) ? Path.GetFullPath(path) : null;
        DroppedImport.Value = RequestedPath.Value == null || (droppedFiles == null && droppedFolder == null) ? null :
            (Path.GetFileName(path), (string[])droppedFiles?.Clone(), droppedFolder);
        try
        {
            await main.RunScript(path);
        }
        finally
        {
            RequestedPath.Value = previous;
            DroppedImport.Value = previousDrop;
        }
    }

    internal static void prewarm(MainWindow main)
    {
        try
        {
            if (main == null || main.scriptSetupTask is not Task setup)
                return;

            setup.GetAwaiter().GetResult();
            if (main.scriptOptions is not ScriptOptions baseOptions)
                return;

            int cached = 0;
            foreach (string name in ImporterNames)
            {
                try
                {
                    string path = Path.GetFullPath(Path.Combine(Program.GetExecutableDirectory(),
                        "Scripts", "Resource Importers", name));
                    if (!File.Exists(path))
                        continue;
                    string source = $"#line 1 \"{path}\"\n" + File.ReadAllText(path, Encoding.UTF8);
                    var options = baseOptions.WithFilePath(path).WithFileEncoding(Encoding.UTF8);
                    if (get_or_compile(main, path, source, options, baseOptions, typeof(IScriptInterface),
                        CancellationToken.None) != null)
                        cached++;
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(prewarm) + ": " + name + ": ", ex);
                }
            }
            System.Diagnostics.Debug.WriteLine($"{nameof(NativeImporterScriptCache)}: {cached}/{ImporterNames.Length}");
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(prewarm) + ": ", ex);
        }
    }

    private static bool is_candidate(string path)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            !ImporterNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            return false;
        string directory = Path.GetDirectoryName(Path.GetFullPath(path));
        string installed = Path.GetFullPath(Path.Combine(Program.GetExecutableDirectory(), "Scripts", "Resource Importers"));
        return string.Equals(directory, installed, StringComparison.OrdinalIgnoreCase);
    }

    private static bool can_reuse(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source,
            new CSharpParseOptions(kind: SourceCodeKind.Script)).GetRoot();
        if (root.DescendantTrivia(descendIntoTrivia: true).Any(trivia =>
            trivia.GetStructure() is LoadDirectiveTriviaSyntax or ReferenceDirectiveTriviaSyntax))
            return false;
        return !root.DescendantTokens(descendIntoTrivia: true).Any(token =>
            token.IsKind(SyntaxKind.StaticKeyword) &&
            token.Parent is not (UsingDirectiveSyntax or ClassDeclarationSyntax or MethodDeclarationSyntax or LocalFunctionStatementSyntax));
    }

    internal static Task<object> evaluate_async(string source, ScriptOptions options, object globals,
        Type globalsType, CancellationToken cancellationToken = default)
    {
        if (!is_candidate(options?.FilePath) || globals is not MainWindow main ||
            main.scriptOptions is not ScriptOptions baseOptions)
            return CSharpScript.EvaluateAsync(source, options, globals, globalsType, cancellationToken);

        string path = Path.GetFullPath(options.FilePath);
        if (RequestedPath.Value != null &&
            !string.Equals(RequestedPath.Value, path, StringComparison.OrdinalIgnoreCase))
            return CSharpScript.EvaluateAsync(source, options, globals, globalsType, cancellationToken);

        var runner = get_or_compile(main, path, source, options, baseOptions, globalsType, cancellationToken);
        return runner == null
            ? CSharpScript.EvaluateAsync(source, options, globals, globalsType, cancellationToken)
            : runner(globals, cancellationToken);
    }

    private static ScriptRunner<object> get_or_compile(MainWindow main, string path, string source,
        ScriptOptions options, ScriptOptions baseOptions, Type globalsType, CancellationToken cancellationToken)
    {
        var entries = Cache.GetOrCreateValue(main);
        lock (entries)
        {
            if (entries.TryGetValue(path, out Entry entry) &&
                string.Equals(entry.Source, source, StringComparison.Ordinal) &&
                ReferenceEquals(entry.BaseOptions, baseOptions) && entry.GlobalsType == globalsType)
                return entry.Runner;

            entries.Remove(path);
            if (!can_reuse(source))
                return null;

            var runner = CSharpScript.Create<object>(source, options, globalsType)
                .CreateDelegate(cancellationToken);
            entries[path] = new Entry
            {
                Source = source,
                BaseOptions = baseOptions,
                GlobalsType = globalsType,
                Runner = runner
            };
            return runner;
        }
    }
}

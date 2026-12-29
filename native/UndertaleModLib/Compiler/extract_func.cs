using System;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib.Models;

namespace UndertaleModLib.Compiler;

public static class NativeExtractFunction
{
    public sealed record Result(CompileResult Compile, UndertaleScript Script, UndertaleCode Code);

    public static bool name_exists(UndertaleData data, string name)
    {
        if (data == null || string.IsNullOrEmpty(name))
            return false;
        return data.GameObjects?.Any(obj => obj != null && string.Equals(obj.Name?.Content, name, StringComparison.OrdinalIgnoreCase)) == true ||
            data.Scripts?.Any(script => script != null && string.Equals(script.Name?.Content, name, StringComparison.OrdinalIgnoreCase)) == true ||
            data.Functions?.Any(function => function?.Name?.Content is string value &&
                string.Equals(value.StartsWith("gml_Script_", StringComparison.Ordinal) ? value.Substring(11) : value,
                    name, StringComparison.OrdinalIgnoreCase)) == true ||
            data.Code?.Any(code => code?.Name?.Content is string value &&
                (string.Equals(value, "gml_GlobalScript_" + name, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(value, "gml_Script_" + name, StringComparison.OrdinalIgnoreCase))) == true;
    }

    public static Result execute(UndertaleData data, UndertaleCode current, string name,
        string function_source, string current_source, Action<Action> main_thread, Action verify_before_commit)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(main_thread);
        ArgumentNullException.ThrowIfNull(verify_before_commit);
        ResourceTransaction transaction = null;
        CompileGroup compiler = null;
        UndertaleScript new_script = null;
        UndertaleCode new_code = null;
        try
        {
            main_thread(() =>
            {
                verify_before_commit();
                if (current == null || current.ParentEntry != null || data.Code == null || !data.Code.Contains(current) ||
                    data.Scripts == null || data.Functions == null || data.Strings == null ||
                    (data.IsVersionAtLeast(2, 3) && data.GlobalInitScripts == null) ||
                    !Regex.IsMatch(name ?? string.Empty, @"\A[A-Za-z_][A-Za-z0-9_]*\z") || name_exists(data, name))
                    throw new InvalidOperationException("A project asset or function named '" + name + "' already exists.");
                Mewsrc.verify_protected_records(data, retain_unmodified_stale: true,
                    required_current_roots: new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal) { current.Name.Content });
                transaction = CompilerResourceTransaction.capture(data, new[] { current });
                new_script = new UndertaleScript { Name = data.Strings.MakeString(name) };
                new_code = UndertaleCode.CreateEmptyEntry(data, "gml_GlobalScript_" + name);
                new_script.Code = new_code;
                data.Scripts.Add(new_script);
                if (data.IsVersionAtLeast(2, 3))
                    data.GlobalInitScripts.Add(new UndertaleGlobalInit { Code = new_code });
                compiler = new CompileGroup(data) { MainThreadAction = main_thread };
            });
            compiler.QueueCodeReplace(new_code, function_source, true);
            compiler.QueueCodeReplace(current, current_source, true);
            var result = compiler.compile_transactional(transaction, () =>
            {
                if (!data.Code.Contains(current) || !data.Code.Contains(new_code) ||
                    !data.Scripts.Contains(new_script) || !ReferenceEquals(new_script.Code, new_code))
                    throw new InvalidOperationException("A function resource was replaced during compilation. Do not save this .win.");
                Mewsrc.verify_protected_records(data, retain_unmodified_stale: true);
                verify_before_commit();
            });
            return new Result(result, result.Successful ? new_script : null, result.Successful ? new_code : null);
        }
        catch (Exception error)
        {
            Exception failure = error;
            if (transaction != null)
                main_thread(() => failure = transaction.Rollback(error));
            if (ReferenceEquals(error, failure))
                throw;
            throw failure;
        }
    }
}

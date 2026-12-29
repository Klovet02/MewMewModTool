using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModLib.Compiler;

internal static class CompilerResourceTransaction
{
    internal static ResourceTransaction capture(UndertaleData data, IEnumerable<UndertaleCode> roots,
        ResourceTransaction transaction = null)
    {
        transaction ??= new ResourceTransaction();
        transaction.tool_info = data.ToolInfo;
        var globalFunctions = data.GlobalFunctions;
        var globalNames = globalFunctions?.GetFunctionNames().ToArray();
        var globalEntries = globalNames?.ToDictionary(name => name, name =>
        {
            globalFunctions.TryGetFunction(name, out var function);
            return function;
        }, StringComparer.Ordinal);
        transaction.Record(() =>
        {
            data.GlobalFunctions = globalFunctions;
            if (globalFunctions == null)
                return;
            foreach (string name in globalFunctions.GetFunctionNames().ToArray())
                if (globalFunctions.TryGetFunction(name, out var function) &&
                    (!globalEntries.TryGetValue(name, out var previous) || !ReferenceEquals(previous, function)))
                    globalFunctions.UndefineFunction(name, function);
            foreach (var entry in globalEntries)
                if (!globalFunctions.FunctionNameExists(entry.Key))
                    globalFunctions.DefineFunction(entry.Key, entry.Value);
        });
        var builtinList = data.BuiltinList;
        transaction.Record(() => data.BuiltinList = builtinList);

        transaction.RecordCount(data.Strings);
        transaction.RecordCount(data.Variables);
        if (data.Variables != null)
        {
            uint varCount1 = data.VarCount1;
            uint varCount2 = data.VarCount2;
            uint maxLocalVarCount = data.MaxLocalVarCount;
            bool differentVarCounts = data.DifferentVarCounts;
            transaction.Record(() =>
            {
                data.VarCount1 = varCount1;
                data.VarCount2 = varCount2;
                data.MaxLocalVarCount = maxLocalVarCount;
                data.DifferentVarCounts = differentVarCounts;
            });
        }

        transaction.RecordList(data.Functions);
        transaction.RecordList(data.Scripts);
        transaction.RecordList(data.Code);
        transaction.RecordList(data.GlobalInitScripts);
        if (data.GlobalInitScripts != null)
            foreach (var init in data.GlobalInitScripts)
                if (init != null)
                {
                    var code = init.Code;
                    transaction.Record(() => init.Code = code);
                }
        transaction.RecordList(data.CodeLocals);

        var affected = new HashSet<UndertaleCode>(ReferenceEqualityComparer.Instance);
        foreach (UndertaleCode root in roots)
            capture_code(root, affected, transaction);

        var names = affected.Select(code => code.Name?.Content)
            .Where(name => name != null).ToHashSet(StringComparer.Ordinal);
        if (data.Scripts != null)
            foreach (UndertaleScript script in data.Scripts)
                if (script != null && (affected.Contains(script.Code) || names.Contains(script.Name?.Content)))
                {
                    bool constructor = script.IsConstructor;
                    var code = script.Code;
                    transaction.Record(() =>
                    {
                        script.IsConstructor = constructor;
                        script.Code = code;
                    });
                }

        if (data.CodeLocals != null)
            foreach (UndertaleCodeLocals locals in data.CodeLocals)
                if (locals != null && names.Contains(locals.Name?.Content))
                    transaction.RecordList(locals.Locals);

        return transaction;
    }

    private static void capture_code(UndertaleCode code, HashSet<UndertaleCode> affected,
        ResourceTransaction transaction)
    {
        if (code == null || !affected.Add(code))
            return;
        var instructions = code.Instructions.ToArray();
        var childList = code.ChildEntries;
        var children = childList.ToArray();
        var parent = code.ParentEntry;
        bool weirdLocal = code.WeirdLocalFlag;
        uint length = code.Length;
        uint offset = code.Offset;
        uint locals = code.LocalsCount;
        ushort arguments = code.ArgumentsCount;

        transaction.Record(() =>
        {
            code.Instructions.Clear();
            code.Instructions.AddRange(instructions);
            code.ChildEntries = childList;
            code.ChildEntries.Clear();
            code.ChildEntries.AddRange(children);
            code.Length = length;
            code.Offset = offset;
            code.LocalsCount = locals;
            code.ArgumentsCount = arguments;
            code.ParentEntry = parent;
            code.WeirdLocalFlag = weirdLocal;
        });

        foreach (UndertaleCode child in children)
            capture_code(child, affected, transaction);
    }
}

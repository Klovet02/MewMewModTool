using System;
using System.Collections.Generic;
using System.Linq;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace UndertaleModTool;

internal static class FeatherDiagnosticScope
{
    internal static List<UndertaleCode> codes(UndertaleData data, FeatherResourceCache cache, UndertaleCode current, int scope)
    {
        if (data == null || current == null)
            return new List<UndertaleCode>();
        if (scope == 2)
            return data.Code.Where(code => code != null && code.ParentEntry == null).ToList();
        if (scope == 1)
        {
            string owner = cache.find_owner(data, current.Name?.Content);
            var obj = data.GameObjects?.FirstOrDefault(candidate => candidate?.Name?.Content == owner);
            if (obj != null)
                return FeatherObjectMembers.enumerate_event_code(obj).Select(item => item.Code).Distinct().ToList();
        }
        return new List<UndertaleCode> { current };
    }
}

using System;

namespace UndertaleModTool;

internal static class member_popup
{
    internal const string VariableLabel = "variable";

    internal static string definition_location(string ownerName, bool inherited)
    {
        if (string.IsNullOrWhiteSpace(ownerName))
            return string.Empty;
        return (inherited ? "Inherited from " : "Defined by ") + ownerName;
    }

    internal static string description(string signature, string ownerName, bool inherited)
    {
        string location = definition_location(ownerName, inherited);
        return string.IsNullOrEmpty(location)
            ? signature ?? string.Empty
            : (signature ?? string.Empty) + "\n" + location;
    }
}

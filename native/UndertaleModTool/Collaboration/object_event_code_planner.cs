using System;
using System.Globalization;

internal static class ObjectEventCodeNamePlanner
{
    internal static bool plan(string oldObjectName, string newObjectName,
        string eventType, uint eventSubtype, string currentCodeName, out string renamedCodeName)
    {
        renamedCodeName = null;
        if (string.IsNullOrWhiteSpace(oldObjectName) || string.IsNullOrWhiteSpace(newObjectName) ||
            string.IsNullOrWhiteSpace(eventType) || string.IsNullOrWhiteSpace(currentCodeName) ||
            string.Equals(oldObjectName, newObjectName, StringComparison.Ordinal))
            return false;

        const string prefix = "gml_Object_";
        string suffix = "_" + eventType + "_" +
            eventSubtype.ToString(CultureInfo.InvariantCulture);
        string target = prefix + newObjectName + suffix;
        if (string.Equals(currentCodeName, target, StringComparison.Ordinal))
            return false;
        if (!currentCodeName.StartsWith(prefix, StringComparison.Ordinal) ||
            !currentCodeName.EndsWith(suffix, StringComparison.Ordinal) ||
            currentCodeName.Length <= prefix.Length + suffix.Length)
            return false;

        renamedCodeName = target;
        return true;
    }
}

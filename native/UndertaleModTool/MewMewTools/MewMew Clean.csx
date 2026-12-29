using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using UndertaleModLib;
using UndertaleModLib.Models;
 
bool MewMewQuestion(string message, string title)
{
    bool answer = false;
    MainThreadAction(() => answer = MessageBoxExtensions.ShowQuestion(System.Windows.Application.Current.MainWindow, message, System.Windows.MessageBoxImage.Question, title) == System.Windows.MessageBoxResult.Yes);
    return answer;
}

void MewMewMessage(string message, string title)
{
    MainThreadAction(() => MessageBoxExtensions.ShowMessage(System.Windows.Application.Current.MainWindow, message, title));
}

EnsureDataLoaded();
if (!MewMewQuestion("Clean will remove the contents of unreferenced strings and remove unused texture data.\n\nContinue?", "MewMew Clean"))
    return;
 
(int removedPageItems, int removedTexturePages) = TextureReferenceCleanup.RemoveUnusedTextureData(Data);
 
Assembly asm = typeof(UndertaleData).Assembly;
Dictionary<Type, bool> canContainMemo = new Dictionary<Type, bool>();
HashSet<Type> resolving = new HashSet<Type>();
 
bool PrimitiveLike(Type t)
{
    return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) ||
           t == typeof(IntPtr) || t == typeof(UIntPtr) || typeof(Delegate).IsAssignableFrom(t);
}
 
bool CanContainString(Type t)
{
    if (t == null || PrimitiveLike(t)) return false;
    if (t == typeof(UndertaleString) || t == typeof(UndertaleInstruction)) return true;
    if ((t.FullName ?? "").Contains("UndertaleChunkSTRG")) return false;
    if (canContainMemo.TryGetValue(t, out bool cached)) return cached;
    if (!resolving.Add(t)) return false;
    bool result = false;
    try
    {
        if (t.IsArray)
            result = CanContainString(t.GetElementType());
        else if (t.IsGenericType)
        {
            foreach (Type a in t.GetGenericArguments())
                if (CanContainString(a)) { result = true; break; }
        }
        if (!result && t.Assembly == asm)
        {
            for (Type cur = t; cur != null && cur != typeof(object) && !result; cur = cur.BaseType)
            {
                foreach (FieldInfo f in cur.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType.IsPointer || typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
                    if (CanContainString(f.FieldType)) { result = true; break; }
                }
            }
        }
    }
    finally { resolving.Remove(t); }
    canContainMemo[t] = result;
    return result;
}
 
HashSet<UndertaleString> live = new HashSet<UndertaleString>(ReferenceEqualityComparer.Instance);
HashSet<object> visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
 
void Walk(object obj)
{
    if (obj == null) return;
    if (obj is UndertaleString us) { live.Add(us); return; }
    if (obj is UndertaleInstruction ins)
    {
        if ((int)ins.Kind == 0xC0 && (int)ins.Type1 == 6 && ins.ValueString?.Resource is UndertaleString istr) live.Add(istr);
    }
    Type t = obj.GetType();
    if (PrimitiveLike(t) || (t.FullName ?? "").Contains("UndertaleChunkSTRG")) return;
    if (!CanContainString(t)) return;
    if (!t.IsValueType && !visited.Add(obj)) return;
 
    if (obj is IDictionary dict)
    {
        foreach (DictionaryEntry e in dict) { Walk(e.Key); Walk(e.Value); }
        return;
    }
    if (obj is IEnumerable en)
    {
        foreach (object item in en) Walk(item);
        return;
    }
    if (t.Assembly != asm) return;
 
    for (Type cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
    {
        foreach (FieldInfo f in cur.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly))
        {
            if (!CanContainString(f.FieldType)) continue;
            try { Walk(f.GetValue(obj)); } catch { }
        }
    }
}
 
Stopwatch sw = Stopwatch.StartNew();
foreach (var kv in Data.FORM.Chunks)
{
    if (kv.Key == "STRG" || kv.Value == null) continue;
    object chunk = kv.Value;
    Type ct = chunk.GetType();
    for (Type cur = ct; cur != null && cur != typeof(object); cur = cur.BaseType)
    {
        foreach (FieldInfo f in cur.GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly))
        {
            if (f.Name == "IndexDict" || !CanContainString(f.FieldType)) continue;
            try { Walk(f.GetValue(chunk)); } catch { }
        }
    }
}
 
if (Data.Rooms != null)
{
    foreach (UndertaleRoom room in Data.Rooms)
    {
        if (room?.Layers == null) continue;
        foreach (UndertaleRoom.Layer layer in room.Layers)
        {
            if (layer?.AssetsData != null) Walk(layer.AssetsData);
        }
    }
}
 
sw.Stop();
 
string EscapeStringForCleanReport(string value)
{
    if (value == null) return "";
    return value.Replace("\\", "\\\\")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t")
                .Replace("\"", "\\\"");
}
 
bool IsMewMewPreservationString(UndertaleString value)
{
    string content = value?.Content;
    return !String.IsNullOrEmpty(content) &&
           content.StartsWith("mewsrc:", StringComparison.Ordinal);
}
 
int unusedStringSlots = 0;
int blankedStrings = 0;
int protectedPreservationStrings = 0;
List<string> clearedStrings = new List<string>();
for (int i = 0; i < Data.Strings.Count; i++)
{
    UndertaleString str = Data.Strings[i];
    if (str is null || live.Contains(str)) continue;
    if (IsMewMewPreservationString(str))
    {
        protectedPreservationStrings++;
        continue;
    }
    unusedStringSlots++;
    if (!String.IsNullOrEmpty(str.Content))
    {
        clearedStrings.Add("STRG[" + i + "] = \"" + EscapeStringForCleanReport(str.Content) + "\"");
        str.Content = "";
        blankedStrings++;
    }
}
 
string reportDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MewMewModTool");
Directory.CreateDirectory(reportDirectory);
string reportPath = Path.Combine(reportDirectory, "MewMewClean_strings_last.txt");
List<string> reportLines = new List<string>();
reportLines.Add("MewMew Clean string report");
reportLines.Add("Unused non-empty STRG entries cleared: " + blankedStrings);
reportLines.Add("MewMew source-preservation STRG entries protected: " + protectedPreservationStrings);
reportLines.Add("STRG IDs were preserved; contents were blanked in place.");
reportLines.Add("");
reportLines.AddRange(clearedStrings);
File.WriteAllLines(reportPath, reportLines);
 
string clearedPreview = "";
if (clearedStrings.Count > 0)
{
    int previewCount = Math.Min(clearedStrings.Count, 24);
    clearedPreview = "\n\nCleared strings:\n" + String.Join("\n", clearedStrings.GetRange(0, previewCount));
    if (clearedStrings.Count > previewCount)
        clearedPreview += "\n... and " + (clearedStrings.Count - previewCount) + " more.";
}
 
string summary =
    "Clean complete!\n" +
    "Blanked " + blankedStrings + " unused string(s).\n" +
    "Removed " + removedPageItems + " unused texture page item(s).\n" +
    "Removed " + removedTexturePages + " unused embedded texture page(s).\n" +
    "Full details: " + reportPath +
    clearedPreview;
MewMewMessage(summary, "MewMew Clean");
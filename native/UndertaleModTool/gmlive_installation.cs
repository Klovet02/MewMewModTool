using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;

namespace UndertaleModTool;

internal static class gmlive_installation
{
    private const string gmlive_entry = "scripts/GMLive/GMLive.gml";
    private const string gmlive_api_entry = "scripts/GMLiveAPI/GMLiveAPI.gml";

    internal static string validate(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            string fullPath = Path.GetFullPath(path);
            if (!Path.IsPathFullyQualified(path) ||
                !string.Equals(Path.GetExtension(fullPath), ".yymps", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(fullPath))
                return null;
            using var zip = ZipFile.OpenRead(fullPath);
            return zip.GetEntry(gmlive_entry) != null && zip.GetEntry(gmlive_api_entry) != null
                ? fullPath
                : null;
        }
        catch
        {
            return null;
        }
    }

    internal static string find(string configuredPath) => validate(configuredPath);

    internal static (string Gmlive, string Api) prepare_scripts(string yympsPath, UndertaleData data)
    {
        using var zip = ZipFile.OpenRead(yympsPath);
        string read_entry(string name)
        {
            var entry = zip.GetEntry(name) ?? throw new FileNotFoundException(name);
            using var sr = new StreamReader(entry.Open());
            return sr.ReadToEnd();
        }

        string raw = read_entry(gmlive_entry);
        string api = read_entry(gmlive_api_entry);

        var globalVarNames = new HashSet<string>(StringComparer.Ordinal);
        string rewritten = Regex.Replace(raw, @"(?m)^(\s*)globalvar\s+([A-Za-z_][A-Za-z0-9_]*)\s*;", match =>
        {
            globalVarNames.Add(match.Groups[2].Value);
            return match.Groups[1].Value;
        });
        rewritten = Regex.Replace(rewritten, @"(?m)^\s*if\s*\(\s*live_enabled\s*\)\s*\r?\n", string.Empty);
        rewritten = rewritten
            .Replace("l_arr[@l_st[l_z+1],l_st[l_z+2]]=l_st[l_z+3];",
                "var _mmmt_r=l_arr[l_st[l_z+1]];_mmmt_r[@l_st[l_z+2]]=l_st[l_z+3];")
            .Replace("l_a[@l_i,l_k]=live_vm_group_op_funcs[l_act.h_o](l_a[l_i, l_k],l_st[l_z+3]);",
                "var _mmmt_ar=l_a[l_i];_mmmt_ar[@l_k]=live_vm_group_op_funcs[l_act.h_o](_mmmt_ar[l_k],l_st[l_z+3]);")
            .Replace("l_st[@l_z]=self.func(l_this1[l_this1[0]])[l_st[l_z]];",
                "var _mmmt_t=self.func(l_this1[l_this1[0]]);l_st[@l_z]=_mmmt_t[l_st[l_z]];")
            .Replace("l_st[@l_z]=variable_struct_get(l_this1[l_this1[0]],self.field)[l_st[l_z]];",
                "var _mmmt_t=variable_struct_get(l_this1[l_this1[0]],self.field);l_st[@l_z]=_mmmt_t[l_st[l_z]];")
            .Replace("var l_global = global; delete l_global[$ self.varname];",
                "variable_struct_remove(global, self.varname);")
            .Replace("delete l_st[l_z][| l_st[l_z+1]];",
                "ds_list_delete(l_st[l_z], l_st[l_z+1]);")
            .Replace("delete l_st[l_z][? l_st[l_z+1]];",
                "ds_map_delete(l_st[l_z], l_st[l_z+1]);")
            .Replace("delete l_st[l_z][# l_st[l_z+1], l_st[l_z+2]];",
                "ds_grid_set(l_st[l_z], l_st[l_z+1], l_st[l_z+2], undefined);")
            .Replace("l_scope[@2]+=1;", "array_set(l_scope, 2, l_scope[2] + 1);")
            .Replace("var l_v=self.values[@self.ind]++;",
                "var l_v=self.values[self.ind];array_set(self.values, self.ind, l_v + 1);")
            .Replace("var l_v=self.values[@self.ind]--;",
                "var l_v=self.values[self.ind];array_set(self.values, self.ind, l_v - 1);")
            .Replace("var l_v=++self.values[@self.ind];",
                "var l_v=self.values[self.ind] + 1;array_set(self.values, self.ind, l_v);")
            .Replace("var l_v=--self.values[@self.ind];",
                "var l_v=self.values[self.ind] - 1;array_set(self.values, self.ind, l_v);")
            .Replace("l_scope[4][@self.ind]/=self.num;",
                "array_set(l_scope[4], self.ind, l_scope[4][self.ind] / self.num);")
            .Replace("l_scope[4][@self.ind]-=self.num;",
                "array_set(l_scope[4], self.ind, l_scope[4][self.ind] - self.num);")
            .Replace("l_scope[4][@self.ind]+=self.num;",
                "array_set(l_scope[4], self.ind, l_scope[4][self.ind] + self.num);")
            .Replace("l_scope[4][@self.ind]*=self.num;",
                "array_set(l_scope[4], self.ind, l_scope[4][self.ind] * self.num);")
            .Replace("l_scope[4][@self.ind]|=self.num;",
                "array_set(l_scope[4], self.ind, l_scope[4][self.ind] | self.num);")
            .Replace("l_scope[4][@self.ind]&=self.num;",
                "array_set(l_scope[4], self.ind, l_scope[4][self.ind] & self.num);")
            .Replace("l_scope[4][@self.ind]^=self.num;",
                "array_set(l_scope[4], self.ind, l_scope[4][self.ind] ^ self.num);");
        rewritten = rewrite_array_direct(rewritten);

        api = api
            .Replace("l_fm[?l_name]=l_m;", "ds_map_set(l_fm,l_name,l_m);")
            .Replace("var l_m=l_fm[?l_name];", "var l_m=ds_map_find_value(l_fm,l_name);")
            .Replace("var l_m=l_fl[|l_i];", "var l_m=ds_list_find_value(l_fl,l_i);");

        string runtimeVersion = GameMakerVersionCompatibility.is_deltarune(data)
            ? "2022.0.0.0"
            : data?.GeneralInfo != null
                ? $"{data.GeneralInfo.Major}.{data.GeneralInfo.Minor}.{data.GeneralInfo.Release}.{data.GeneralInfo.Build}"
                : "2022.0.0.0";
        string gameVersion = data?.GeneralInfo != null
            ? $"{data.GeneralInfo.Major}.{data.GeneralInfo.Minor}.{data.GeneralInfo.Release}.{data.GeneralInfo.Build}"
            : "0.0.0.0";
        const string apiConstMacros =
            "#macro c_dkgrey 4210752\n" +
            "#macro c_grey 8421504\n" +
            "#macro c_ltgrey 12632256\n" +
            "#macro os_xboxseriesxs 23\n" +
            "#macro os_operagx 24\n" +
            "#macro os_permission_denied_dont_request -1\n" +
            "#macro os_permission_denied 0\n" +
            "#macro os_permission_granted 1\n" +
            "#macro nineslice_stretch 0\n" +
            "#macro nineslice_repeat 1\n" +
            "#macro nineslice_mirror 2\n" +
            "#macro nineslice_blank 3\n" +
            "#macro nineslice_hide 4\n" +
            "#macro nineslice_left undefined\n" +
            "#macro nineslice_top undefined\n" +
            "#macro nineslice_right undefined\n" +
            "#macro nineslice_bottom undefined\n" +
            "#macro nineslice_centre undefined\n" +
            "#macro nineslice_center undefined\n" +
            "#macro seqtracktype_graphic 0\n" +
            "#macro seqtracktype_audio 1\n" +
            "#macro seqtracktype_moment 2\n" +
            "#macro seqtracktype_real undefined\n" +
            "#macro seqtracktype_color undefined\n" +
            "#macro seqtracktype_colour undefined\n" +
            "#macro seqtracktype_bool undefined\n" +
            "#macro seqtracktype_string undefined\n" +
            "#macro seqtracktype_sequence undefined\n" +
            "#macro seqtracktype_clipmask undefined\n" +
            "#macro seqtracktype_clipmask_mask undefined\n" +
            "#macro seqtracktype_clipmask_subject undefined\n" +
            "#macro seqtracktype_group undefined\n" +
            "#macro seqtracktype_empty undefined\n" +
            "#macro seqtracktype_spriteframes undefined\n" +
            "#macro seqtracktype_instance undefined\n" +
            "#macro seqtracktype_message undefined\n" +
            "#macro seqplay_oneshot 0\n" +
            "#macro seqplay_loop 1\n" +
            "#macro seqplay_pingpong 2\n" +
            "#macro seqdir_right undefined\n" +
            "#macro seqdir_left undefined\n" +
            "#macro seqinterpolation_assign undefined\n" +
            "#macro seqinterpolation_lerp undefined\n" +
            "#macro seqaudiokey_loop undefined\n" +
            "#macro seqaudiokey_oneshot undefined\n" +
            "#macro animcurvetype_linear 0\n" +
            "#macro animcurvetype_catmullrom 1\n" +
            "#macro bboxmode_automatic undefined\n" +
            "#macro bboxmode_fullimage undefined\n" +
            "#macro bboxmode_manual undefined\n" +
            "#macro bboxkind_precise undefined\n" +
            "#macro bboxkind_rectangular undefined\n" +
            "#macro bboxkind_ellipse undefined\n" +
            "#macro bboxkind_diamond undefined\n" +
            "#macro asset_sequence undefined\n" +
            "#macro asset_animationcurve undefined\n" +
            "#macro layerelementtype_sequence undefined\n";
        api = apiConstMacros + api;

        bool hasStaticGet = data?.Functions != null &&
            data.Functions.Any(fn => fn?.Name?.Content == "static_get") &&
            !GameMakerVersionCompatibility.is_incompatible("static_get", data);
        if (!hasStaticGet)
        {
            rewritten = "function _mmmt_no_static_get(x){show_error(\"static_get unsupported on this runner\",false);return {};}\n" +
                "function _mmmt_no_static_set(a,b){show_error(\"static_set unsupported on this runner\",false);}\n" +
                rewritten
                    .Replace("return static_get!=undefined;", "return false;")
                    .Replace("self.static_get = undefined;", string.Empty)
                    .Replace("self.static_set = undefined;", string.Empty)
                    .Replace("static_get(", "_mmmt_no_static_get(")
                    .Replace("static_set(", "_mmmt_no_static_set(");
        }

        bool hasAssetGetIds = data?.Functions != null &&
            data.Functions.Any(fn => fn?.Name?.Content == "asset_get_ids") &&
            !GameMakerVersionCompatibility.is_incompatible("asset_get_ids", data);
        if (!hasAssetGetIds)
        {
            rewritten = "function _mmmt_no_asset_get_ids(_t){throw \"asset_get_ids unsupported on this runner\";}\n" +
                rewritten.Replace("asset_get_ids(", "_mmmt_no_asset_get_ids(");
        }

        rewritten = prefix_globalvars(rewritten, globalVarNames);
        string sharedMacros =
            "#macro live_enabled 1\n" +
            "#macro GM_build_date 0\n" +
            "#macro GM_version \"" + gameVersion + "\"\n" +
            "#macro GM_runtime_version \"" + runtimeVersion + "\"\n";
        return (sharedMacros + rewritten, api);
    }

    private static string rewrite_array_direct(string source)
    {
        var output = new System.Text.StringBuilder(source.Length + 4096);
        int i = 0;
        while (i < source.Length)
        {
            char c = source[i];
            if (c == '"' || c == '\'')
            {
                int start = i++;
                while (i < source.Length)
                {
                    if (source[i] == '\\')
                        i += 2;
                    else if (source[i] == c)
                    {
                        i++;
                        break;
                    }
                    else
                        i++;
                }
                output.Append(source, start, Math.Min(i, source.Length) - start);
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                int start = i;
                while (i < source.Length && source[i] != '\n')
                    i++;
                output.Append(source, start, i - start);
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                int start = i;
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, source.Length);
                output.Append(source, start, i - start);
                continue;
            }
            if (c == '[' && i + 1 < source.Length && source[i + 1] == '@')
            {
                int idxStart = i + 2;
                int depth = 1;
                int j = idxStart;
                while (j < source.Length && depth > 0)
                {
                    char ch = source[j];
                    if (ch == '"' || ch == '\'')
                    {
                        j++;
                        while (j < source.Length)
                        {
                            if (source[j] == '\\') j += 2;
                            else if (source[j] == ch) { j++; break; }
                            else j++;
                        }
                        continue;
                    }
                    if (ch == '[') depth++;
                    else if (ch == ']') depth--;
                    if (depth > 0) j++;
                }
                if (depth == 0)
                {
                    int idxEnd = j;
                    int k = idxEnd + 1;
                    while (k < source.Length && char.IsWhiteSpace(source[k]))
                        k++;
                    if (k < source.Length && source[k] == '=' &&
                        (k + 1 >= source.Length || source[k + 1] != '='))
                    {
                        int lhsEnd = output.Length;
                        while (lhsEnd > 0 && char.IsWhiteSpace(output[lhsEnd - 1]))
                            lhsEnd--;
                        int lhsStart = lhsEnd;
                        int bDepth = 0;
                        while (lhsStart > 0)
                        {
                            char lc = output[lhsStart - 1];
                            if (lc == ']')
                            {
                                bDepth++;
                                lhsStart--;
                                continue;
                            }
                            if (lc == '[')
                            {
                                if (bDepth == 0)
                                    break;
                                bDepth--;
                                lhsStart--;
                                continue;
                            }
                            if (bDepth == 0 && !(char.IsLetterOrDigit(lc) || lc == '_' || lc == '.'))
                                break;
                            lhsStart--;
                        }
                        string lhs = output.ToString(lhsStart, lhsEnd - lhsStart);
                        string idx = source.Substring(idxStart, idxEnd - idxStart).Trim();
                        int rhsStart = k + 1;
                        int r = rhsStart;
                        int rParen = 0;
                        int rBracket = 0;
                        int rBrace = 0;
                        while (r < source.Length)
                        {
                            char rc = source[r];
                            if (rc == '"' || rc == '\'')
                            {
                                r++;
                                while (r < source.Length)
                                {
                                    if (source[r] == '\\') r += 2;
                                    else if (source[r] == rc) { r++; break; }
                                    else r++;
                                }
                                continue;
                            }
                            if (rc == '(') rParen++;
                            else if (rc == ')') { if (rParen == 0) break; rParen--; }
                            else if (rc == '[') rBracket++;
                            else if (rc == ']') { if (rBracket == 0) break; rBracket--; }
                            else if (rc == '{') rBrace++;
                            else if (rc == '}') { if (rBrace == 0) break; rBrace--; }
                            else if (rc == ';' && rParen == 0 && rBracket == 0 && rBrace == 0)
                                break;
                            r++;
                        }
                        if (lhs.Length > 0)
                        {
                            string rhs = source.Substring(rhsStart, r - rhsStart).Trim();
                            output.Length = lhsStart;
                            output.Append("array_set(");
                            output.Append(lhs);
                            output.Append(", ");
                            output.Append(idx);
                            output.Append(", ");
                            output.Append(rhs);
                            output.Append(')');
                            i = r;
                            continue;
                        }
                    }
                }
            }
            output.Append(c);
            i++;
        }
        return output.ToString();
    }

    private static string prefix_globalvars(string source, HashSet<string> names)
    {
        if (names.Count == 0)
            return source;
        var pattern = new Regex(
            @"(""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|//[^\r\n]*|/\*[\s\S]*?\*/)|(?<![A-Za-z0-9_.])([A-Za-z_][A-Za-z0-9_]*)(?![A-Za-z0-9_])",
            RegexOptions.CultureInvariant);
        return pattern.Replace(source, match =>
        {
            if (match.Groups[1].Success)
                return match.Value;
            string word = match.Groups[2].Value;
            if (!names.Contains(word))
                return match.Value;
            int prev = match.Index - 1;
            while (prev >= 0 && char.IsWhiteSpace(source[prev]))
                prev--;
            if (prev >= 0 && source[prev] == '.')
                return match.Value;
            if (prev >= 2 && source.AsSpan(prev - 2, 3).SequenceEqual("var".AsSpan()) &&
                (prev - 3 < 0 || !(char.IsLetterOrDigit(source[prev - 3]) || source[prev - 3] == '_')))
                return match.Value;
            int next = match.Index + match.Length;
            while (next < source.Length && char.IsWhiteSpace(source[next]))
                next++;
            if (next < source.Length && source[next] == ':')
                return match.Value;
            return "global." + word;
        });
    }
}

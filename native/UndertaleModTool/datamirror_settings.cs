using System;
using System.Collections.Generic;
using System.IO;

namespace UndertaleModTool;

public sealed class DataFileMirrorRule
{
    public string SourcePath { get; set; } = string.Empty;
    public string GameProfile { get; set; } = string.Empty;
    public string DestinationFolder { get; set; } = string.Empty;
    public string MirrorFileName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

internal static class DataFileMirrorRules
{
    internal static string clean_path(string path)
    {
        path = path?.Trim() ?? string.Empty;
        if (path.Length == 0)
            return string.Empty;

        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static DataFileMirrorRule clean(DataFileMirrorRule rule)
    {
        if (rule == null)
            return null;

        string source = clean_path(rule.SourcePath);
        string folder = clean_path(rule.DestinationFolder);
        string fileName = rule.MirrorFileName?.Trim() ?? string.Empty;
        string profile = FeatherGameProfiles.clean_name(rule.GameProfile);

        if (source.Length == 0 || folder.Length == 0 || fileName.Length == 0 ||
            !string.Equals(Path.GetExtension(source), ".win", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(fileName) != fileName || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(Path.GetExtension(fileName), ".win", StringComparison.OrdinalIgnoreCase))
            return null;

        return new DataFileMirrorRule
        {
            SourcePath = source,
            GameProfile = profile,
            DestinationFolder = folder,
            MirrorFileName = fileName,
            Enabled = rule.Enabled
        };
    }

    internal static List<DataFileMirrorRule> clean_list(IEnumerable<DataFileMirrorRule> rules)
    {
        var result = new List<DataFileMirrorRule>();
        if (rules == null)
            return result;

        foreach (DataFileMirrorRule raw in rules)
        {
            DataFileMirrorRule rule = clean(raw);
            if (rule == null)
                continue;

            int existing = result.FindIndex(item => PathsEqual(item.SourcePath, rule.SourcePath));
            if (existing >= 0)
                result[existing] = rule;
            else
                result.Add(rule);
        }

        return result;
    }

    internal static DataFileMirrorRule FindForSource(IEnumerable<DataFileMirrorRule> rules, string sourcePath)
    {
        string source = clean_path(sourcePath);
        if (source.Length == 0 || rules == null)
            return null;

        foreach (DataFileMirrorRule raw in rules)
        {
            DataFileMirrorRule rule = clean(raw);
            if (rule != null && PathsEqual(rule.SourcePath, source))
                return rule;
        }

        return null;
    }

    internal static string GetDestinationPath(DataFileMirrorRule rule)
    {
        rule = clean(rule);
        if (rule == null)
            return string.Empty;

        try
        {
            return Path.GetFullPath(Path.Combine(rule.DestinationFolder, rule.MirrorFileName));
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static bool PathsEqual(string left, string right)
    {
        left = clean_path(left);
        right = clean_path(right);
        return left.Length > 0 &&
               right.Length > 0 &&
               string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}

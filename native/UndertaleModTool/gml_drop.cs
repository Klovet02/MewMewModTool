using System;
using System.IO;
using System.Linq;

public static class DroppedGmlFile
{
    public static bool IsGml(string path) => !string.IsNullOrWhiteSpace(path) &&
        string.Equals(Path.GetExtension(path), ".gml", StringComparison.OrdinalIgnoreCase);

    public static string find(string[] paths) => find(paths, false)[0];

    public static string[] find(string[] paths, bool multiple)
    {
        if (paths == null || paths.Length == 0 || (!multiple && paths.Length != 1) || !paths.All(IsGml))
            throw new InvalidDataException("Drop a single GML file to import it.");
        return paths.Select(path =>
        {
            string full_path = Path.GetFullPath(path);
            if (!File.Exists(full_path))
                throw new FileNotFoundException("The dropped GML file was not found.", full_path);
            return full_path;
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

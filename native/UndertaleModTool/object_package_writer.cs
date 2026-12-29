using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

internal static class ObjectAssetPackageWriter
{
    internal sealed record Result(int CodeCount, int Failed);

    private static object[] CaptureBindings(UndertaleData data, UndertaleGameObject gameObject)
    {
        var events = new List<object>();
        for (int type = 0; type < gameObject.Events.Count; type++)
        {
            var list = gameObject.Events[type];
            if (list == null)
                throw new InvalidDataException();
            foreach (var evt in list)
            {
                if (evt?.Actions == null || evt.Actions.Count == 0)
                    throw new InvalidDataException();
                var actions = new List<object>();
                foreach (var action in evt.Actions)
                {
                    var code = action?.CodeId;
                    if (code == null || code.ParentEntry != null || code.ChildEntries.Count != 0 ||
                        data.Code.IndexOf(code) < 0 || string.IsNullOrWhiteSpace(code.Name?.Content) ||
                        data.Code.Count(entry => string.Equals(entry?.Name?.Content, code.Name.Content,
                            StringComparison.OrdinalIgnoreCase)) != 1)
                        throw new InvalidDataException();
                    actions.Add(new
                    {
                        CodeIndex = data.Code.IndexOf(code), CodeName = code.Name.Content,
                        action.LibID, action.ID, action.Kind, action.UseRelative, action.IsQuestion,
                        action.UseApplyTo, action.ExeType, ActionName = action.ActionName?.Content,
                        action.ArgumentCount, action.Who, action.Relative, action.IsNot, action.UnknownAlwaysZero
                    });
                }
                events.Add(new { Type = type, Subtype = evt.EventSubtype, Actions = actions });
            }
        }
        return events.ToArray();
    }

    internal static Result CaptureForPluck(UndertaleData data, UndertaleGameObject gameObject,
        string packageFolder, Func<UndertaleCode, (string Source, string Provenance)> resolve)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(gameObject);
        ArgumentNullException.ThrowIfNull(resolve);
        if (data.IsYYC() || !data.GameObjects.Contains(gameObject) ||
            string.IsNullOrWhiteSpace(gameObject.Name?.Content) ||
            gameObject.Events == null || gameObject.PhysicsVertices == null ||
            (gameObject.Sprite != null && !data.Sprites.Contains(gameObject.Sprite)) ||
            (gameObject.TextureMaskId != null && !data.Sprites.Contains(gameObject.TextureMaskId)) ||
            (gameObject.ParentId != null && !data.GameObjects.Contains(gameObject.ParentId)))
            throw new InvalidDataException();
        CaptureBindings(data, gameObject);
        if (Directory.Exists(packageFolder) && Directory.EnumerateFileSystemEntries(packageFolder).Any())
            throw new IOException();
        Directory.CreateDirectory(Path.Combine(packageFolder, "Code"));
        return Write(data, gameObject, packageFolder, resolve, strict: true);
    }

    internal static Result Write(UndertaleData data, UndertaleGameObject gameObject,
        string packageFolder, Func<UndertaleCode, (string Source, string Provenance)> resolve,
        bool strict = false)
    {
        string objectName = gameObject.Name?.Content ?? "object";
        string codeFolder = Path.Combine(packageFolder, "Code");
        var codes = new List<UndertaleCode>();
        var seen = new HashSet<UndertaleCode>();
        try
        {
            foreach (var eventList in gameObject.Events)
                foreach (UndertaleGameObject.Event evt in eventList)
                    foreach (UndertaleGameObject.EventAction action in evt.Actions)
                        if (action?.CodeId != null && seen.Add(action.CodeId))
                            codes.Add(action.CodeId);
        }
        catch when (!strict)
        {
        }

        var properties = new Dictionary<string, object>
        {
            ["Visible"] = gameObject.Visible,
            ["Solid"] = gameObject.Solid,
            ["Persistent"] = gameObject.Persistent,
            ["Depth"] = gameObject.Depth,
            ["UsesPhysics"] = gameObject.UsesPhysics,
            ["IsSensor"] = gameObject.IsSensor,
            ["CollisionShape"] = Convert.ToInt32(gameObject.CollisionShape),
            ["Density"] = gameObject.Density,
            ["Restitution"] = gameObject.Restitution,
            ["Group"] = gameObject.Group,
            ["LinearDamping"] = gameObject.LinearDamping,
            ["AngularDamping"] = gameObject.AngularDamping,
            ["Friction"] = gameObject.Friction,
            ["Awake"] = gameObject.Awake,
            ["Kinematic"] = gameObject.Kinematic
        };
        var references = new Dictionary<string, object>
        {
            ["Sprite"] = gameObject.Sprite?.Name?.Content,
            ["ParentId"] = gameObject.ParentId?.Name?.Content,
            ["TextureMaskId"] = gameObject.TextureMaskId?.Name?.Content
        };
        var physicsVertices = new List<Dictionary<string, object>>();
        try
        {
            foreach (UndertaleGameObject.UndertalePhysicsVertex vertex in gameObject.PhysicsVertices)
                physicsVertices.Add(new Dictionary<string, object> { ["X"] = vertex.X, ["Y"] = vertex.Y });
        }
        catch when (!strict)
        {
        }
        var metadata = new Dictionary<string, object>
        {
            ["format"] = "MewMewModTool.AssetPackage",
            ["version"] = 1,
            ["assetType"] = "object",
            ["name"] = objectName,
            ["properties"] = properties,
            ["references"] = references,
            ["physicsVertices"] = physicsVertices,
            ["codeFiles"] = codes.Select(c => (c?.Name?.Content ?? "unnamed_code") + ".gml").ToArray()
        };

        int failed = 0;
        var provenance = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (UndertaleCode code in codes)
        {
            string name = code?.Name?.Content ?? "unnamed_code";
            string path = Paths.JoinVerifyWithinDirectory(codeFolder, name + ".gml");
            try
            {
                var source = resolve(code);
                if (strict && (source.Source == null || string.IsNullOrWhiteSpace(source.Provenance)))
                    throw new InvalidDataException();
                File.WriteAllText(path, source.Source);
                provenance[name] = source.Provenance;
            }
            catch (Exception ex) when (!strict)
            {
                failed++;
                string failedFolder = Path.Combine(codeFolder, "Failed");
                Directory.CreateDirectory(failedFolder);
                string failedPath = Paths.JoinVerifyWithinDirectory(failedFolder, name + ".gml");
                File.WriteAllText(failedPath, "/*\nDECOMPILER FAILED!\n\n" + ex + "\n*/");
            }
        }
        if (strict)
        {
            properties["Managed"] = gameObject.Managed;
            metadata["objectIndex"] = data.GameObjects.IndexOf(gameObject);
            metadata["referenceIndices"] = new Dictionary<string, int>
            {
                ["Sprite"] = gameObject.Sprite == null ? -1 : data.Sprites.IndexOf(gameObject.Sprite),
                ["ParentId"] = gameObject.ParentId == null ? -1 : data.GameObjects.IndexOf(gameObject.ParentId),
                ["TextureMaskId"] = gameObject.TextureMaskId == null ? -1 : data.Sprites.IndexOf(gameObject.TextureMaskId)
            };
            metadata["eventBindings"] = CaptureBindings(data, gameObject);
            metadata["sourceProvenance"] = provenance;
        }
        File.WriteAllText(Path.Combine(packageFolder, "metadata.json"), JsonSerializer.Serialize(metadata,
            new JsonSerializerOptions { WriteIndented = true }));
        return new Result(codes.Count, failed);

    }
}

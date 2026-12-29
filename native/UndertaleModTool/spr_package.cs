using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

internal static class SpriteAssetPackageWriter
{
    internal sealed record Result(int Frames, int FailedFrames, int Masks, int FailedMasks);

    private static string GetTextureGroupName(UndertaleData data, UndertaleSprite sprite, bool strict)
    {
        try
        {
            if (data?.TextureGroupInfo == null || sprite == null)
                return null;
            string name = null;
            int matches = 0;
            foreach (UndertaleTextureGroupInfo group in data.TextureGroupInfo)
            {
                if (group?.Sprites == null)
                    continue;
                foreach (var reference in group.Sprites)
                    if (ReferenceEquals(reference?.Resource, sprite))
                    {
                        if (!strict)
                            return group.Name?.Content;
                        name = group.Name?.Content;
                        matches++;
                    }
            }
            if (matches > 1 || (matches == 1 && (string.IsNullOrWhiteSpace(name) ||
                data.TextureGroupInfo.Count(group => string.Equals(group?.Name?.Content, name,
                    StringComparison.Ordinal)) != 1)))
                throw new InvalidDataException();
            return name;
        }
        catch when (!strict)
        {
            return null;
        }
    }

    internal static Result CaptureForPluck(UndertaleData data, UndertaleSprite sprite, string packageFolder)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(sprite);
        if (!data.Sprites.Contains(sprite) || string.IsNullOrWhiteSpace(sprite.Name?.Content) ||
            sprite.SSpriteType != UndertaleSprite.SpriteType.Normal || sprite.V2Sequence != null ||
            sprite.V3NineSlice != null || sprite.CollisionMasks.Any(mask => mask?.Data == null))
            throw new InvalidDataException();
        foreach (var frame in sprite.Textures)
        {
            var item = frame?.Texture;
            if (item != null && (item.TexturePage?.TextureData?.Image == null ||
                item.SourceWidth != item.TargetWidth || item.SourceHeight != item.TargetHeight ||
                item.SourceWidth == 0 || item.SourceHeight == 0))
                throw new InvalidDataException();
        }
        if (Directory.Exists(packageFolder) && Directory.EnumerateFileSystemEntries(packageFolder).Any())
            throw new IOException();
        Directory.CreateDirectory(Path.Combine(packageFolder, "Sprites"));
        Directory.CreateDirectory(Path.Combine(packageFolder, "Masks"));
        return Write(data, sprite, packageFolder, false, strict: true);
    }

    internal static Result Write(UndertaleData data, UndertaleSprite sprite, string packageFolder,
        bool includePadding, bool strict = false)
    {
        string spriteName = sprite.Name?.Content ?? "sprite";
        string spritesFolder = Path.Combine(packageFolder, "Sprites");
        string masksFolder = Path.Combine(packageFolder, "Masks");
        var properties = new Dictionary<string, object>
        {
            ["Width"] = sprite.Width,
            ["Height"] = sprite.Height,
            ["MarginLeft"] = sprite.MarginLeft,
            ["MarginRight"] = sprite.MarginRight,
            ["MarginTop"] = sprite.MarginTop,
            ["MarginBottom"] = sprite.MarginBottom,
            ["Transparent"] = sprite.Transparent,
            ["Smooth"] = sprite.Smooth,
            ["Preload"] = sprite.Preload,
            ["BBoxMode"] = sprite.BBoxMode,
            ["OriginX"] = sprite.OriginX,
            ["OriginY"] = sprite.OriginY,
            ["SVersion"] = sprite.SVersion,
            ["GMS2PlaybackSpeed"] = sprite.GMS2PlaybackSpeed,
            ["GMS2PlaybackSpeedType"] = Convert.ToInt32(sprite.GMS2PlaybackSpeedType),
            ["IsSpecialType"] = sprite.IsSpecialType,
            ["SepMasks"] = Convert.ToInt32(sprite.SepMasks),
            ["SSpriteType"] = Convert.ToInt32(sprite.SSpriteType)
        };
        string textureGroup = GetTextureGroupName(data, sprite, strict);
        var frameFiles = new List<string>();
        var frameGeometry = new List<Dictionary<string, object>>();
        var nullFrames = new List<int>();
        var collisionMasks = new List<Dictionary<string, object>>();
        int exported = 0;
        int failed = 0;
        int masksExported = 0;
        int masksFailed = 0;

        using var worker = new TextureWorker();
        for (int i = 0; i < sprite.Textures.Count; i++)
        {
            UndertaleTexturePageItem item = sprite.Textures[i]?.Texture;
            string fileName = spriteName + "_" + i + ".png";
            string path = Paths.JoinVerifyWithinDirectory(spritesFolder, fileName);
            try
            {
                if (item != null)
                {
                    worker.ExportAsPNG(item, path, null, includePadding);
                    if (!includePadding)
                        frameGeometry.Add(new Dictionary<string, object>
                        {
                            ["file"] = "Sprites/" + fileName,
                            ["targetX"] = item.TargetX,
                            ["targetY"] = item.TargetY,
                            ["targetWidth"] = item.TargetWidth,
                            ["targetHeight"] = item.TargetHeight,
                            ["boundingWidth"] = item.BoundingWidth,
                            ["boundingHeight"] = item.BoundingHeight
                        });
                }
                else
                {
                    using var blank = new MagickImage(MagickColors.Transparent, (uint)Math.Max(1, (int)sprite.Width), (uint)Math.Max(1, (int)sprite.Height));
                    blank.Write(path, MagickFormat.Png);
                    nullFrames.Add(i);
                }
                frameFiles.Add(Path.Combine("Sprites", fileName).Replace('\\', '/'));
                exported++;
            }
            catch
            {
                if (strict)
                    throw;
                failed++;
            }
        }

        for (int i = 0; i < sprite.CollisionMasks.Count; i++)
        {
            UndertaleSprite.MaskEntry mask = sprite.CollisionMasks[i];
            int width = mask == null ? 0 : mask.Width;
            int height = mask == null ? 0 : mask.Height;
            bool hasData = mask?.Data != null;
            string relativeFile = null;
            if (hasData)
            {
                string fileName = spriteName + "_mask_" + i + ".png";
                string path = Paths.JoinVerifyWithinDirectory(masksFolder, fileName);
                try
                {
                    int exportWidth = width;
                    int exportHeight = height;
                    if (exportWidth <= 0 || exportHeight <= 0)
                        (exportWidth, exportHeight) = sprite.CalculateMaskDimensions(data);
                    TextureWorker.ExportCollisionMaskPNG(mask, path, exportWidth, exportHeight);
                    relativeFile = Path.Combine("Masks", fileName).Replace('\\', '/');
                    masksExported++;
                }
                catch
                {
                    if (strict)
                        throw;
                    masksFailed++;
                }
            }
            collisionMasks.Add(new Dictionary<string, object>
            {
                ["index"] = i,
                ["file"] = relativeFile,
                ["width"] = width,
                ["height"] = height,
                ["hasData"] = hasData
            });
        }

        var metadata = new Dictionary<string, object>
        {
            ["format"] = "MewMewModTool.AssetPackage",
            ["version"] = includePadding ? 2 : 3,
            ["assetType"] = "sprite",
            ["name"] = spriteName,
            ["textureGroup"] = textureGroup,
            ["frameCount"] = sprite.Textures.Count,
            ["nullFrames"] = nullFrames.ToArray(),
            ["collisionMaskCount"] = sprite.CollisionMasks.Count,
            ["collisionMasks"] = collisionMasks.ToArray(),
            ["properties"] = properties,
            ["frames"] = frameFiles.ToArray()
        };
        if (!includePadding)
            metadata["frameGeometry"] = frameGeometry.ToArray();
        if (strict)
            metadata["rawCollisionMasks"] = sprite.CollisionMasks.Select(mask => mask.Data).ToArray();
        File.WriteAllText(Path.Combine(packageFolder, "metadata.json"), JsonSerializer.Serialize(metadata,
            new JsonSerializerOptions { WriteIndented = true }));
        return new Result(exported, failed, masksExported, masksFailed);

    }
}

// ImportGraphics but it can also set sprite properties and import more types of files.

// Based off of ImportGraphics.csx by the UTMT team
// and ImportGraphicsWithParameters.csx by @DonavinDraws
// ImportGraphicsAdvanced-specific edits (extra formats and animation speed) made by CST1229

// Texture packer by Samuel Roy
// Uses code from https://github.com/mfascia/TexturePacker

// revision 2: fixed gif import not working unless the folder was named Sprites,
// fixed the default origin being Top Center instead of Top Left and
// reworded Is special type?'s boolean and the background import error message
// revision 3: added optional support for single-frame sprites if a frame number is not specified
// revision 4: added support for the texture handling refactor
// revision 5: handle breaking Magick.NET changes, disabled animation speed options in GMS1 games, hi-DPI support,
// renamed from ImportGraphicsWithParametersPlus to ImportGraphicsAdvanced
// revision 6: sprite texture items are now cropped, to save on texture page space and to fix sprite fonts

using System;
using System.IO;
using System.Drawing;
using System.Collections;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Globalization;
using System.Text.Json;
using UndertaleModLib.Util;
using UndertaleModLib.Models;
using System.Windows.Forms;
using ImageMagick;

EnsureDataLoaded();

var importState = new SpriteImportState();
importState.DroppedFiles = NativeImporterScriptCache.get_dropped_files("ImportGraphics.csx");
importState.DroppedFolder = NativeImporterScriptCache.get_dropped_folder("ImportGraphics.csx");
if (importState.DroppedFiles != null)
    importState.ImportFrameless = true;

string[] offsets = { "Top Left", "Top Center", "Top Right", "Center Left", "Center", "Center Right", "Bottom Left", "Bottom Center", "Bottom Right" };

string[] playbacks = { "Frames Per Second", "Frames Per Game Frame" };

float animSpd = 1;

bool isSpecial = Data.IsGameMaker2();
uint specialVer = Data.IsVersionAtLeast(2, 3, 2) ? 3u : Data.IsVersionAtLeast(2, 3) ? 2u : 1u;

string offresult = "Top Left";

int playback = 1;

HashSet<string> spritesStartAt1 = new HashSet<string>();

string importFolder = check_validity();
List<ImportCandidate> importCandidates = review_candidates(importFolder);
var partialSpriteFrames = importCandidates.Where(c => c.SelectedFrames != null)
    .ToDictionary(c => c.Name, c => c.SelectedFrames, StringComparer.OrdinalIgnoreCase);
HashSet<string> selectedSpritePackages = new HashSet<string>(
    importCandidates.Where(c => c.Type == SpriteType.Sprite || (c.Type == SpriteType.Unknown && importState.ImportAsSprite))
        .Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
Dictionary<string, SpritePackageInfo> selectedSpritePackageMetadata = importState.SpritePackageMetadata
    .Where(pair => selectedSpritePackages.Contains(pair.Key))
    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

string packDir = Path.Join(ExePath, "Packager");
Directory.CreateDirectory(packDir);

bool noMasksForBasicRectangles = Data.IsVersionAtLeast(2022, 9); // TODO: figure out the exact version, but this is pretty close

try
{
    string outName = Path.Join(packDir, "atlas.txt");
    int textureSize = 2048;
    int PaddingValue = 2;
    bool debug = false;
    Packer packer = new Packer(importState);
    packer.Process(importCandidates, textureSize, PaddingValue, debug);
    packer.save_atlases(outName);

    int lastTextPage = Data.EmbeddedTextures.Count - 1;
    int lastTextPageItem = Data.TexturePageItems.Count - 1;

    bool bboxMasks = Data.IsVersionAtLeast(2024, 6);
    Dictionary<UndertaleSprite, Node> maskNodes = new();

    // Import everything into UTMT
    string prefix = Path.Join(Path.GetDirectoryName(outName), Path.GetFileNameWithoutExtension(outName));
    int atlasCount = 0;
    bool hasUnspecifiedSprite = importCandidates.Any(c =>
        (c.Type == SpriteType.Sprite || (c.Type == SpriteType.Unknown && importState.ImportAsSprite)) &&
        !importState.SpritePackageMetadata.ContainsKey(c.Name) && Data.Sprites.ByName(c.Name) is null);
    if (hasUnspecifiedSprite)
        offset_result();
    foreach (Atlas atlas in packer.Atlasses)
    {
        string atlasName = $"{prefix}{atlasCount:000}.png";
        using MagickImage atlasImage = TextureWorker.ReadBGRAImageFromFile(atlasName);
        IPixelCollection<byte> atlasPixels = atlasImage.GetPixels();

        UndertaleEmbeddedTexture texture = new();
        texture.Name = new UndertaleString($"Texture {++lastTextPage}");
        texture.TextureData.Image = GMImage.FromMagickImage(atlasImage).ConvertToPng(); // TODO: other formats?
        Data.EmbeddedTextures.Add(texture);
        if (!string.IsNullOrWhiteSpace(atlas.TextureGroupName) && Data.TextureGroupInfo is not null)
        {
            UndertaleTextureGroupInfo textureGroup = Data.TextureGroupInfo.ByName(atlas.TextureGroupName);
            if (textureGroup is not null && !textureGroup.TexturePages.Any(x => x?.Resource == texture))
                textureGroup.TexturePages.Add(new() { Resource = texture });
        }
        foreach (Node n in atlas.Nodes)
        {
            if (n.Texture != null)
            {
                // Initalize values of this texture
                UndertaleTexturePageItem texturePageItem = new UndertaleTexturePageItem();
                texturePageItem.Name = new UndertaleString("PageItem " + ++lastTextPageItem);
                texturePageItem.SourceX = (ushort)n.Bounds.X;
                texturePageItem.SourceY = (ushort)n.Bounds.Y;
                texturePageItem.SourceWidth = (ushort)n.Bounds.Width;
                texturePageItem.SourceHeight = (ushort)n.Bounds.Height;
                texturePageItem.TargetX = (ushort)n.Texture.TargetX;
                texturePageItem.TargetY = (ushort)n.Texture.TargetY;
                texturePageItem.TargetWidth = (ushort)n.Bounds.Width;
                texturePageItem.TargetHeight = (ushort)n.Bounds.Height;
                texturePageItem.BoundingWidth = (ushort)n.Texture.BoundingWidth;
                texturePageItem.BoundingHeight = (ushort)n.Texture.BoundingHeight;
                texturePageItem.TexturePage = texture;

                // Add this texture to UMT
                Data.TexturePageItems.Add(texturePageItem);

                // String processing
                string stripped = Path.GetFileNameWithoutExtension(n.Texture.Source);

                SpriteType spriteType = get_sprite_type(n.Texture.Source, importState.DroppedFiles != null);

                if (importState.ImportAsSprite)
                {
                    if ((spriteType == SpriteType.Unknown) || (spriteType == SpriteType.Font))
                    {
                        spriteType = SpriteType.Sprite;
                    }
                }

                if (spriteType == SpriteType.Background)
                {
                    UndertaleBackground background = Data.Backgrounds.ByName(stripped);
                    if (background is not null)
                    {
                        background.Texture = texturePageItem;
                    }
                    else
                    {
                        // No background found, let's make one
                        UndertaleString backgroundUTString = Data.Strings.MakeString(stripped);
                        background = new UndertaleBackground();
                        background.Name = backgroundUTString;
                        background.Transparent = false;
                        background.Preload = false;
                        background.Texture = texturePageItem;
                        Data.Backgrounds.Add(background);
                    }
                    assign_background_group(background, atlas.TextureGroupName);
                    Project?.MarkAssetForExport(background);
                }
                else if (spriteType == SpriteType.Sprite)
                {
                    // Get sprite to add this texture to
                    string spriteName;
                    int lastUnderscore, frame;
                    try
                    {
                        lastUnderscore = stripped.LastIndexOf('_');
                        // check if the frame number is a valid string or not
                        Int32.Parse(stripped.Substring(lastUnderscore + 1));
                        spriteName = stripped.Substring(0, lastUnderscore);
                        frame = Int32.Parse(stripped.Substring(lastUnderscore + 1));
                    }
                    catch (Exception e)
                    {
                        if (!importState.ImportFrameless)
                        {
                            continue;
                        }
                        spriteName = stripped;
                        frame = 0;
                    }

                    if (spritesStartAt1.Contains(spriteName))
                    {
                        frame--;
                    }
                    if (n.Texture.FrameIndexOverride is int selectedFrame)
                        frame = selectedFrame;

                    // Create TextureEntry object
                    UndertaleSprite.TextureEntry texentry = new UndertaleSprite.TextureEntry();
                    texentry.Texture = texturePageItem;

                    // Set values for new sprites
                    UndertaleSprite sprite = Data.Sprites.ByName(spriteName);
                    if (sprite is null)
                    {
                        UndertaleString spriteUTString = Data.Strings.MakeString(spriteName);
                        UndertaleSprite newSprite = new UndertaleSprite();
                        newSprite.Name = spriteUTString;
                        newSprite.Width = (uint)n.Texture.BoundingWidth;
                        newSprite.Height = (uint)n.Texture.BoundingHeight;
                        newSprite.MarginLeft = n.Texture.TargetX;
                        newSprite.MarginRight = n.Texture.TargetX + n.Bounds.Width - 1;
                        newSprite.MarginTop = n.Texture.TargetY;
                        newSprite.MarginBottom = n.Texture.TargetY + n.Bounds.Height - 1;
                        newSprite.GMS2PlaybackSpeedType = (AnimSpeedType)playback;
                        newSprite.GMS2PlaybackSpeed = animSpd;
                        newSprite.IsSpecialType = isSpecial;
                        newSprite.SVersion = specialVer;
                        switch (offresult)
                        {
                            case ("Top Left"):
                                newSprite.OriginX = 0;
                                newSprite.OriginY = 0;
                                break;
                            case ("Top Center"):
                                newSprite.OriginX = (int)(newSprite.Width / 2);
                                newSprite.OriginY = 0;
                                break;
                            case ("Top Right"):
                                newSprite.OriginX = (int)(newSprite.Width);
                                newSprite.OriginY = 0;
                                break;
                            case ("Center Left"):
                                newSprite.OriginX = 0;
                                newSprite.OriginY = (int)(newSprite.Height / 2);
                                break;
                            case ("Center"):
                                newSprite.OriginX = (int)(newSprite.Width / 2);
                                newSprite.OriginY = (int)(newSprite.Height / 2);
                                break;
                            case ("Center Right"):
                                newSprite.OriginX = (int)(newSprite.Width);
                                newSprite.OriginY = (int)(newSprite.Height / 2);
                                break;
                            case ("Bottom Left"):
                                newSprite.OriginX = 0;
                                newSprite.OriginY = (int)(newSprite.Height);
                                break;
                            case ("Bottom Center"):
                                newSprite.OriginX = (int)(newSprite.Width / 2);
                                newSprite.OriginY = (int)(newSprite.Height);
                                break;
                            case ("Bottom Right"):
                                newSprite.OriginX = (int)(newSprite.Width);
                                newSprite.OriginY = (int)(newSprite.Height);
                                break;
                        }
                        if (frame > 0)
                        {
                            for (int i = 0; i < frame; i++)
                                newSprite.Textures.Add(null);
                        }

                        // Only generate collision masks for sprites that need them (in newer GameMaker versions)
                        if (!noMasksForBasicRectangles ||
                            newSprite.SepMasks is not (UndertaleSprite.SepMaskType.AxisAlignedRect or UndertaleSprite.SepMaskType.RotatedRect))
                        {
                            // Generate mask later (when the current atlas is about to be unloaded)
                            maskNodes.Add(newSprite, n);
                        }

                        newSprite.Textures.Add(texentry);
                        Data.Sprites.Add(newSprite);
                        assign_sprite_group(newSprite, atlas.TextureGroupName);
                        Project?.MarkAssetForExport(newSprite);
                        continue;
                    }

                    assign_sprite_group(sprite, atlas.TextureGroupName);
                    Project?.MarkAssetForExport(sprite);

                    if (frame > sprite.Textures.Count - 1)
                    {
                        while (frame > sprite.Textures.Count - 1)
                        {
                            sprite.Textures.Add(texentry);
                        }
                        continue;
                    }

                    sprite.Textures[frame] = texentry;

                    // Update sprite dimensions
                    uint oldWidth = sprite.Width, oldHeight = sprite.Height;
                    sprite.Width = (uint)n.Texture.BoundingWidth;
                    sprite.Height = (uint)n.Texture.BoundingHeight;
                    bool changedSpriteDimensions = (oldWidth != sprite.Width || oldHeight != sprite.Height);

                    // Grow bounding box depending on how much is trimmed
                    bool grewBoundingBox = false;
                    bool fullImageBbox = sprite.BBoxMode == 1;
                    bool manualBbox = sprite.BBoxMode == 2;
                    if (!manualBbox)
                    {
                        int marginLeft = fullImageBbox ? 0 : n.Texture.TargetX;
                        int marginRight = fullImageBbox ? ((int)sprite.Width - 1) : (n.Texture.TargetX + n.Bounds.Width - 1);
                        int marginTop = fullImageBbox ? 0 : n.Texture.TargetY;
                        int marginBottom = fullImageBbox ? ((int)sprite.Height - 1) : (n.Texture.TargetY + n.Bounds.Height - 1);
                        if (marginLeft < sprite.MarginLeft)
                        {
                            sprite.MarginLeft = marginLeft;
                            grewBoundingBox = true;
                        }
                        if (marginTop < sprite.MarginTop)
                        {
                            sprite.MarginTop = marginTop;
                            grewBoundingBox = true;
                        }
                        if (marginRight > sprite.MarginRight)
                        {
                            sprite.MarginRight = marginRight;
                            grewBoundingBox = true;
                        }
                        if (marginBottom > sprite.MarginBottom)
                        {
                            sprite.MarginBottom = marginBottom;
                            grewBoundingBox = true;
                        }
                    }

                    // Only generate collision masks for sprites that need them (in newer GameMaker versions)
                    if (!noMasksForBasicRectangles ||
                        sprite.SepMasks is not (UndertaleSprite.SepMaskType.AxisAlignedRect or UndertaleSprite.SepMaskType.RotatedRect) ||
                        sprite.CollisionMasks.Count > 0)
                    {
                        if ((bboxMasks && grewBoundingBox) ||
                            (sprite.SepMasks is UndertaleSprite.SepMaskType.Precise && sprite.CollisionMasks.Count == 0) ||
                            (!bboxMasks && changedSpriteDimensions))
                        {
                            // Use this node for the sprite's collision mask if the bounding box grew (or if no collision mask exists for a precise sprite)
                            maskNodes[sprite] = n;
                        }
                    }
                }
            }
        }

        // Update masks for when bounding box masks are enabled
        foreach ((UndertaleSprite maskSpr, Node maskNode) in maskNodes)
        {
            // Generate collision mask using either bounding box or sprite dimensions
            maskSpr.CollisionMasks.Clear();
            maskSpr.CollisionMasks.Add(maskSpr.NewMaskEntry(Data));
            (int maskWidth, int maskHeight) = maskSpr.CalculateMaskDimensions(Data);
            int maskStride = ((maskWidth + 7) / 8) * 8;

            BitArray maskingBitArray = new BitArray(maskStride * maskHeight);
            for (int y = 0; y < maskHeight && y < maskNode.Bounds.Height; y++)
            {
                for (int x = 0; x < maskWidth && x < maskNode.Bounds.Width; x++)
                {
                    IMagickColor<byte> pixelColor = atlasPixels.GetPixel(x + maskNode.Bounds.X, y + maskNode.Bounds.Y).ToColor();
                    if (bboxMasks)
                    {
                        maskingBitArray[(y * maskStride) + x] = (pixelColor.A > 0);
                    }
                    else
                    {
                        maskingBitArray[((y + maskNode.Texture.TargetY) * maskStride) + x + maskNode.Texture.TargetX] = (pixelColor.A > 0);
                    }
                }
            }
            BitArray tempBitArray = new BitArray(maskingBitArray.Length);
            for (int i = 0; i < maskingBitArray.Length; i += 8)
            {
                for (int j = 0; j < 8; j++)
                {
                    tempBitArray[j + i] = maskingBitArray[-(j - 7) + i];
                }
            }

            int numBytes = maskingBitArray.Length / 8;
            byte[] bytes = new byte[numBytes];
            tempBitArray.CopyTo(bytes, 0);
            for (int i = 0; i < bytes.Length; i++)
                maskSpr.CollisionMasks[0].Data[i] = bytes[i];
        }
        maskNodes.Clear();

        // Increment atlas
        atlasCount++;
    }

    List<string> metadataWarnings = apply_package_metadata(selectedSpritePackageMetadata, partialSpriteFrames);
    (int removedPageItems, int removedTexturePages) = RemoveUnusedTextureData();

    HideProgressBar();
    string importMessage = $"Import Complete!\nCleaned {removedPageItems} unused texture page item(s) and {removedTexturePages} unused embedded texture page(s).";
    if (selectedSpritePackageMetadata.Count > 0)
        importMessage += $"\nRestored metadata for {selectedSpritePackageMetadata.Count} MewMew sprite package(s).";
    if (metadataWarnings.Count > 0)
        importMessage += "\n\nMetadata warnings:\n- " + string.Join("\n- ", metadataWarnings);
    ScriptMessage(importMessage);
}
finally
{
    foreach (MagickImage img in importState.ImagesToCleanup)
    {
        img.Dispose();
    }
}

(int removedPageItems, int removedTexturePages) RemoveUnusedTextureData()
{
    HashSet<UndertaleTexturePageItem> usedPageItems = new();

    foreach (UndertaleSprite sprite in Data.Sprites)
    {
        if (sprite is null)
            continue;

        foreach (UndertaleSprite.TextureEntry entry in sprite.Textures)
        {
            if (entry?.Texture is not null)
                usedPageItems.Add(entry.Texture);
        }
    }

    foreach (UndertaleBackground background in Data.Backgrounds)
    {
        if (background?.Texture is not null)
            usedPageItems.Add(background.Texture);
    }

    foreach (UndertaleFont font in Data.Fonts)
    {
        if (font?.Texture is not null)
            usedPageItems.Add(font.Texture);
    }

    foreach (UndertaleEmbeddedImage embeddedImage in Data.EmbeddedImages)
    {
        if (embeddedImage?.TextureEntry is not null)
            usedPageItems.Add(embeddedImage.TextureEntry);
    }

    foreach (UndertaleRoom room in Data.Rooms)
    {
        if (room is null)
            continue;

        foreach (UndertaleRoom.Tile tile in room.Tiles)
        {
            if (tile?.Tpag is not null)
                usedPageItems.Add(tile.Tpag);
        }

        foreach (UndertaleRoom.Layer layer in room.Layers)
        {
            if (layer?.AssetsData?.LegacyTiles is null)
                continue;

            foreach (UndertaleRoom.Tile tile in layer.AssetsData.LegacyTiles)
            {
                if (tile?.Tpag is not null)
                    usedPageItems.Add(tile.Tpag);
            }
        }
    }

    int removedPageItems = 0;
    for (int i = Data.TexturePageItems.Count - 1; i >= 0; i--)
    {
        if (!usedPageItems.Contains(Data.TexturePageItems[i]))
        {
            Data.TexturePageItems.Remove(Data.TexturePageItems[i]);
            removedPageItems++;
        }
    }

    int pageItemIndex = 0;
    foreach (UndertaleTexturePageItem pageItem in Data.TexturePageItems)
    {
        pageItem.Name = new UndertaleString("PageItem " + pageItemIndex.ToString());
        pageItemIndex++;
    }

    HashSet<UndertaleEmbeddedTexture> usedTexturePages = new();
    foreach (UndertaleTexturePageItem pageItem in Data.TexturePageItems)
    {
        if (pageItem?.TexturePage is not null)
            usedTexturePages.Add(pageItem.TexturePage);
    }

    if (Data.TextureGroupInfo is not null)
    {
        foreach (UndertaleTextureGroupInfo textureGroup in Data.TextureGroupInfo)
        {
            if (textureGroup?.TexturePages is null)
                continue;

            for (int i = textureGroup.TexturePages.Count - 1; i >= 0; i--)
            {
                UndertaleEmbeddedTexture groupedTexture = textureGroup.TexturePages[i]?.Resource;
                if (groupedTexture is not null && !usedTexturePages.Contains(groupedTexture))
                    textureGroup.TexturePages.RemoveAt(i);
            }
        }
    }

    int removedTexturePages = 0;
    for (int i = Data.EmbeddedTextures.Count - 1; i >= 0; i--)
    {
        if (!usedTexturePages.Contains(Data.EmbeddedTextures[i]))
        {
            Data.EmbeddedTextures.Remove(Data.EmbeddedTextures[i]);
            removedTexturePages++;
        }
    }

    int textureIndex = 0;
    foreach (UndertaleEmbeddedTexture texture in Data.EmbeddedTextures)
    {
        texture.Name = new UndertaleString("Texture " + textureIndex.ToString());
        textureIndex++;
    }

    return (removedPageItems, removedTexturePages);
}

public class TextureInfo
{
    public string Source;
    public int? FrameIndexOverride;
    public string TextureGroupName;
    public int Width;
    public int Height;
    public int TargetX;
    public int TargetY;
    public int BoundingWidth;
    public int BoundingHeight;
    public MagickImage Image;
}

public enum SpriteType
{
    Sprite,
    Background,
    Font,
    Unknown
}


public enum SplitType
{
    Horizontal,
    Vertical,
}

public enum BestFitHeuristic
{
    Area,
    MaxOneAxis,
}

public struct Rect
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

public class Node
{
    public Rect Bounds;
    public TextureInfo Texture;
    public SplitType SplitType;
}

public class Atlas
{
    public int Width;
    public string TextureGroupName;
    public int Height;
    public List<Node> Nodes;
}

public sealed class SpriteImportState
{
    public bool ImportAsSprite = true;
    public bool ImportFrameless = false;
    public string[] DroppedFiles;
    public string DroppedFolder;
    public readonly List<MagickImage> ImagesToCleanup = new();
    public Dictionary<string, SpritePackageInfo> SpritePackageMetadata = new Dictionary<string, SpritePackageInfo>(StringComparer.OrdinalIgnoreCase);
}

public class Packer
{
    private readonly SpriteImportState importState;
    public List<TextureInfo> SourceTextures;
    public StringWriter Log;
    public StringWriter Error;
    public int Padding;
    public int AtlasSize;
    public bool DebugMode;
    public BestFitHeuristic FitHeuristic;
    public List<Atlas> Atlasses;
    public HashSet<string> Sources;

    public Packer(SpriteImportState importState)
    {
        this.importState = importState;
        SourceTextures = new List<TextureInfo>();
        Log = new StringWriter();
        Error = new StringWriter();
    }

    public void Process(IEnumerable<ImportCandidate> candidates, int _AtlasSize, int _Padding, bool _DebugMode)
    {
        Padding = _Padding;
        AtlasSize = _AtlasSize;
        DebugMode = _DebugMode;
        Sources = new HashSet<string>();
        scan_textures(candidates);
        Atlasses = new List<Atlas>();
        foreach (var group in SourceTextures.GroupBy(x => x.TextureGroupName ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            List<TextureInfo> textures = group.ToList();
            while (textures.Count > 0)
            {
                Atlas atlas = new Atlas();
                atlas.Width = _AtlasSize;
                atlas.Height = _AtlasSize;
                atlas.TextureGroupName = string.IsNullOrWhiteSpace(group.Key) ? null : group.Key;
                List<TextureInfo> leftovers = layout_atlas(textures, atlas);
                if (leftovers.Count == 0)
                {
                    while (leftovers.Count == 0)
                    {
                        atlas.Width /= 2;
                        atlas.Height /= 2;
                        leftovers = layout_atlas(textures, atlas);
                    }
                    if (atlas.Width == 0)
                        atlas.Width = 1;
                    else
                        atlas.Width *= 2;
                    if (atlas.Height == 0)
                        atlas.Height = 1;
                    else
                        atlas.Height *= 2;
                    leftovers = layout_atlas(textures, atlas);
                }
                Atlasses.Add(atlas);
                textures = leftovers;
            }
        }
    }

    public void save_atlases(string _Destination)
    {
        int atlasCount = 0;
        string prefix = _Destination.Replace(Path.GetExtension(_Destination), "");
        string descFile = _Destination;
        StreamWriter tw = new StreamWriter(_Destination);
        tw.WriteLine("source_tex, atlas_tex, x, y, width, height");
        foreach (Atlas atlas in Atlasses)
        {
            string atlasName = $"{prefix}{atlasCount:000}.png";

            // 1: Save images
            using (MagickImage img = create_atlas_image(atlas))
                TextureWorker.SaveImageToFile(img, atlasName);

            // 2: save description in file
            foreach (Node n in atlas.Nodes)
            {
                if (n.Texture != null)
                {
                    tw.Write(n.Texture.Source + ", ");
                    tw.Write(atlasName + ", ");
                    tw.Write((n.Bounds.X).ToString() + ", ");
                    tw.Write((n.Bounds.Y).ToString() + ", ");
                    tw.Write((n.Bounds.Width).ToString() + ", ");
                    tw.WriteLine((n.Bounds.Height).ToString());
                }
            }
            ++atlasCount;
        }
        tw.Close();
        tw = new StreamWriter(prefix + ".log");
        tw.WriteLine("--- LOG -------------------------------------------");
        tw.WriteLine(Log.ToString());
        tw.WriteLine("--- ERROR -----------------------------------------");
        tw.WriteLine(Error.ToString());
        tw.Close();
    }

    private void scan_textures(IEnumerable<ImportCandidate> candidates)
    {
        foreach (ImportCandidate candidate in candidates)
        {
            int? OutputIndex(int index) => candidate.SelectedFrames == null
                ? null : Array.IndexOf(candidate.SelectedFrames, index);
            for (int sourceIndex = 0; sourceIndex < candidate.SourceFiles.Count; sourceIndex++)
            {
                if (candidate.SourceFiles.Count > 1 && OutputIndex(sourceIndex) is int excluded && excluded < 0)
                    continue;
                string sourceFile = candidate.SourceFiles[sourceIndex];
                FileInfo fi = new FileInfo(sourceFile);
                SpriteType spriteType = get_sprite_type(fi.FullName, importState.DroppedFiles != null);
                string ext = Path.GetExtension(fi.FullName).ToLowerInvariant();

            bool isSprite = spriteType == SpriteType.Sprite || (spriteType == SpriteType.Unknown && importState.ImportAsSprite);

            if (isSprite && ext == ".png" &&
                importState.SpritePackageMetadata.TryGetValue(candidate.Name, out SpritePackageInfo package) &&
                package.get_frame_geometry(fi.FullName) is SpriteFrameGeometry geometry)
            {
                add_source(new MagickImage(fi.FullName), fi.FullName, candidate.TextureGroupName, geometry,
                    OutputIndex(sourceIndex));
                continue;
            }

            if (ext == ".gif")
            {
                // animated .gif
                string dirName = Path.GetDirectoryName(fi.FullName);
                string spriteName = Path.GetFileNameWithoutExtension(fi.FullName);

                MagickReadSettings settings = new()
                {
                    ColorSpace = ColorSpace.sRGB,
                };
                using MagickImageCollection gif = new(fi.FullName, settings);
                int frames = gif.Count;
                if (!isSprite && frames > 1)
                {
                    throw new ScriptException(fi.FullName + " is a " + spriteType + ", but has more than 1 frame. Script has been stopped.");
                }

                if (candidate.SelectedFrames != null && frames != candidate.FrameCount)
                    throw new InvalidDataException(fi.FullName);
                for (int i = frames - 1; i >= 0; i--)
                {
                    if (OutputIndex(i) is int excludedFrame && excludedFrame < 0)
                        continue;
                    add_source(
                        (MagickImage)gif[i],
                        Path.Join(
                            dirName,
                            isSprite ?
                                (spriteName + "_" + i + ".png") : (spriteName + ".png")
                        ),
                        candidate.TextureGroupName, frameIndex: OutputIndex(i)
                    );
                    // don't auto-dispose
                    gif.RemoveAt(i);
                }
            }
            else if (ext == ".png")
            {
                Match stripMatch = null;
                if (isSprite)
                {
                    stripMatch = Regex.Match(Path.GetFileNameWithoutExtension(fi.Name), @"(.*)_strip(\d+)");
                }
                if (stripMatch is not null && stripMatch.Success)
                {
                    string spriteName = stripMatch.Groups[1].Value;
                    string frameCountStr = stripMatch.Groups[2].Value;

                    uint frames;
                    try
                    {
                        frames = UInt32.Parse(frameCountStr);
                    }
                    catch
                    {
                        throw new ScriptException(fi.FullName + " has an invalid strip numbering scheme. Script has been stopped.");
                    }
                    if (frames <= 0)
                    {
                        throw new ScriptException(fi.FullName + " has 0 frames. Script has been stopped.");
                    }

                    if (!isSprite && frames > 1)
                    {
                        throw new ScriptException(fi.FullName + " is not a sprite, but has more than 1 frame. Script has been stopped.");
                    }

                    MagickReadSettings settings = new()
                    {
                        ColorSpace = ColorSpace.sRGB,
                    };
                    using MagickImage img = new(fi.FullName, settings);
                    if ((img.Width % frames) > 0)
                    {
                        throw new ScriptException(fi.FullName + " has a width not divisible by the number of frames. Script has been stopped.");
                    }

                    string dirName = Path.GetDirectoryName(fi.FullName);

                    uint frameWidth = (uint)img.Width / frames;
                    uint frameHeight = (uint)img.Height;
                    if (candidate.SelectedFrames != null && frames != candidate.FrameCount)
                        throw new InvalidDataException(fi.FullName);
                    for (uint i = 0; i < frames; i++)
                    {
                        if (OutputIndex((int)i) is int excludedFrame && excludedFrame < 0)
                            continue;
                        add_source(
                            (MagickImage)img.Clone(
                                (int)(frameWidth * i), 0, frameWidth, frameHeight
                            ),
                            Path.Join(dirName,
                                isSprite ?
                                    (spriteName + "_" + i + ".png") : (spriteName + ".png")
                            ),
                            candidate.TextureGroupName, frameIndex: OutputIndex((int)i)
                        );
                    }
                }
                else
                {
                    MagickReadSettings settings = new()
                    {
                        ColorSpace = ColorSpace.sRGB,
                    };
                    MagickImage img = new(fi.FullName);
                    add_source(img, fi.FullName, candidate.TextureGroupName, frameIndex: OutputIndex(sourceIndex));
                }
            }
        }
        }
    }

    private void add_source(MagickImage img, string fullName, string textureGroupName, SpriteFrameGeometry geometry = null,
        int? frameIndex = null)
    {
        importState.ImagesToCleanup.Add(img);
        if (frameIndex.HasValue && (frameIndex.Value < 0 || img.Width > AtlasSize || img.Height > AtlasSize))
            throw new InvalidDataException(fullName);
        if (geometry != null && (img.Width != geometry.TargetWidth || img.Height != geometry.TargetHeight ||
            img.Width > AtlasSize || img.Height > AtlasSize))
            throw new InvalidDataException(fullName);
        if (img.Width <= AtlasSize && img.Height <= AtlasSize)
        {
            TextureInfo ti = new TextureInfo();

            if (!Sources.Add(fullName))
            {
                throw new ScriptException(
                    Path.GetFileNameWithoutExtension(fullName) +
                    " as a frame already exists (possibly due to having multiple types of sprite images named the same). Script has been stopped."
                );
            }

            ti.Source = fullName;
            ti.FrameIndexOverride = frameIndex;
            ti.TextureGroupName = string.IsNullOrWhiteSpace(textureGroupName) ? null : textureGroupName;
            ti.BoundingWidth = geometry?.BoundingWidth ?? (int)img.Width;
            ti.BoundingHeight = geometry?.BoundingHeight ?? (int)img.Height;

            // GameMaker doesn't trim tilesets. I assume it didn't trim backgrounds too
            ti.TargetX = geometry?.TargetX ?? 0;
            ti.TargetY = geometry?.TargetY ?? 0;
            if (geometry == null && get_sprite_type(ti.Source, importState.DroppedFiles != null) != SpriteType.Background)
            {
                img.BorderColor = MagickColors.Transparent;
                img.BackgroundColor = MagickColors.Transparent;
                img.Border(1);
                IMagickGeometry? bbox = img.BoundingBox;
                if (bbox is not null)
                {
                    ti.TargetX = bbox.X - 1;
                    ti.TargetY = bbox.Y - 1;
                    // yes, .Trim() mutates the image...
                    // it doesn't really matter though since it isn't written back or anything
                    img.Trim();
                }
                else
                {
                    // Empty sprites should be 1x1
                    ti.TargetX = 0;
                    ti.TargetY = 0;
                    img.Crop(1, 1);
                }
                img.ResetPage();
            }
            ti.Width = (int)img.Width;
            ti.Height = (int)img.Height;
            ti.Image = img;

            SourceTextures.Add(ti);

            Log.WriteLine("Added " + fullName);
        }
        else
        {
            Error.WriteLine(fullName + " is too large to fix in the atlas. Skipping!");
        }
    }

    private void split_horizontal(Node _ToSplit, int _Width, int _Height, List<Node> _List)
    {
        Node n1 = new Node();
        n1.Bounds.X = _ToSplit.Bounds.X + _Width + Padding;
        n1.Bounds.Y = _ToSplit.Bounds.Y;
        n1.Bounds.Width = _ToSplit.Bounds.Width - _Width - Padding;
        n1.Bounds.Height = _Height;
        n1.SplitType = SplitType.Vertical;
        Node n2 = new Node();
        n2.Bounds.X = _ToSplit.Bounds.X;
        n2.Bounds.Y = _ToSplit.Bounds.Y + _Height + Padding;
        n2.Bounds.Width = _ToSplit.Bounds.Width;
        n2.Bounds.Height = _ToSplit.Bounds.Height - _Height - Padding;
        n2.SplitType = SplitType.Horizontal;
        if (n1.Bounds.Width > 0 && n1.Bounds.Height > 0)
            _List.Add(n1);
        if (n2.Bounds.Width > 0 && n2.Bounds.Height > 0)
            _List.Add(n2);
    }

    private void split_vertical(Node _ToSplit, int _Width, int _Height, List<Node> _List)
    {
        Node n1 = new Node();
        n1.Bounds.X = _ToSplit.Bounds.X + _Width + Padding;
        n1.Bounds.Y = _ToSplit.Bounds.Y;
        n1.Bounds.Width = _ToSplit.Bounds.Width - _Width - Padding;
        n1.Bounds.Height = _ToSplit.Bounds.Height;
        n1.SplitType = SplitType.Vertical;
        Node n2 = new Node();
        n2.Bounds.X = _ToSplit.Bounds.X;
        n2.Bounds.Y = _ToSplit.Bounds.Y + _Height + Padding;
        n2.Bounds.Width = _Width;
        n2.Bounds.Height = _ToSplit.Bounds.Height - _Height - Padding;
        n2.SplitType = SplitType.Horizontal;
        if (n1.Bounds.Width > 0 && n1.Bounds.Height > 0)
            _List.Add(n1);
        if (n2.Bounds.Width > 0 && n2.Bounds.Height > 0)
            _List.Add(n2);
    }

    private TextureInfo find_best_fit(Node _Node, List<TextureInfo> _Textures)
    {
        TextureInfo bestFit = null;
        float nodeArea = _Node.Bounds.Width * _Node.Bounds.Height;
        float maxCriteria = 0.0f;
        foreach (TextureInfo ti in _Textures)
        {
            switch (FitHeuristic)
            {
                // Max of Width and Height ratios
                case BestFitHeuristic.MaxOneAxis:
                    if (ti.Width <= _Node.Bounds.Width && ti.Height <= _Node.Bounds.Height)
                    {
                        float wRatio = (float)ti.Width / (float)_Node.Bounds.Width;
                        float hRatio = (float)ti.Height / (float)_Node.Bounds.Height;
                        float ratio = wRatio > hRatio ? wRatio : hRatio;
                        if (ratio > maxCriteria)
                        {
                            maxCriteria = ratio;
                            bestFit = ti;
                        }
                    }
                    break;
                // Maximize Area coverage
                case BestFitHeuristic.Area:
                    if (ti.Width <= _Node.Bounds.Width && ti.Height <= _Node.Bounds.Height)
                    {
                        float textureArea = ti.Width * ti.Height;
                        float coverage = textureArea / nodeArea;
                        if (coverage > maxCriteria)
                        {
                            maxCriteria = coverage;
                            bestFit = ti;
                        }
                    }
                    break;
            }
        }
        return bestFit;
    }

    private List<TextureInfo> layout_atlas(List<TextureInfo> _Textures, Atlas _Atlas)
    {
        List<Node> freeList = new List<Node>();
        List<TextureInfo> textures = new List<TextureInfo>();
        _Atlas.Nodes = new List<Node>();
        textures = _Textures.ToList();
        Node root = new Node();
        root.Bounds.Width = _Atlas.Width;
        root.Bounds.Height = _Atlas.Height;
        root.SplitType = SplitType.Horizontal;
        freeList.Add(root);
        while (freeList.Count > 0 && textures.Count > 0)
        {
            Node node = freeList[0];
            freeList.RemoveAt(0);
            TextureInfo bestFit = find_best_fit(node, textures);
            if (bestFit != null)
            {
                if (node.SplitType == SplitType.Horizontal)
                {
                    split_horizontal(node, bestFit.Width, bestFit.Height, freeList);
                }
                else
                {
                    split_vertical(node, bestFit.Width, bestFit.Height, freeList);
                }
                node.Texture = bestFit;
                node.Bounds.Width = bestFit.Width;
                node.Bounds.Height = bestFit.Height;
                textures.Remove(bestFit);
            }
            _Atlas.Nodes.Add(node);
        }
        return textures;
    }

    private MagickImage create_atlas_image(Atlas _Atlas)
    {
        MagickImage img = new(MagickColors.Transparent, (uint)_Atlas.Width, (uint)_Atlas.Height);
        foreach (Node n in _Atlas.Nodes)
        {
            if (n.Texture is not null)
            {
                using IMagickImage<byte> resizedSourceImg = TextureWorker.ResizeImage(n.Texture.Image, n.Bounds.Width, n.Bounds.Height);
                img.Composite(resizedSourceImg, n.Bounds.X, n.Bounds.Y, CompositeOperator.Copy);
            }
        }
        return img;
    }
}

public static SpriteType get_sprite_type(string path, bool dropped = false)
{
    if (dropped)
        return SpriteType.Sprite;
    string folderPath = Path.GetDirectoryName(path);
    string folderName = new DirectoryInfo(folderPath).Name;
    string lowerName = folderName.ToLower();

    if (lowerName == "backgrounds" || lowerName == "background")
    {
        return SpriteType.Background;
    }
    else if (lowerName == "fonts" || lowerName == "font")
    {
        return SpriteType.Font;
    }
    else if (lowerName == "sprites" || lowerName == "sprite")
    {
        return SpriteType.Sprite;
    }
    return SpriteType.Unknown;
}

string check_validity()
{
    // Get import folder
    string importFolder = importState.DroppedFiles != null ? Path.GetDirectoryName(importState.DroppedFiles[0]) :
        importState.DroppedFolder ?? PromptChooseDirectory();
    if (string.IsNullOrWhiteSpace(importFolder))
    {
        throw new ScriptCancelledException("The import folder was not set.");
    }

    if (importState.DroppedFiles == null)
        importState.SpritePackageMetadata = load_package_metadata(importFolder);

    //Stop the script if there's missing sprite entries or w/e.
    bool hadMessage = false;
    bool hadFramelessMessage = importState.DroppedFiles != null;
    string[] dirFiles = (importState.DroppedFiles ?? Directory.GetFiles(importFolder, "*.png", SearchOption.AllDirectories))
        .Where(file => Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase) && !is_auxiliary_file(file))
        .ToArray();
    foreach (string file in dirFiles)
    {
        string FileNameWithExtension = Path.GetFileName(file);
        string stripped = Path.GetFileNameWithoutExtension(file);
        int lastUnderscore = stripped.LastIndexOf('_');
        string spriteName = "";

        SpriteType spriteType = get_sprite_type(file, importState.DroppedFiles != null);

        if ((spriteType != SpriteType.Sprite) && (spriteType != SpriteType.Background))
        {
            if (!hadMessage)
            {
                hadMessage = true;
                // this is annoying
                /*importState.ImportAsSprite = ScriptQuestion(FileNameWithExtension + @" is in an incorrectly-named folder (valid names being ""Sprites"" and ""Backgrounds""). Would you like to import these images as sprites?
Pressing ""No"" will cause the program to ignore these images.");*/
                importState.ImportAsSprite = true;
            }

            if (!importState.ImportAsSprite)
            {
                continue;
            }
            else
            {
                spriteType = SpriteType.Sprite;
            }
        }

        // Check for duplicate filenames
        string[] dupFiles = (importState.DroppedFiles == null
            ? Directory.GetFiles(importFolder, FileNameWithExtension, SearchOption.AllDirectories)
            : importState.DroppedFiles.Where(path => string.Equals(Path.GetFileName(path), FileNameWithExtension, StringComparison.OrdinalIgnoreCase)).ToArray())
            .Where(path => !is_auxiliary_file(path))
            .ToArray();
        if (dupFiles.Length > 1)
            throw new ScriptException("Duplicate file detected. There are " + dupFiles.Length + " files named: " + FileNameWithExtension);

        // Sprites can have multiple frames! Do some sprite-specific checking.
        if (spriteType == SpriteType.Sprite)
        {
            Match stripMatch = Regex.Match(stripped, @"(.*)_strip(\d+)");
            if (stripMatch.Success)
            {
                string frameCountStr = stripMatch.Groups[2].Value;

                int frames;
                try
                {
                    frames = Int32.Parse(frameCountStr);
                }
                catch
                {
                    throw new ScriptException(FileNameWithExtension + " has an invalid strip numbering scheme. Script has been stopped.");
                }
                if (frames <= 0)
                {
                    throw new ScriptException(FileNameWithExtension + " has 0 frames. Script has been stopped.");
                }

                // Probably a valid strip, can continue
                continue;
            }

            try
            {
                spriteName = stripped.Substring(0, lastUnderscore);

                // Check if the frame number is a valid string or not
                Int32.Parse(stripped.Substring(lastUnderscore + 1));
            }
            catch
            {
                if (!hadFramelessMessage)
                {
                    importState.ImportFrameless = ScriptQuestion(FileNameWithExtension + @" does not seem to have a frame number or count. Import this image as a single-frame sprite named " + stripped + @"?
Pressing ""No"" will cause the program to ignore these images.");
                    hadFramelessMessage = true;
                }
                if (importState.ImportFrameless)
                {
                    spriteName = stripped;
                }
                else
                {
                    continue;
                }
            }

            // If the sprite doesn't have an underscore, don't bother trying to parse it since it'll be single-frame anyways
            int frame = 0;
            if (spriteName != stripped)
            {
                Int32 validFrameNumber = 0;
                try
                {
                    validFrameNumber = Int32.Parse(stripped.Substring(lastUnderscore + 1));
                }
                catch
                {
                    if (!hadFramelessMessage)
                    {
                        importState.ImportFrameless = ScriptQuestion(FileNameWithExtension + @" does not seem to have a frame number or count. Import this image as a single-frame sprite named " + stripped + @"?
	Pressing ""No"" will cause the program to ignore these images.");
                        hadFramelessMessage = true;
                    }
                    if (importState.ImportFrameless)
                    {
                        spriteName = stripped;
                    }
                    else
                    {
                        continue;
                    }
                    // throw new ScriptException("The index of " + FileNameWithExtension + " could not be determined.");
                }
                try
                {
                    frame = Int32.Parse(stripped.Substring(lastUnderscore + 1));
                }
                catch
                {
                    throw new ScriptException(FileNameWithExtension + " is using letters instead of numbers. The script has stopped for your own protection.");
                }
            }

            int prevframe = 0;
            if (frame > 0)
            {
                prevframe = (frame - 1);
            }
            else if (frame < 0)
            {
                throw new ScriptException(spriteName + " is using an invalid numbering scheme. The script has stopped for your own protection.");
            }
            else
            {
                continue;
            }
            string prevFrameName = spriteName + "_" + prevframe.ToString() + ".png";
            string[] previousFrameFiles = (importState.DroppedFiles == null
                ? Directory.GetFiles(importFolder, prevFrameName, SearchOption.AllDirectories)
                : importState.DroppedFiles.Where(path => string.Equals(Path.GetFileName(path), prevFrameName, StringComparison.OrdinalIgnoreCase)).ToArray())
                .Where(path => !is_auxiliary_file(path))
                .ToArray();
            if (previousFrameFiles.Length < 1)
            {
                if (frame == 1)
                {
                    spritesStartAt1.Add(spriteName);
                }
                else
                {
                    throw new ScriptException(spriteName + " is missing one or more indexes. The detected missing index is: " + prevFrameName);
                }
            }
        }
    }
    return importFolder;
}

public static class MewMewDarkWinForms
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    public static void apply_title_bar(Form form)
    {
        try
        {
            int enabled = 1;
            int size = Marshal.SizeOf(typeof(int));
            // 20 is DWMWA_USE_IMMERSIVE_DARK_MODE on current Windows; 19 covers older Windows 10 builds.
            if (DwmSetWindowAttribute(form.Handle, 20, ref enabled, size) != 0)
                DwmSetWindowAttribute(form.Handle, 19, ref enabled, size);
        }
        catch
        {
            // Non-Windows / older DWM: the controls still use the dark theme.
        }
    }
}

public class SpriteFrameGeometry
{
    public int TargetX;
    public int TargetY;
    public int TargetWidth;
    public int TargetHeight;
    public int BoundingWidth;
    public int BoundingHeight;
}

public class SpritePackageInfo
{
    public JsonElement Metadata;
    public string PackageFolder;
    public HashSet<string> AuxiliaryFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public SpriteFrameGeometry get_frame_geometry(string file)
    {
        if (!Metadata.TryGetProperty("frameGeometry", out JsonElement frames))
            return null;
        if (frames.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(file);

        string fullFile = Path.GetFullPath(file);
        string root = Path.GetFullPath(PackageFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        SpriteFrameGeometry geometry = null;
        foreach (JsonElement frame in frames.EnumerateArray())
        {
            string relative = frame.GetProperty("file").GetString();
            string path = Path.GetFullPath(Path.Combine(PackageFolder, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(relative);
            if (!string.Equals(path, fullFile, StringComparison.OrdinalIgnoreCase))
                continue;
            if (geometry != null)
                throw new InvalidDataException(file);

            geometry = new SpriteFrameGeometry
            {
                TargetX = frame.GetProperty("targetX").GetInt32(),
                TargetY = frame.GetProperty("targetY").GetInt32(),
                TargetWidth = frame.GetProperty("targetWidth").GetInt32(),
                TargetHeight = frame.GetProperty("targetHeight").GetInt32(),
                BoundingWidth = frame.GetProperty("boundingWidth").GetInt32(),
                BoundingHeight = frame.GetProperty("boundingHeight").GetInt32()
            };
            if (geometry.TargetX < 0 || geometry.TargetY < 0 ||
                geometry.TargetWidth < 1 || geometry.TargetHeight < 1 ||
                geometry.BoundingWidth < 1 || geometry.BoundingHeight < 1 ||
                geometry.TargetX > ushort.MaxValue || geometry.TargetY > ushort.MaxValue ||
                geometry.TargetWidth > ushort.MaxValue || geometry.TargetHeight > ushort.MaxValue ||
                geometry.BoundingWidth > ushort.MaxValue || geometry.BoundingHeight > ushort.MaxValue)
                throw new InvalidDataException(file);
        }
        return geometry;
    }
}

public class ImportCandidate
{
    public bool Include = true;
    public string Name;
    public SpriteType Type;
    public string Format;
    public int FrameCount;
    public int[] SelectedFrames;
    public string TextureGroupName;
    public List<string> SourceFiles = new List<string>();
    public System.Drawing.Image Thumbnail;
}

string format_frames(ImportCandidate candidate)
{
    string unit = candidate.FrameCount == 1 ? "frame" : "frames";
    string label = candidate.FrameCount + " " + unit;
    if (candidate.Format == "PNG strip")
        return label + " (strip)";
    if (candidate.Format == "GIF")
        return label + " (GIF)";
    return label;
}

List<ImportCandidate> review_candidates(string root)
{
    List<ImportCandidate> candidates = build_candidates(root);
    if (candidates.Count == 0)
        throw new ScriptCancelledException("No importable graphics were found in the selected folder.");

    List<string> textureGroups = new List<string>();
    if (Data.TextureGroupInfo is not null)
    {
        foreach (UndertaleTextureGroupInfo group in Data.TextureGroupInfo)
            if (group?.Name?.Content is string name && !string.IsNullOrWhiteSpace(name))
                textureGroups.Add(name);
    }
    textureGroups.Sort(StringComparer.OrdinalIgnoreCase);

    string[] selectedGroups = candidates.Select(c => c.TextureGroupName).ToArray();
    var uniqueSprites = candidates.Where(c => c.Type == SpriteType.Sprite)
        .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        .Where(group => group.Count() == 1)
        .Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
    int[][] selectedFrames = candidates.Select(c => can_select_frames(c, uniqueSprites)
        ? Enumerable.Range(0, c.FrameCount).ToArray() : null).ToArray();
    int[] selectedIndices;
    try
    {
        selectedIndices = GitCollaborationWindow.review_graphics_import(
            "Review Graphics Import", root,
            candidates.Select(c => c.Name).ToArray(),
            candidates.Select(c => c.Type + ": " + format_frames(c)).ToArray(),
            candidates.Select(c => (c.Type == SpriteType.Sprite
                ? Data.Sprites.ByName(c.Name) != null
                : Data.Backgrounds.ByName(c.Name) != null) ? "Replace" : "Create").ToArray(),
            candidates.Select(c => (Func<string>)(() => c.Name + Environment.NewLine +
                format_frames(c) + Environment.NewLine +
                string.Join(Environment.NewLine, c.SourceFiles.Select(f => relative_display_path(root, f))))).ToArray(),
            candidates.Select(c => c.SourceFiles.ToArray()).ToArray(),
            candidates.Select(c => c.Format == "PNG strip" ? c.FrameCount : 1).ToArray(),
            textureGroups.ToArray(), selectedGroups, selectedFrames,
            candidates.Select(c => c.Type == SpriteType.Sprite
                ? (object)Data.Sprites.ByName(c.Name)
                : (object)Data.Backgrounds.ByName(c.Name)).ToArray());
    }
    finally
    {
        dispose_thumbnails(candidates);
    }
    if (selectedIndices is null || selectedIndices.Length == 0)
        throw new ScriptCancelledException("Graphics import cancelled.");
    List<ImportCandidate> selected = new List<ImportCandidate>();
    var included = new HashSet<int>(selectedIndices);
    for (int i = 0; i < candidates.Count; i++)
    {
        candidates[i].Include = included.Contains(i);
        candidates[i].TextureGroupName = selectedGroups[i];
        if (candidates[i].Include)
        {
            if (selectedFrames[i] is int[] frames && frames.Length != candidates[i].FrameCount)
            {
                if (frames.Length == 0 || !frames.SequenceEqual(frames.Distinct().OrderBy(index => index)) ||
                    frames.Any(index => index < 0 || index >= candidates[i].FrameCount) ||
                    Data.Sprites.ByName(candidates[i].Name) != null)
                    throw new InvalidDataException(candidates[i].Name);
                candidates[i].SelectedFrames = frames;
            }
            selected.Add(candidates[i]);
        }
    }
    return selected;
}

bool can_select_frames(ImportCandidate candidate, HashSet<string> uniqueSprites)
{
    if (candidate.Type != SpriteType.Sprite || candidate.FrameCount <= 1 ||
        !uniqueSprites.Contains(candidate.Name) || Data.Sprites.ByName(candidate.Name) != null ||
        candidate.SourceFiles.Any(path => get_sprite_type(path, importState.DroppedFiles != null) != SpriteType.Sprite &&
            !(get_sprite_type(path, importState.DroppedFiles != null) == SpriteType.Unknown && importState.ImportAsSprite)))
        return false;
    if (!importState.SpritePackageMetadata.TryGetValue(candidate.Name, out SpritePackageInfo package))
        return true;
    JsonElement metadata = package.Metadata;
    if (candidate.Format != "PNG frames" || candidate.SourceFiles.Count != candidate.FrameCount ||
        !candidate.SourceFiles.Select(frame_sort_key).SequenceEqual(Enumerable.Range(0, candidate.FrameCount).Select(i => (long)i)) ||
        !metadata.TryGetProperty("frameCount", out JsonElement frameCount) ||
        !frameCount.TryGetInt32(out int declaredCount) || declaredCount != candidate.FrameCount)
        return false;
    if (!metadata.TryGetProperty("collisionMasks", out JsonElement masks))
        return true;
    if (masks.ValueKind != JsonValueKind.Array)
        return false;
    int count = masks.GetArrayLength();
    if (metadata.TryGetProperty("collisionMaskCount", out JsonElement maskCount) &&
        (!maskCount.TryGetInt32(out count) || count != masks.GetArrayLength()))
        return false;
    return count == 0 || count == 1 || count == candidate.FrameCount;
}

List<ImportCandidate> build_candidates(string root)
{
    Dictionary<string, ImportCandidate> candidates = new Dictionary<string, ImportCandidate>(StringComparer.OrdinalIgnoreCase);
    foreach (string file in importState.DroppedFiles ?? Directory.GetFiles(root, "*", SearchOption.AllDirectories))
    {
        if (is_auxiliary_file(file))
            continue;
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext != ".png" && ext != ".gif")
            continue;

        SpriteType type = get_sprite_type(file, importState.DroppedFiles != null);
        if (importState.ImportAsSprite && (type == SpriteType.Unknown || type == SpriteType.Font))
            type = SpriteType.Sprite;
        string stripped = Path.GetFileNameWithoutExtension(file);
        string name = stripped;
        string mode;
        int frames = 1;

        if (type == SpriteType.Sprite)
        {
            Match strip = Regex.Match(stripped, @"^(.*)_strip(\d+)$", RegexOptions.IgnoreCase);
            if (strip.Success)
            {
                name = strip.Groups[1].Value;
                frames = Math.Max(1, Int32.Parse(strip.Groups[2].Value));
                mode = "strip:" + file;
            }
            else if (ext == ".gif")
            {
                using MagickImageCollection gif = new MagickImageCollection(file);
                frames = Math.Max(1, gif.Count);
                mode = "gif:" + file;
            }
            else
            {
                Match numbered = Regex.Match(stripped, @"^(.*)_(\d+)$");
                if (numbered.Success)
                {
                    name = numbered.Groups[1].Value;
                    mode = "frames:" + name;
                }
                else
                {
                    if (!importState.ImportFrameless)
                        continue;
                    mode = "single:" + file;
                }
            }
        }
        else
        {
            if (ext == ".gif")
            {
                using MagickImageCollection gif = new MagickImageCollection(file);
                frames = Math.Max(1, gif.Count);
            }
            mode = "background:" + file;
        }

        string key = type + "|" + name + "|" + mode;
        if (!candidates.TryGetValue(key, out ImportCandidate candidate))
        {
            candidate = new ImportCandidate()
            {
                Name = name,
                Type = type,
                Format = mode.StartsWith("frames:") ? "PNG frames" : mode.StartsWith("strip:") ? "PNG strip" : ext == ".gif" ? "GIF" : "PNG",
                FrameCount = frames,
                TextureGroupName = find_texture_group(type, name)
            };
            candidates[key] = candidate;
        }
        candidate.SourceFiles.Add(file);
        if (mode.StartsWith("frames:"))
            candidate.FrameCount = candidate.SourceFiles.Count;
    }

    List<ImportCandidate> result = candidates.Values.OrderBy(x => x.Type).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    if (importState.DroppedFiles != null)
    {
        var duplicate = result.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(x => x.Count() > 1);
        if (duplicate != null)
            throw new InvalidDataException(duplicate.Key);
    }
    foreach (ImportCandidate candidate in result)
    {
        candidate.SourceFiles = candidate.SourceFiles.OrderBy(frame_sort_key).ThenBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

    }
    return result;
}

long frame_sort_key(string path)
{
    string stripped = Path.GetFileNameWithoutExtension(path);
    Match match = Regex.Match(stripped, @"_(\d+)$");
    return match.Success && Int64.TryParse(match.Groups[1].Value, out long value) ? value : 0;
}

System.Drawing.Image create_thumbnail(string path, ImportCandidate candidate)
{
    try
    {
        using System.Drawing.Image source = System.Drawing.Image.FromFile(path);
        Rectangle sourceRect = new Rectangle(0, 0, source.Width, source.Height);
        Match strip = Regex.Match(Path.GetFileNameWithoutExtension(path), @"_strip(\d+)$", RegexOptions.IgnoreCase);
        if (strip.Success && Int32.TryParse(strip.Groups[1].Value, out int frames) && frames > 0 && source.Width >= frames)
            sourceRect.Width = Math.Max(1, source.Width / frames);

        Bitmap thumb = new Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(thumb);
        graphics.Clear(Color.Transparent);
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        double scale = Math.Min(60.0 / sourceRect.Width, 60.0 / sourceRect.Height);
        int width = Math.Max(1, (int)Math.Round(sourceRect.Width * scale));
        int height = Math.Max(1, (int)Math.Round(sourceRect.Height * scale));
        Rectangle dest = new Rectangle((64 - width) / 2, (64 - height) / 2, width, height);
        graphics.DrawImage(source, dest, sourceRect, GraphicsUnit.Pixel);
        return thumb;
    }
    catch
    {
        return new Bitmap(1, 1);
    }
}

void dispose_thumbnails(IEnumerable<ImportCandidate> candidates)
{
    foreach (ImportCandidate candidate in candidates)
    {
        candidate.Thumbnail?.Dispose();
        candidate.Thumbnail = null;
    }
}

string relative_display_path(string root, string file)
{
    try
    {
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullFile = Path.GetFullPath(file);
        return fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ? fullFile.Substring(fullRoot.Length) : fullFile;
    }
    catch
    {
        return file;
    }
}

string find_texture_group(SpriteType type, string name)
{
    if (Data.TextureGroupInfo is null || string.IsNullOrWhiteSpace(name))
        return null;
    if (type == SpriteType.Sprite)
    {
        UndertaleSprite sprite = Data.Sprites.ByName(name);
        if (sprite is null)
            return null;
        foreach (UndertaleTextureGroupInfo group in Data.TextureGroupInfo)
            if (group?.Sprites is not null && group.Sprites.Any(x => x?.Resource == sprite))
                return group.Name?.Content;
    }
    else if (type == SpriteType.Background)
    {
        UndertaleBackground background = Data.Backgrounds.ByName(name);
        if (background is null)
            return null;
        foreach (UndertaleTextureGroupInfo group in Data.TextureGroupInfo)
            if (group?.Tilesets is not null && group.Tilesets.Any(x => x?.Resource == background))
                return group.Name?.Content;
    }
    return null;
}

void assign_sprite_group(UndertaleSprite sprite, string groupName)
{
    if (sprite is null || Data.TextureGroupInfo is null)
        return;
    foreach (UndertaleTextureGroupInfo group in Data.TextureGroupInfo)
    {
        if (group?.Sprites is null)
            continue;
        for (int i = group.Sprites.Count - 1; i >= 0; i--)
            if (group.Sprites[i]?.Resource == sprite)
                group.Sprites.RemoveAt(i);
    }
    if (!string.IsNullOrWhiteSpace(groupName))
    {
        UndertaleTextureGroupInfo group = Data.TextureGroupInfo.ByName(groupName);
        if (group is not null)
            group.Sprites.Add(new() { Resource = sprite });
    }
}

void assign_background_group(UndertaleBackground background, string groupName)
{
    if (background is null || Data.TextureGroupInfo is null)
        return;
    foreach (UndertaleTextureGroupInfo group in Data.TextureGroupInfo)
    {
        if (group?.Tilesets is null)
            continue;
        for (int i = group.Tilesets.Count - 1; i >= 0; i--)
            if (group.Tilesets[i]?.Resource == background)
                group.Tilesets.RemoveAt(i);
    }
    if (!string.IsNullOrWhiteSpace(groupName))
    {
        UndertaleTextureGroupInfo group = Data.TextureGroupInfo.ByName(groupName);
        if (group is not null)
            group.Tilesets.Add(new() { Resource = background });
    }
}


Dictionary<string, SpritePackageInfo> load_package_metadata(string root)
{
    Dictionary<string, SpritePackageInfo> result = new Dictionary<string, SpritePackageInfo>(StringComparer.OrdinalIgnoreCase);
    foreach (string path in Directory.GetFiles(root, "metadata.json", SearchOption.AllDirectories))
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement meta = doc.RootElement;
            if (!meta.TryGetProperty("format", out JsonElement fmt) || fmt.GetString() != "MewMewModTool.AssetPackage") continue;
            if (!meta.TryGetProperty("assetType", out JsonElement type) || !string.Equals(type.GetString(), "sprite", StringComparison.OrdinalIgnoreCase)) continue;
            if (!meta.TryGetProperty("name", out JsonElement nameEl)) continue;
            string name = nameEl.GetString();
            if (string.IsNullOrWhiteSpace(name)) continue;
            SpritePackageInfo info = new SpritePackageInfo()
            {
                Metadata = meta.Clone(),
                PackageFolder = Path.GetDirectoryName(path)
            };
            if (meta.TryGetProperty("collisionMasks", out JsonElement masks) && masks.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement mask in masks.EnumerateArray())
                {
                    if (!mask.TryGetProperty("file", out JsonElement fileEl) || fileEl.ValueKind != JsonValueKind.String)
                        continue;
                    if (try_resolve_package_path(info.PackageFolder, fileEl.GetString(), out string resolved))
                        info.AuxiliaryFiles.Add(resolved);
                }
            }
            result[name] = info;
        }
        catch { }
    }
    return result;
}

bool is_auxiliary_file(string path)
{
    if (string.IsNullOrWhiteSpace(path)) return false;
    string full;
    try { full = Path.GetFullPath(path); }
    catch { return false; }
    foreach (SpritePackageInfo info in importState.SpritePackageMetadata.Values)
        if (info.AuxiliaryFiles.Contains(full))
            return true;
    return false;
}

bool try_resolve_package_path(string packageFolder, string relativePath, out string resolved)
{
    resolved = null;
    if (string.IsNullOrWhiteSpace(packageFolder) || string.IsNullOrWhiteSpace(relativePath)) return false;
    try
    {
        string basePath = Path.GetFullPath(packageFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(packageFolder, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(basePath, StringComparison.OrdinalIgnoreCase)) return false;
        resolved = candidate;
        return true;
    }
    catch { return false; }
}

List<string> apply_package_metadata(Dictionary<string, SpritePackageInfo> metadata,
    Dictionary<string, int[]> partialSpriteFrames)
{
    List<string> warnings = new List<string>();
    foreach (var pair in metadata)
    {
        UndertaleSprite sprite = Data.Sprites.ByName(pair.Key);
        if (sprite is null)
        {
            warnings.Add("Sprite '" + pair.Key + "' was not created/found.");
            continue;
        }
        SpritePackageInfo info = pair.Value;
        partialSpriteFrames.TryGetValue(pair.Key, out int[] selectedFrames);
        JsonElement root = info.Metadata;
        if (root.TryGetProperty("properties", out JsonElement props) && props.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in props.EnumerateObject())
            {
                if (!try_set_property(sprite, prop.Name, prop.Value, out string error) && error is not null)
                    warnings.Add(pair.Key + "." + prop.Name + ": " + error);
            }
        }
        if (root.TryGetProperty("textureGroup", out JsonElement groupEl))
        {
            string groupName = groupEl.ValueKind == JsonValueKind.Null ? null : groupEl.GetString();
            if (!string.IsNullOrWhiteSpace(groupName) && Data.TextureGroupInfo?.ByName(groupName) is null)
                warnings.Add(pair.Key + " references missing texture group '" + groupName + "'.");
            else
                assign_sprite_group(sprite, groupName);
        }
        if (root.TryGetProperty("nullFrames", out JsonElement nullFrames) && nullFrames.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement frameEl in nullFrames.EnumerateArray())
            {
                int frame = frameEl.GetInt32();
                if (selectedFrames != null)
                    frame = Array.IndexOf(selectedFrames, frame);
                if (frame >= 0 && frame < sprite.Textures.Count)
                    sprite.Textures[frame] = new UndertaleSprite.TextureEntry();
            }
        }
        restore_collision_masks(sprite, info, warnings, selectedFrames);
        Project?.MarkAssetForExport(sprite);
    }
    return warnings;
}

void restore_collision_masks(UndertaleSprite sprite, SpritePackageInfo info, List<string> warnings,
    int[] selectedFrames)
{
    JsonElement root = info.Metadata;
    if (!root.TryGetProperty("collisionMasks", out JsonElement masks) || masks.ValueKind != JsonValueKind.Array)
        return; // v1 package: preserve the importer's existing/generated masks.

    int expectedCount = masks.GetArrayLength();
    if (root.TryGetProperty("collisionMaskCount", out JsonElement countEl) && countEl.ValueKind == JsonValueKind.Number)
        expectedCount = countEl.GetInt32();
    if (expectedCount < 0)
    {
        warnings.Add(sprite.Name.Content + ": invalid collisionMaskCount.");
        return;
    }
    if (expectedCount == 0)
    {
        sprite.CollisionMasks.Clear();
        return;
    }

    Dictionary<int, JsonElement> entries = new Dictionary<int, JsonElement>();
    foreach (JsonElement entry in masks.EnumerateArray())
    {
        if (!entry.TryGetProperty("index", out JsonElement indexEl) || indexEl.ValueKind != JsonValueKind.Number)
            continue;
        entries[indexEl.GetInt32()] = entry;
    }

    (int expectedWidth, int expectedHeight) = sprite.CalculateMaskDimensions(Data);
    List<byte[]> restoredData = new List<byte[]>();
    IEnumerable<int> maskIndices = selectedFrames != null && expectedCount > 1
        ? selectedFrames : Enumerable.Range(0, expectedCount);
    foreach (int i in maskIndices)
    {
        if (!entries.TryGetValue(i, out JsonElement entry))
        {
            warnings.Add(sprite.Name.Content + ": collision mask manifest is missing index " + i + ". Existing masks were left unchanged.");
            return;
        }

        int width = entry.TryGetProperty("width", out JsonElement widthEl) ? widthEl.GetInt32() : expectedWidth;
        int height = entry.TryGetProperty("height", out JsonElement heightEl) ? heightEl.GetInt32() : expectedHeight;
        if (width <= 0 || height <= 0)
        {
            width = expectedWidth;
            height = expectedHeight;
        }
        if (width != expectedWidth || height != expectedHeight)
        {
            warnings.Add(sprite.Name.Content + ": collision mask " + i + " metadata is " + width + "x" + height +
                " but the restored sprite requires " + expectedWidth + "x" + expectedHeight + ". Existing masks were left unchanged.");
            return;
        }

        bool hasData = !entry.TryGetProperty("hasData", out JsonElement hasDataEl) || hasDataEl.GetBoolean();
        if (!hasData)
        {
            restoredData.Add(null);
            continue;
        }

        if (!entry.TryGetProperty("file", out JsonElement fileEl) || fileEl.ValueKind != JsonValueKind.String ||
            !try_resolve_package_path(info.PackageFolder, fileEl.GetString(), out string maskPath) || !File.Exists(maskPath))
        {
            warnings.Add(sprite.Name.Content + ": collision mask " + i + " file is missing. Existing masks were left unchanged.");
            return;
        }
        (int imageWidth, int imageHeight) = TextureWorker.GetImageSizeFromFile(maskPath);
        if (imageWidth != expectedWidth || imageHeight != expectedHeight)
        {
            warnings.Add(sprite.Name.Content + ": collision mask " + i + " is " + imageWidth + "x" + imageHeight +
                " but the restored sprite requires " + expectedWidth + "x" + expectedHeight + ". Existing masks were left unchanged.");
            return;
        }
        restoredData.Add(TextureWorker.ReadMaskData(maskPath, expectedWidth, expectedHeight));
    }

    // Match UTMT's native ImportMasks.csx path. NewMaskEntry(Data) creates the
    // version-appropriate mask representation for this sprite/GameMaker data.
    sprite.CollisionMasks.Clear();
    foreach (byte[] data in restoredData)
    {
        UndertaleSprite.MaskEntry mask = sprite.NewMaskEntry(Data);
        mask.Data = data;
        sprite.CollisionMasks.Add(mask);
    }
}

bool try_set_property(object target, string propertyName, JsonElement value, out string error)
{
    error = null;
    try
    {
        PropertyInfo prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (prop is null || !prop.CanWrite)
        {
            error = "property is not writable in this UTMT version";
            return false;
        }
        Type type = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
        object converted;
        if (value.ValueKind == JsonValueKind.Null) converted = null;
        else if (type.IsEnum) converted = Enum.ToObject(type, value.GetInt32());
        else if (type == typeof(bool)) converted = value.GetBoolean();
        else if (type == typeof(string)) converted = value.GetString();
        else if (type == typeof(float)) converted = (float)value.GetDouble();
        else if (type == typeof(double)) converted = value.GetDouble();
        else if (type == typeof(decimal)) converted = value.GetDecimal();
        else if (type == typeof(int)) converted = value.GetInt32();
        else if (type == typeof(uint)) converted = value.GetUInt32();
        else if (type == typeof(short)) converted = value.GetInt16();
        else if (type == typeof(ushort)) converted = value.GetUInt16();
        else if (type == typeof(byte)) converted = value.GetByte();
        else if (type == typeof(sbyte)) converted = (sbyte)value.GetInt32();
        else if (type == typeof(long)) converted = value.GetInt64();
        else if (type == typeof(ulong)) converted = value.GetUInt64();
        else converted = Convert.ChangeType(value.ToString(), type, CultureInfo.InvariantCulture);
        prop.SetValue(target, converted);
        return true;
    }
    catch (Exception ex)
    {
        error = ex.Message;
        return false;
    }
}

public void offset_result()
{
    Form form = new Form()
    {
        Size = new Size(300, 200),
        Text = "Select Sprite Parameters",
        FormBorderStyle = FormBorderStyle.FixedDialog,
        MaximizeBox = false,
        MinimizeBox = false,
        StartPosition = FormStartPosition.CenterScreen,
        AutoScaleMode = AutoScaleMode.Dpi,
        AutoScaleDimensions = new Size(96, 96),
    };

    Func<int, int, Size> logicalSize = (w, h) => form.LogicalToDeviceUnits(new Size(w, h));

    // for some reason the labels cover eachother on hi-dpi screens,
    // so this is a bit of a hack for that
    int labelCover = 3;

    Label label1 = new Label();
    label1.Location = new Point(5, 15);
    label1.Text = "Animation Speed:";
    label1.Size = logicalSize(110, 30 - labelCover);
    form.Controls.Add(label1);

    TextBox textBox = new System.Windows.Forms.TextBox();
    textBox.Enabled = Data.IsGameMaker2();
    textBox.AcceptsReturn = false;
    textBox.AcceptsTab = false;
    textBox.AutoSize = true;
    textBox.Multiline = false;
    textBox.Text = "1";
    textBox.Name = "Animation Speed";
    textBox.Location = new Point(label1.Width + 5, 15);
    textBox.Size = logicalSize(30, 30);
    textBox.Anchor = AnchorStyles.Right;
    form.Controls.Add(textBox);

    Label label2 = new Label();
    label2.Location = new Point(5, 20 + textBox.Height);
    label2.Text = "Playback Type:";
    label2.Size = logicalSize(110, 30 - labelCover);
    form.Controls.Add(label2);

    ComboBox comboBox = new ComboBox();
    comboBox.Enabled = Data.IsGameMaker2();
    comboBox.Name = "Playback Type";
    comboBox.DropDownStyle = ComboBoxStyle.DropDownList;
    comboBox.Location = new Point(label2.Width + 5, 20 + textBox.Height);
    comboBox.Size = logicalSize(160, 30);
    comboBox.Anchor = AnchorStyles.Right;
    foreach (string play in playbacks)
        comboBox.Items.Add(play);
    int defaultSelection = comboBox.Items.IndexOf("Frames Per Game Frame");
    comboBox.SelectedIndex = defaultSelection == -1 ? 0 : defaultSelection;
    form.Controls.Add(comboBox);

    Label label3 = new Label();
    label3.Location = new Point(5, 25 + textBox.Height + comboBox.Height);
    label3.Text = "Origin Position:";
    label3.Size = logicalSize(110, 30 - labelCover);
    form.Controls.Add(label3);

    ComboBox comboBox2 = new ComboBox();
    comboBox2.Name = "Origin Position";
    comboBox2.DropDownStyle = ComboBoxStyle.DropDownList;
    comboBox2.Location = new Point(label2.Width + 5, 25 + textBox.Height + comboBox.Height);
    comboBox2.Size = logicalSize(160, 30);
    comboBox2.Anchor = AnchorStyles.Right;
    foreach (string off in offsets)
        comboBox2.Items.Add(off);
    int defaultSelection2 = comboBox2.Items.IndexOf("Top Left");
    comboBox2.SelectedIndex = defaultSelection2 == -1 ? 0 : defaultSelection2;
    form.Controls.Add(comboBox2);

    Button okBtn = new Button();
    okBtn.Text = "&Confirm";
    okBtn.Size = logicalSize(90, 30);
    okBtn.Location = new Point(5, 35 + textBox.Height + comboBox.Height + comboBox2.Height);
    okBtn.Anchor = AnchorStyles.Left;
    form.Controls.Add(okBtn);

    okBtn.Click += (o, e) =>
    {
        if (float.TryParse(textBox.Text, out float j) && float.IsFinite(j))
        {
            animSpd = j;
            offresult = offsets[comboBox2.SelectedIndex];
            playback = comboBox.SelectedIndex;
            form.Close();
        }
        else
        {
            MessageBox.Show("Please use a number in the animation speed.");
        }
    };
    form.ShowDialog();
}

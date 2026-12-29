using System;
using System.Collections.Generic;
using System.Globalization;
using UndertaleModLib;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using GameObject = UndertaleModLib.Models.UndertaleRoom.GameObject;
using SpriteInstance = UndertaleModLib.Models.UndertaleRoom.SpriteInstance;

namespace UndertaleModTool;

internal sealed partial class RoomInstanceAppearance
{
    private readonly UndertaleData data;
    private readonly Func<string, uint?> colorResolver;
    private GlobalDecompileContext context;
    private Mewsrc.SourceIndex sources;
    private readonly Dictionary<UndertaleCode, (string Name, long Revision, RoomAppearanceAssignments.Result Result)> assignments = new();
    private readonly Dictionary<string, UndertaleSprite> sprites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint?> colors = new(StringComparer.Ordinal);

    internal RoomInstanceAppearance(UndertaleData data, Func<string, uint?> colorResolver)
    {
        this.data = data;
        this.colorResolver = colorResolver;
    }

    internal void invalidate()
    {
        assignments.Clear();
        sprites.Clear();
        colors.Clear();
        context = null;
        sources = null;
    }

    internal readonly record struct Appearance(UndertaleSprite Sprite, UndertaleTexturePageItem Texture, uint Color)
    {
        internal int XOffset => Sprite == null ? 0 : -Sprite.OriginXWrapper + (Texture?.TargetX ?? 0);
        internal int YOffset => Sprite == null ? 0 : -Sprite.OriginYWrapper + (Texture?.TargetY ?? 0);
    }

    private RoomAppearanceAssignments.Result read(UndertaleCode code)
    {
        if (code == null || code.ParentEntry != null)
            return default;
        if (assignments.TryGetValue(code, out var cached))
        {
            if (cached.Name == code.Name?.Content && cached.Revision == code.content_revision)
                return cached.Result;
            invalidate();
        }
        RoomAppearanceAssignments.Result result = default;
        try
        {
            context ??= new GlobalDecompileContext(data);
            string raw = new Underanalyzer.Decompiler.DecompileContext(context, code,
                data.ToolInfo.DecompilerSettings).DecompileToString();
            var compiled = RoomAppearanceAssignments.read(raw);
            result = compiled;
            if (compiled.Sprite.Present || compiled.Blend.Present || compiled.Frame.Present)
            {
                sources ??= new Mewsrc.SourceIndex(data);
                string source = Mewsrc.ResolveDecompiled(code.Name.Content, raw, sources).Source;
                var authored = RoomAppearanceAssignments.read(source);
                result = new(
                    compiled.Sprite.Expression != null && get_sprite(authored.Sprite.Expression, out _) ? authored.Sprite : compiled.Sprite,
                    compiled.Blend.Expression != null && find_color(authored.Blend.Expression).HasValue ? authored.Blend : compiled.Blend,
                    compiled.Frame.Expression != null && RoomAppearanceAssignments.find_frame(authored.Frame.Expression, 1, out _) ? authored.Frame : compiled.Frame);
            }
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(read) + ": ", ex);
            if (!result.Sprite.Present && !result.Blend.Present && !result.Frame.Present)
                result = new(new(true, null), new(true, null), new(true, null));
        }
        assignments[code] = (code.Name?.Content, code.content_revision, result);
        return result;
    }

    private bool get_sprite(string expression, out UndertaleSprite sprite)
    {
        sprite = null;
        if (expression == null)
            return false;
        if (expression == "-1")
            return true;
        if (sprites.TryGetValue(expression, out sprite))
            return true;
        sprite = data.Sprites.ByName(expression);
        if (sprite == null && int.TryParse(expression, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) &&
            id >= 0 && id < data.Sprites.Count)
            sprite = data.Sprites[id];
        if (sprite == null)
            return false;
        sprites[expression] = sprite;
        return true;
    }

    private uint? find_color(string expression)
    {
        if (expression == null)
            return null;
        if (colors.TryGetValue(expression, out uint? color))
            return color;
        color = colorResolver(expression);
        colors[expression] = color;
        return color;
    }

    internal Appearance find(GameObject instance, bool enabled, int frameOffset = 0)
    {
        UndertaleSprite sprite = instance.ObjectDefinition?.Sprite;
        uint color = instance.Color;
        int frame = instance.ImageIndex;
        if (enabled && data != null && (instance.PreCreateCode != null || instance.CreationCode != null))
        {
            var resolvedAssignments = RoomAppearanceAssignments.combine(read(instance.PreCreateCode), read(instance.CreationCode));
            if (get_sprite(resolvedAssignments.Sprite.Expression, out UndertaleSprite resolved))
                sprite = resolved;
            if (find_color(resolvedAssignments.Blend.Expression) is uint tint)
                color = (color & 0xff000000u) | tint;
            if (RoomAppearanceAssignments.find_frame(resolvedAssignments.Frame.Expression, sprite?.Textures?.Count ?? 0, out int resolvedFrame))
                frame = resolvedFrame;
        }
        int count = sprite?.Textures?.Count ?? 0;
        int index = count == 0 ? 0 : (int)(((long)frame + frameOffset) % count + count) % count;
        return new Appearance(sprite, count == 0 ? null : sprite.Textures[index]?.Texture, color);
    }

    internal static Appearance find(SpriteInstance instance, int frameOffset)
    {
        var sprite = instance.Sprite;
        int count = sprite?.Textures?.Count ?? 0;
        int index = count == 0 ? 0 : (int)(((long)instance.WrappedFrameIndex + frameOffset) % count + count) % count;
        return new Appearance(sprite, count == 0 ? null : sprite.Textures[index]?.Texture, instance.Color);
    }
}

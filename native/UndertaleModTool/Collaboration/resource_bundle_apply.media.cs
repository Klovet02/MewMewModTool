using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace UndertaleModTool.Collaboration
{
    internal static partial class BridgeResourceBundleApply
    {
        private sealed record Snapshot(ResourceId Resource, string Root,
            IReadOnlyDictionary<string, string> SourceHashes);

        private static void RecordBeforeApply(ResourceTransaction transaction,
            UndertaleData data, ResourceId resource)
        {
            transaction.RecordCount(data.Strings);
            transaction.RecordCount(data.EmbeddedAudio);
            transaction.RecordCount(data.EmbeddedTextures);
            transaction.RecordCount(data.TexturePageItems);
            transaction.RecordCount(data.Sprites);
            transaction.RecordCount(data.Sounds);
            transaction.RecordCount(data.Shaders);

            switch (resource.Kind)
            {
                case ResourceKind.Sprite:
                    UndertaleSprite sprite = data.Sprites.ByName(resource.Name);
                    if (sprite == null)
                        break;
                    transaction.RecordList(sprite.Textures);
                    foreach (var group in data.TextureGroupInfo ?? Enumerable.Empty<UndertaleTextureGroupInfo>())
                        transaction.RecordList(group.TexturePages);
                    int originX = sprite.OriginX, originY = sprite.OriginY;
                    int left = sprite.MarginLeft, right = sprite.MarginRight;
                    int top = sprite.MarginTop, bottom = sprite.MarginBottom;
                    uint bboxMode = sprite.BBoxMode;
                    float speed = sprite.GMS2PlaybackSpeed;
                    AnimSpeedType speedType = sprite.GMS2PlaybackSpeedType;
                    bool smooth = sprite.Smooth;
                    var sequence = sprite.V2Sequence;
                    int sequenceX = sequence?.OriginX ?? 0;
                    int sequenceY = sequence?.OriginY ?? 0;
                    transaction.Record(() =>
                    {
                        sprite.OriginX = originX;
                        sprite.OriginY = originY;
                        if (sequence != null)
                        {
                            sequence.OriginX = sequenceX;
                            sequence.OriginY = sequenceY;
                        }
                        sprite.MarginLeft = left;
                        sprite.MarginRight = right;
                        sprite.MarginTop = top;
                        sprite.MarginBottom = bottom;
                        sprite.BBoxMode = bboxMode;
                        sprite.GMS2PlaybackSpeed = speed;
                        sprite.GMS2PlaybackSpeedType = speedType;
                        sprite.Smooth = smooth;
                    });
                    break;

                case ResourceKind.Sound:
                    UndertaleSound sound = data.Sounds.ByName(resource.Name);
                    if (sound == null)
                        break;
                    float volume = sound.Volume, duration = sound.AudioLength;
                    bool preload = sound.Preload;
                    UndertaleSound.AudioEntryFlags flags = sound.Flags;
                    var file = sound.File;
                    var audioFile = sound.AudioFile;
                    byte[] audioBytes = audioFile?.Data;
                    transaction.Record(() =>
                    {
                        sound.Volume = volume;
                        sound.AudioLength = duration;
                        sound.Preload = preload;
                        sound.Flags = flags;
                        sound.File = file;
                        if (audioFile != null)
                            audioFile.Data = audioBytes;
                    });
                    break;

                case ResourceKind.Shader:
                    UndertaleShader shader = data.Shaders.ByName(resource.Name);
                    if (shader == null)
                        break;
                    var vertex = shader.GLSL_ES_Vertex;
                    var fragment = shader.GLSL_ES_Fragment;
                    var attributes = shader.VertexShaderAttributes.ToArray();
                    transaction.Record(() =>
                    {
                        shader.GLSL_ES_Vertex = vertex;
                        shader.GLSL_ES_Fragment = fragment;
                        shader.VertexShaderAttributes.Clear();
                        foreach (var attribute in attributes)
                            shader.VertexShaderAttributes.Add(attribute);
                    });
                    break;
            }
        }

        private static object ApplyOne(UndertaleData data, string workspaceRoot, Snapshot snapshot, bool live,
            ResourceTransaction transaction = null)
        {
            return snapshot.Resource.Kind switch
            {
                ResourceKind.Sprite => ApplySprite(data, workspaceRoot, snapshot, transaction),
                ResourceKind.Sound => ApplySound(data, workspaceRoot, snapshot),
                ResourceKind.Shader => ApplyShader(data, workspaceRoot, snapshot),
                _ => throw new InvalidOperationException("Unsupported Collaboration resource kind.")
            };
        }

        private sealed class SpriteState
        {
            internal int Width, Height, Type, CollisionKind, OriginX, OriginY,
                BBoxLeft, BBoxRight, BBoxTop, BBoxBottom, BBoxMode, PlaybackSpeedType;
            internal bool Smooth;
            internal float PlaybackSpeed;
            internal List<string> FrameIds = new();
        }

        private static object ApplySprite(UndertaleData data, string workspaceRoot, Snapshot snapshot,
            ResourceTransaction transaction)
        {
            ResourceId resource = snapshot.Resource;
            string dir = BundleDirectory(snapshot.Root, resource);
            string yyPath = baseline_check.SafePath(dir, resource.Name + ".yy");
            SpriteState incoming = ReadSpriteState(yyPath);
            if (incoming.Type != 0)
                throw new InvalidOperationException(resource.Label + " is not a raster sprite. Only raster Sprite bundles are supported.");
            ValidateSpriteState(resource, incoming);
            if (incoming.FrameIds.Any(id => !ProjectState.SafeRelativePath(id) || id.Contains('/')) ||
                incoming.FrameIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != incoming.FrameIds.Count)
                throw new InvalidDataException(yyPath);
            string[] frames = incoming.FrameIds.Select(id => baseline_check.SafePath(dir, id + ".png")).ToArray();
            if (frames.Length == 0 || frames.Any(path => !File.Exists(path)))
                throw new InvalidOperationException(resource.Label + " is missing one or more frame PNG files.");

            UndertaleSprite sprite = data.Sprites.ByName(resource.Name);
            if (sprite == null)
            {
                sprite = new UndertaleSprite
                {
                    Name = data.Strings.MakeString(resource.Name),
                    Width = (uint)incoming.Width,
                    Height = (uint)incoming.Height,
                    MarginLeft = incoming.BBoxLeft,
                    MarginRight = incoming.BBoxRight,
                    MarginTop = incoming.BBoxTop,
                    MarginBottom = incoming.BBoxBottom,
                    BBoxMode = (uint)incoming.BBoxMode,
                    OriginX = incoming.OriginX,
                    OriginY = incoming.OriginY,
                    GMS2PlaybackSpeed = incoming.PlaybackSpeed,
                    GMS2PlaybackSpeedType = (AnimSpeedType)(uint)incoming.PlaybackSpeedType,
                    SepMasks = CollisionKind(incoming.CollisionKind),
                    Smooth = incoming.Smooth,
                    Transparent = false,
                    Preload = false
                };
                if (data.Sprites.Count > 0 && data.Sprites[0] != null)
                {
                    sprite.IsSpecialType = data.Sprites[0].IsSpecialType;
                    sprite.SVersion = data.Sprites[0].SVersion;
                }
                foreach (string frame in frames)
                    AddDetachedSpriteFrame(data, sprite, frame, incoming.Width, incoming.Height);
                if (sprite.SepMasks == UndertaleSprite.SepMaskType.Precise)
                    GeneratePreciseSpriteMask(data, sprite, frames[0]);
                data.Sprites.Add(sprite);
                return sprite;
            }

            string baselineYY = BaselinePath(workspaceRoot, resource.Prefix + resource.Name + ".yy");
            if (!File.Exists(baselineYY))
                throw new InvalidOperationException(resource.Label + " already exists in the .win but was not included in the original GameMaker export.");
            SpriteState baseline = ReadSpriteState(baselineYY);
            if (incoming.FrameIds.Count < baseline.FrameIds.Count ||
                (sprite.Textures.Count != baseline.FrameIds.Count &&
                 sprite.Textures.Count != incoming.FrameIds.Count))
                throw new InvalidOperationException(resource.Label +
                    " has removed frames or its loaded frame count differs from both the original and incoming resource.");
            for (int i = 0; i < baseline.FrameIds.Count; i++)
                if (!string.Equals(incoming.FrameIds[i], baseline.FrameIds[i], StringComparison.Ordinal))
                    throw new InvalidOperationException(resource.Label +
                        " inserted or reordered existing frames. Only frame additions at the end are supported.");
            if (incoming.FrameIds.Count < sprite.Textures.Count)
                throw new InvalidOperationException(resource.Label +
                    " has fewer frames than the currently open data file.");
            if (sprite.SSpriteType != UndertaleSprite.SpriteType.Normal ||
                sprite.Width != (uint)incoming.Width || sprite.Height != (uint)incoming.Height ||
                baseline.Width != incoming.Width || baseline.Height != incoming.Height)
                throw new InvalidDataException(yyPath);
            if (incoming.CollisionKind != baseline.CollisionKind)
                throw new InvalidOperationException(resource.Label + " collision kind changed. Existing collision-mask regeneration is not enabled yet.");

            ApplyInt("origin X", baseline.OriginX, incoming.OriginX, () => sprite.OriginXWrapper, _ =>
            {
            }, resource);
            ApplyInt("origin Y", baseline.OriginY, incoming.OriginY, () => sprite.OriginYWrapper, _ =>
            {
            }, resource);
            ApplyInt("bbox left", baseline.BBoxLeft, incoming.BBoxLeft, () => sprite.MarginLeft, _ =>
            {
            }, resource);
            ApplyInt("bbox right", baseline.BBoxRight, incoming.BBoxRight, () => sprite.MarginRight, _ =>
            {
            }, resource);
            ApplyInt("bbox top", baseline.BBoxTop, incoming.BBoxTop, () => sprite.MarginTop, _ =>
            {
            }, resource);
            ApplyInt("bbox bottom", baseline.BBoxBottom, incoming.BBoxBottom, () => sprite.MarginBottom, _ =>
            {
            }, resource);
            ApplyUInt("bbox mode", (uint)baseline.BBoxMode, (uint)incoming.BBoxMode, () => sprite.BBoxMode, _ =>
            {
            }, resource);
            ApplyFloat("playback speed", baseline.PlaybackSpeed, incoming.PlaybackSpeed, () => sprite.GMS2PlaybackSpeed, _ =>
            {
            }, resource);
            ApplyInt("playback speed type", baseline.PlaybackSpeedType, incoming.PlaybackSpeedType, () => (int)sprite.GMS2PlaybackSpeedType, _ =>
            {
            }, resource);
            ApplyBool("edge filtering", baseline.Smooth, incoming.Smooth, () => sprite.Smooth, _ =>
            {
            }, resource);

            int existingFrameCount = sprite.Textures.Count;
            NativeSpriteEditDocument document = null;
            for (int i = 0; i < existingFrameCount; i++)
            {
                string baseFrame = BaselinePath(workspaceRoot, resource.Prefix + incoming.FrameIds[i] + ".png");
                if (File.Exists(baseFrame) &&
                    string.Equals(HashFile(baseFrame), HashFile(frames[i]), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (sprite.Textures[i]?.Texture == null)
                    throw new InvalidOperationException(resource.Label + " frame target disappeared at index " + i + ".");
                document ??= NativeSpriteEditDocument.load(data, sprite);
                using var image = TextureWorker.ReadBGRAImageFromFile(frames[i]);
                if (image.Width != document.Width || image.Height != document.Height)
                    throw new InvalidDataException(frames[i]);
                byte[] pixels = image.ToByteArray(MagickFormat.Rgba);
                byte[] current = document.Frames[i].Rgba;
                if (current.AsSpan().SequenceEqual(pixels))
                    continue;
                if (!File.Exists(baseFrame))
                    throw Conflict(resource, "frame " + i);
                using var original = TextureWorker.ReadBGRAImageFromFile(baseFrame);
                if (original.Width != image.Width || original.Height != image.Height ||
                    !current.AsSpan().SequenceEqual(original.ToByteArray(MagickFormat.Rgba)))
                    throw Conflict(resource, "frame " + i);
                document.Frames[i].Rgba = pixels;
            }

            bool changed = document?.HasChanges == true;
            if (changed)
                document.apply();
            for (int i = existingFrameCount; i < frames.Length; i++)
            {
                AddDetachedSpriteFrame(data, sprite, frames[i], incoming.Width, incoming.Height);
                changed = true;
            }
            changed |= ApplyInt("origin X", baseline.OriginX, incoming.OriginX, () => sprite.OriginXWrapper, v => sprite.OriginXWrapper = v, resource);
            changed |= ApplyInt("origin Y", baseline.OriginY, incoming.OriginY, () => sprite.OriginYWrapper, v => sprite.OriginYWrapper = v, resource);
            changed |= ApplyInt("bbox left", baseline.BBoxLeft, incoming.BBoxLeft, () => sprite.MarginLeft, v => sprite.MarginLeft = v, resource);
            changed |= ApplyInt("bbox right", baseline.BBoxRight, incoming.BBoxRight, () => sprite.MarginRight, v => sprite.MarginRight = v, resource);
            changed |= ApplyInt("bbox top", baseline.BBoxTop, incoming.BBoxTop, () => sprite.MarginTop, v => sprite.MarginTop = v, resource);
            changed |= ApplyInt("bbox bottom", baseline.BBoxBottom, incoming.BBoxBottom, () => sprite.MarginBottom, v => sprite.MarginBottom = v, resource);
            changed |= ApplyUInt("bbox mode", (uint)baseline.BBoxMode, (uint)incoming.BBoxMode, () => sprite.BBoxMode, v => sprite.BBoxMode = v, resource);
            changed |= ApplyFloat("playback speed", baseline.PlaybackSpeed, incoming.PlaybackSpeed, () => sprite.GMS2PlaybackSpeed, v => sprite.GMS2PlaybackSpeed = v, resource);
            changed |= ApplyInt("playback speed type", baseline.PlaybackSpeedType, incoming.PlaybackSpeedType, () => (int)sprite.GMS2PlaybackSpeedType, v => sprite.GMS2PlaybackSpeedType = (AnimSpeedType)(uint)v, resource);
            changed |= ApplyBool("edge filtering", baseline.Smooth, incoming.Smooth, () => sprite.Smooth, v => sprite.Smooth = v, resource);

            return changed ? sprite : null;
        }

        private static void ValidateSpriteState(ResourceId resource, SpriteState state)
        {
            if (state.Width <= 0 || state.Height <= 0 || state.Width > ushort.MaxValue || state.Height > ushort.MaxValue)
                throw new InvalidOperationException(resource.Label + " has unsupported dimensions " + state.Width + "x" + state.Height + ".");
            if (state.BBoxLeft < 0 || state.BBoxTop < 0 || state.BBoxLeft >= state.Width || state.BBoxTop >= state.Height ||
                state.BBoxRight > state.Width || state.BBoxBottom > state.Height ||
                state.BBoxRight < state.BBoxLeft || state.BBoxBottom < state.BBoxTop)
                throw new InvalidOperationException(resource.Label + " has an invalid bounding box in its .yy metadata.");
        }

        private static void AddDetachedSpriteFrame(UndertaleData data, UndertaleSprite sprite,
            string framePath, int width, int height)
        {
            using var image = TextureWorker.ReadBGRAImageFromFile(framePath);
            if (image.Width != (uint)width || image.Height != (uint)height)
                throw new InvalidOperationException("Sprite frame dimensions do not match the .yy metadata: " + framePath);
            var embedded = new UndertaleEmbeddedTexture
            {
                Name = data.Strings.MakeString("Texture " + data.EmbeddedTextures.Count)
            };
            embedded.TextureData.Image = GMImage.FromMagickImage(image).ConvertToPng();
            data.EmbeddedTextures.Add(embedded);
            var item = new UndertaleTexturePageItem
            {
                Name = data.Strings.MakeString("PageItem " + data.TexturePageItems.Count),
                SourceX = 0,
                SourceY = 0,
                SourceWidth = (ushort)width,
                SourceHeight = (ushort)height,
                TargetX = 0,
                TargetY = 0,
                TargetWidth = (ushort)width,
                TargetHeight = (ushort)height,
                BoundingWidth = (ushort)width,
                BoundingHeight = (ushort)height,
                TexturePage = embedded
            };
            data.TexturePageItems.Add(item);
            sprite.Textures.Add(new UndertaleSprite.TextureEntry { Texture = item });
            SpriteTextureGroup.get(data, sprite)?.TexturePages.Add(new() { Resource = embedded });
        }

        private static UndertaleSprite.SepMaskType CollisionKind(int collisionKind) => collisionKind switch
        {
            0 => UndertaleSprite.SepMaskType.Precise,
            2 => UndertaleSprite.SepMaskType.RotatedRect,
            _ => UndertaleSprite.SepMaskType.AxisAlignedRect
        };

        private static void GeneratePreciseSpriteMask(UndertaleData data, UndertaleSprite sprite, string imagePath)
        {
            sprite.CollisionMasks.Clear();
            sprite.CollisionMasks.Add(sprite.NewMaskEntry(data));
            var dims = sprite.CalculateMaskDimensions(data);
            int maskWidth = dims.Item1, maskHeight = dims.Item2;
            int stride = ((maskWidth + 7) / 8) * 8;
            var bits = new BitArray(stride * maskHeight);
            using (var image = TextureWorker.ReadBGRAImageFromFile(imagePath))
            {
                IPixelCollection<byte> pixels = image.GetPixels();
                for (int y = 0; y < maskHeight && y < (int)image.Height; y++)
                    for (int x = 0; x < maskWidth && x < (int)image.Width; x++)
                        bits[(y * stride) + x] = pixels.GetPixel(x, y).ToColor().A > 0;
            }
            var reversed = new BitArray(bits.Length);
            for (int i = 0; i < bits.Length; i += 8)
                for (int j = 0; j < 8; j++)
                    reversed[i + j] = bits[i + (7 - j)];
            byte[] bytes = new byte[bits.Length / 8];
            reversed.CopyTo(bytes, 0);
            for (int i = 0; i < bytes.Length && i < sprite.CollisionMasks[0].Data.Length; i++)
                sprite.CollisionMasks[0].Data[i] = bytes[i];
        }

        private static SpriteState ReadSpriteState(string path)
        {
            using JsonDocument doc = ParseJson(path);
            JsonElement r = doc.RootElement;
            var s = new SpriteState
            {
                Width = GetInt(r, "width", 1),
                Height = GetInt(r, "height", 1),
                Type = GetInt(r, "type", 0),
                CollisionKind = GetInt(r, "collisionKind", 0),
                Smooth = GetBool(r, "edgeFiltering", false),
                BBoxLeft = GetInt(r, "bbox_left", 0),
                BBoxRight = GetInt(r, "bbox_right", GetInt(r, "width", 1) - 1),
                BBoxTop = GetInt(r, "bbox_top", 0),
                BBoxBottom = GetInt(r, "bbox_bottom", GetInt(r, "height", 1) - 1),
                BBoxMode = GetInt(r, "bboxMode", 0)
            };
            if (r.TryGetProperty("sequence", out JsonElement seq) && seq.ValueKind == JsonValueKind.Object)
            {
                s.OriginX = GetInt(seq, "xorigin", 0);
                s.OriginY = GetInt(seq, "yorigin", 0);
                s.PlaybackSpeed = GetFloat(seq, "playbackSpeed", 1);
                s.PlaybackSpeedType = GetInt(seq, "playbackSpeedType", 0);
            }
            if (r.TryGetProperty("frames", out JsonElement frames) && frames.ValueKind == JsonValueKind.Array)
                foreach (JsonElement frame in frames.EnumerateArray())
                {
                    string id = GetString(frame, "name", "");
                    if (!string.IsNullOrWhiteSpace(id))
                        s.FrameIds.Add(id);
                }
            return s;
        }

        private sealed class SoundState
        {
            internal string GroupName, SoundFile;
            internal int Compression;
            internal bool Preload;
            internal float Volume, Duration;
        }

        private static object ApplySound(UndertaleData data, string workspaceRoot, Snapshot snapshot)
        {
            ResourceId resource = snapshot.Resource;
            string dir = BundleDirectory(snapshot.Root, resource);
            SoundState state = ReadSoundState(baseline_check.SafePath(dir, resource.Name + ".yy"));
            if (state.Compression < 0 || state.Compression > 3)
                throw new InvalidOperationException(resource.Label + " has an unsupported compression mode.");
            if (state.Compression == 3)
                throw new InvalidOperationException(resource.Label + " is streamed. Creating/updating streamed external audio is not supported yet.");
            bool modernRegularAudio = data.GeneralInfo != null && data.GeneralInfo.BytecodeVersion >= 14;
            if (modernRegularAudio && !state.Preload)
                throw new InvalidOperationException(resource.Label + " requests preload=false, but this .win format does not serialize UndertaleSound.Preload.");
            if (string.IsNullOrWhiteSpace(state.SoundFile) || Path.GetFileName(state.SoundFile) != state.SoundFile)
                throw new InvalidOperationException(resource.Label + " has an unsafe or missing soundFile value.");
            string payload = baseline_check.SafePath(dir, state.SoundFile);
            if (!File.Exists(payload))
                throw new InvalidOperationException(resource.Label + " is missing audio payload " + state.SoundFile + ".");

            int groupId = FindAudioGroup(data, state.GroupName);
            if (groupId < 0)
                throw new InvalidOperationException(resource.Label + " references audio group " + state.GroupName + " which does not exist in the open WIN.");
            UndertaleSound sound = data.Sounds.ByName(resource.Name);
            if (sound == null)
            {
                if (groupId != 0)
                    throw new InvalidOperationException(resource.Label + " is new and targets a non-default/external audio group. New external-group audio is not supported yet.");
                byte[] bytes = File.ReadAllBytes(payload);
                var embedded = new UndertaleEmbeddedAudio
                {
                    Name = data.Strings.MakeString("EmbeddedSound " + data.EmbeddedAudio.Count),
                    Data = bytes
                };
                data.EmbeddedAudio.Add(embedded);
                sound = new UndertaleSound
                {
                    Name = data.Strings.MakeString(resource.Name),
                    File = data.Strings.MakeString(state.SoundFile),
                    Type = data.Strings.MakeString(Path.GetExtension(state.SoundFile).ToLowerInvariant()),
                    Flags = SoundFlags(state.Compression),
                    AudioGroup = data.AudioGroups[groupId],
                    GroupID = groupId,
                    AudioID = data.EmbeddedAudio.Count - 1,
                    AudioFile = embedded,
                    Volume = state.Volume,
                    Pitch = 1f,
                    Effects = 0,
                    Preload = state.Preload,
                    AudioLength = state.Duration
                };
                data.Sounds.Add(sound);
                return sound;
            }

            string baselineYY = BaselinePath(workspaceRoot, resource.Prefix + resource.Name + ".yy");
            if (!File.Exists(baselineYY))
                throw new InvalidOperationException(resource.Label + " already exists in the .win but was not included in the original GameMaker export.");
            SoundState baseline = ReadSoundState(baselineYY);
            string currentGroup = sound.AudioGroup?.Name?.Content ??
                (sound.GroupID >= 0 && sound.GroupID < data.AudioGroups.Count ? data.AudioGroups[sound.GroupID]?.Name?.Content : null);
            if (!string.Equals(state.GroupName, baseline.GroupName, StringComparison.Ordinal) &&
                !string.Equals(currentGroup, baseline.GroupName, StringComparison.Ordinal) &&
                !string.Equals(currentGroup, state.GroupName, StringComparison.Ordinal))
                throw new InvalidOperationException(resource.Label + " audio group changed in both the .win and GameMaker project.");
            if (!string.Equals(state.GroupName, currentGroup, StringComparison.Ordinal))
                throw new InvalidOperationException(resource.Label + " changes audio groups. Moving existing audio between groups is not supported yet.");

            ApplyFloat("volume", baseline.Volume, state.Volume, () => sound.Volume, _ =>
            {
            }, resource);
            if (!modernRegularAudio)
                ApplyBool("preload", baseline.Preload, state.Preload, () => sound.Preload, _ =>
                {
                }, resource);
            if (data.IsVersionAtLeast(2024, 6))
                ApplyFloat("duration", baseline.Duration, state.Duration, () => sound.AudioLength, _ =>
                {
                }, resource);

            int currentCompression = CompressionFromFlags(sound.Flags);
            if (state.Compression != baseline.Compression &&
                currentCompression != baseline.Compression && currentCompression != state.Compression)
                throw new InvalidOperationException(resource.Label + " compression changed in both the .win and GameMaker project.");
            string baselineAudio = FindBaselineSoundPayload(workspaceRoot, resource.Name, baseline.SoundFile);
            bool payloadChanged = !File.Exists(baselineAudio) ||
                !string.Equals(HashFile(baselineAudio), HashFile(payload), StringComparison.OrdinalIgnoreCase);
            if (payloadChanged && sound.AudioFile == null)
                throw new InvalidOperationException(resource.Label + " uses external audio storage in the .win. Replacement is not supported yet.");
            byte[] incomingAudio = payloadChanged ? File.ReadAllBytes(payload) : null;
            if (payloadChanged && sound.AudioFile.Data.AsSpan().SequenceEqual(incomingAudio))
                payloadChanged = false;
            if (payloadChanged && (!File.Exists(baselineAudio) ||
                !sound.AudioFile.Data.AsSpan().SequenceEqual(File.ReadAllBytes(baselineAudio))))
                throw Conflict(resource, "audio payload");

            bool changed = false;
            changed |= ApplyFloat("volume", baseline.Volume, state.Volume, () => sound.Volume, v => sound.Volume = v, resource);
            if (!modernRegularAudio)
                changed |= ApplyBool("preload", baseline.Preload, state.Preload, () => sound.Preload, v => sound.Preload = v, resource);
            if (data.IsVersionAtLeast(2024, 6))
                changed |= ApplyFloat("duration", baseline.Duration, state.Duration, () => sound.AudioLength, v => sound.AudioLength = v, resource);

            if (state.Compression != baseline.Compression)
            {
                if (currentCompression != state.Compression)
                {
                    sound.Flags = SoundFlags(state.Compression);
                    changed = true;
                }
            }

            if (payloadChanged)
            {
                sound.AudioFile.Data = incomingAudio;
                if (!string.Equals(sound.File?.Content, state.SoundFile, StringComparison.Ordinal))
                    sound.File = data.Strings.MakeString(state.SoundFile);
                changed = true;
            }
            return changed ? sound : null;
        }

        private static SoundState ReadSoundState(string path)
        {
            using JsonDocument doc = ParseJson(path);
            JsonElement r = doc.RootElement;
            return new SoundState
            {
                GroupName = RefName(r, "audioGroupId"),
                SoundFile = GetString(r, "soundFile", ""),
                Compression = GetInt(r, "compression", 0),
                Preload = GetBool(r, "preload", true),
                Volume = GetFloat(r, "volume", 1),
                Duration = GetFloat(r, "duration", 0)
            };
        }

        private static int FindAudioGroup(UndertaleData data, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                name = "audiogroup_default";
            for (int i = 0; i < data.AudioGroups.Count; i++)
                if (string.Equals(data.AudioGroups[i]?.Name?.Content, name, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        private static UndertaleSound.AudioEntryFlags SoundFlags(int compression) => compression switch
        {
            0 => (UndertaleSound.AudioEntryFlags)101,
            1 => (UndertaleSound.AudioEntryFlags)102,
            2 => (UndertaleSound.AudioEntryFlags)103,
            _ => throw new InvalidOperationException("Streamed audio is not embedded in the WIN.")
        };

        private static int CompressionFromFlags(UndertaleSound.AudioEntryFlags flags)
        {
            int value = (int)flags;
            return value == 101 ? 0 : value == 102 ? 1 : value == 103 ? 2 : -1;
        }

        private static string FindBaselineSoundPayload(string workspaceRoot, string name, string soundFile) =>
            BaselinePath(workspaceRoot, "sounds/" + name + "/" + soundFile);

        private static object ApplyShader(UndertaleData data, string workspaceRoot, Snapshot snapshot)
        {
            ResourceId resource = snapshot.Resource;
            string dir = BundleDirectory(snapshot.Root, resource);
            string vertexPath = baseline_check.SafePath(dir, resource.Name + ".vsh");
            string fragmentPath = baseline_check.SafePath(dir, resource.Name + ".fsh");
            if (!File.Exists(vertexPath) || !File.Exists(fragmentPath))
                throw new InvalidOperationException(resource.Label + " is missing its .vsh or .fsh source file.");
            string incomingVertex = clean_source(File.ReadAllText(vertexPath, new UTF8Encoding(false, true)));
            string incomingFragment = clean_source(File.ReadAllText(fragmentPath, new UTF8Encoding(false, true)));
            if (string.IsNullOrWhiteSpace(incomingVertex) || string.IsNullOrWhiteSpace(incomingFragment))
                throw new InvalidOperationException(resource.Label + " has empty shader source.");

            UndertaleShader shader = data.Shaders.ByName(resource.Name);
            if (shader == null)
            {
                shader = new UndertaleShader
                {
                    Name = data.Strings.MakeString(resource.Name),
                    Type = UndertaleShader.ShaderType.GLSL_ES,
                    GLSL_ES_Vertex = data.Strings.MakeString(incomingVertex),
                    GLSL_ES_Fragment = data.Strings.MakeString(incomingFragment)
                };
                UndertaleShader template = data.Shaders.FirstOrDefault(x => x?.Type == UndertaleShader.ShaderType.GLSL_ES);
                if (template != null)
                    shader.Version = template.Version;
                UpdateVertexShaderAttributes(data, shader, incomingVertex);
                data.Shaders.Add(shader);
                return shader;
            }
            if (shader.Type != UndertaleShader.ShaderType.GLSL_ES)
                throw new InvalidOperationException(resource.Label + " is compiled as " + shader.Type + ". Only GLSL ES shader import is supported.");

            string baseVertexPath = BaselinePath(workspaceRoot, resource.Prefix + resource.Name + ".vsh");
            string baseFragmentPath = BaselinePath(workspaceRoot, resource.Prefix + resource.Name + ".fsh");
            if (!File.Exists(baseVertexPath) || !File.Exists(baseFragmentPath))
                throw new InvalidOperationException(resource.Label + " already exists in the .win but was not included in the original GameMaker export.");
            string baseVertex = clean_source(File.ReadAllText(baseVertexPath, Encoding.UTF8));
            string baseFragment = clean_source(File.ReadAllText(baseFragmentPath, Encoding.UTF8));
            string currentVertex = clean_source(ExtractShaderSource(shader.GLSL_ES_Vertex?.Content ?? "", "_YY_GLSLES_"));
            string currentFragment = clean_source(ExtractShaderSource(shader.GLSL_ES_Fragment?.Content ?? "", "_YY_GLSLES_"));
            bool vertexEdited = !SameSource(baseVertex, incomingVertex);
            bool fragmentEdited = !SameSource(baseFragment, incomingFragment);
            if (vertexEdited && !SameSource(currentVertex, baseVertex) && !SameSource(currentVertex, incomingVertex))
                throw new InvalidOperationException(resource.Label + " vertex source changed in both the .win and GameMaker project.");
            if (fragmentEdited && !SameSource(currentFragment, baseFragment) && !SameSource(currentFragment, incomingFragment))
                throw new InvalidOperationException(resource.Label + " fragment source changed in both the .win and GameMaker project.");
            bool changed = false;
            if (vertexEdited && !SameSource(currentVertex, incomingVertex))
            {
                shader.GLSL_ES_Vertex = data.Strings.MakeString(remake_shader_src(shader.GLSL_ES_Vertex?.Content ?? "", incomingVertex, "_YY_GLSLES_"));
                UpdateVertexShaderAttributes(data, shader, incomingVertex);
                changed = true;
            }
            if (fragmentEdited && !SameSource(currentFragment, incomingFragment))
            {
                shader.GLSL_ES_Fragment = data.Strings.MakeString(remake_shader_src(shader.GLSL_ES_Fragment?.Content ?? "", incomingFragment, "_YY_GLSLES_"));
                changed = true;
            }
            return changed ? shader : null;
        }

        private static string ExtractShaderSource(string compiledSource, string markerName)
        {
            if (string.IsNullOrEmpty(compiledSource))
                return "";
            string marker = "#define " + markerName + " 1";
            int at = compiledSource.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0)
                return compiledSource.Replace("\r\n", "\n").Replace("\r", "\n").TrimStart();
            int start = compiledSource.IndexOf('\n', at + marker.Length);
            if (start < 0)
                return "";
            return compiledSource.Substring(start + 1).Replace("\r\n", "\n").Replace("\r", "\n").TrimStart('\n');
        }

        private static string remake_shader_src(string currentCompiledSource, string authoredSource, string markerName)
        {
            string compiled = currentCompiledSource ?? "";
            string authored = (authoredSource ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
            string marker = "#define " + markerName + " 1";
            int at = compiled.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0)
                return authored;
            int end = compiled.IndexOf('\n', at + marker.Length);
            if (end < 0)
                return compiled.Substring(0, at) + marker + "\n" + authored;
            return compiled.Substring(0, end + 1) + authored;
        }

        private static void UpdateVertexShaderAttributes(UndertaleData data, UndertaleShader shader, string source)
        {
            var names = new List<string>();
            foreach (Match match in Regex.Matches(source ?? "", @"\battribute\s+(?:(?:lowp|mediump|highp)\s+)?[A-Za-z_][A-Za-z0-9_]*\s+([A-Za-z_][A-Za-z0-9_]*)\s*;"))
            {
                string name = match.Groups[1].Value;
                if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name))
                    names.Add(name);
            }
            shader.VertexShaderAttributes.Clear();
            foreach (string name in names)
                shader.VertexShaderAttributes.Add(new UndertaleShader.VertexShaderAttribute { Name = data.Strings.MakeString(name) });
        }

        private static bool ApplyInt(string field, int baseline, int incoming, Func<int> read, Action<int> write, ResourceId resource)
        {
            if (baseline == incoming)
                return false;
            int current = read();
            if (current != baseline && current != incoming)
                throw Conflict(resource, field);
            if (current == incoming)
                return false;
            write(incoming);
            return true;
        }
        private static bool ApplyUInt(string field, uint baseline, uint incoming, Func<uint> read, Action<uint> write, ResourceId resource)
        {
            if (baseline == incoming)
                return false;
            uint current = read();
            if (current != baseline && current != incoming)
                throw Conflict(resource, field);
            if (current == incoming)
                return false;
            write(incoming);
            return true;
        }
        private static bool ApplyFloat(string field, float baseline, float incoming, Func<float> read, Action<float> write, ResourceId resource)
        {
            if (Math.Abs(baseline - incoming) < 0.000001f)
                return false;
            float current = read();
            if (Math.Abs(current - baseline) >= 0.000001f && Math.Abs(current - incoming) >= 0.000001f)
                throw Conflict(resource, field);
            if (Math.Abs(current - incoming) < 0.000001f)
                return false;
            write(incoming);
            return true;
        }
        private static bool ApplyBool(string field, bool baseline, bool incoming, Func<bool> read, Action<bool> write, ResourceId resource)
        {
            if (baseline == incoming)
                return false;
            bool current = read();
            if (current != baseline && current != incoming)
                throw Conflict(resource, field);
            if (current == incoming)
                return false;
            write(incoming);
            return true;
        }
        private static Exception Conflict(ResourceId resource, string field) =>
            new InvalidOperationException(resource.Label + " " + field + " changed in both the .win and GameMaker project.");

        private static string BundleDirectory(string snapshotRoot, ResourceId resource) =>
            baseline_check.SafePath(snapshotRoot, resource.Prefix.TrimEnd('/'));

        private static string BaselinePath(string workspaceRoot, string relative) =>
            baseline_check.SafePath(workspaceRoot, ProjectState.BridgeDirectoryName + "/baseline/" + relative);

        private static JsonDocument ParseJson(string path) => JsonDocument.Parse(
            File.ReadAllText(path, new UTF8Encoding(false, true)),
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

        private static string GetString(JsonElement e, string name, string fallback)
        {
            if (e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String)
                return v.GetString() ?? fallback;
            return fallback;
        }
        private static int GetInt(JsonElement e, string name, int fallback)
        {
            if (e.TryGetProperty(name, out JsonElement v) && v.TryGetInt32(out int result))
                return result;
            return fallback;
        }
        private static float GetFloat(JsonElement e, string name, float fallback)
        {
            if (e.TryGetProperty(name, out JsonElement v) && v.TryGetDouble(out double result))
                return (float)result;
            return fallback;
        }
        private static bool GetBool(JsonElement e, string name, bool fallback)
        {
            if (e.TryGetProperty(name, out JsonElement v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
                return v.GetBoolean();
            return fallback;
        }
        private static string RefName(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out JsonElement v) || v.ValueKind != JsonValueKind.Object)
                return "";
            return GetString(v, "name", "");
        }

        private static string clean_source(string value) =>
            (value ?? "").Replace("\r\n", "\n").Replace("\r", "\n").TrimEnd('\n');
        private static bool SameSource(string a, string b) =>
            string.Equals(clean_source(a), clean_source(b), StringComparison.Ordinal);

        private static string HashFile(string path) =>
            ProjectState.HashFile(path);
        private static string HashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}

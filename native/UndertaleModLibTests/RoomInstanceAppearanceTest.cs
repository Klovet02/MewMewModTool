using System.Globalization;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class RoomInstanceAppearanceTest
{
    [Fact]
    public void compiled_appearance_precedence_and_revision_invalidation()
    {
        using var data = UndertaleData.CreateNew();
        data.SetGMS2Version(2022, 0, 0, 0);
        var baseline = new UndertaleSprite { Name = data.Strings.MakeString("spr_base") };
        var preview = new UndertaleSprite { Name = data.Strings.MakeString("spr_preview"), OriginX = 7, OriginY = 9 };
        var original = new UndertaleTexturePageItem();
        var first = new UndertaleTexturePageItem { TargetX = 2, TargetY = 4 };
        var second = new UndertaleTexturePageItem { TargetX = 3, TargetY = 6 };
        baseline.Textures.Add(new UndertaleSprite.TextureEntry { Texture = original });
        preview.Textures.Add(new UndertaleSprite.TextureEntry { Texture = first });
        preview.Textures.Add(new UndertaleSprite.TextureEntry { Texture = second });
        data.Sprites.Add(baseline);
        data.Sprites.Add(preview);
        var pre = new UndertaleCode { Name = data.Strings.MakeString("gml_RoomCC_test_PreCreate") };
        var create = new UndertaleCode { Name = data.Strings.MakeString("gml_RoomCC_test_Create") };
        data.Code.Add(pre);
        data.Code.Add(create);
        var group = new CompileGroup(data);
        group.QueueCodeReplace(pre, "sprite_index = spr_preview; image_blend = 255; image_index = 0;", true);
        group.QueueCodeReplace(create, "image_index = 1;", true);
        var result = group.Compile();
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        var instance = new UndertaleRoom.GameObject
        {
            ObjectDefinition = new UndertaleGameObject { Sprite = baseline },
            PreCreateCode = pre,
            CreationCode = create,
            Color = 0x80ffffff
        };
        var resolver = new RoomInstanceAppearance(data, expression => uint.TryParse(expression, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value) ? value : null);
        var records = Mewsrc.capture_records(data);
        var appearance = resolver.find(instance, true);
        Assert.Same(preview, appearance.Sprite);
        Assert.Same(second, appearance.Texture);
        Assert.Equal(0x800000ffu, appearance.Color);
        Assert.Equal((-4, -3), (appearance.XOffset, appearance.YOffset));
        Assert.Same(first, resolver.find(instance, true, 1).Texture);
        Assert.Same(baseline, resolver.find(instance, false).Sprite);
        Assert.Same(original, resolver.find(instance, false).Texture);
        Assert.Equal(0x80ffffffu, resolver.find(instance, false).Color);
        Assert.Equal(records, Mewsrc.capture_records(data));
        Assert.Same(baseline, instance.ObjectDefinition.Sprite);
        Assert.Equal(0, instance.ImageIndex);
        long previousRevision = create.content_revision;
        long observedRevision = previousRevision;
        create.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UndertaleCode.content_revision))
                observedRevision = create.content_revision;
        };
        group = new CompileGroup(data);
        group.QueueCodeReplace(create, "image_index = 0;", true);
        result = group.Compile();
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        Assert.True(observedRevision > previousRevision);
        Assert.Equal(create.content_revision, observedRevision);
        Assert.Same(first, resolver.find(instance, true).Texture);
        group = new CompileGroup(data);
        group.QueueCodeReplace(create, "sprite_index = -1;", true);
        result = group.Compile();
        Assert.True(result.Successful, result.Successful ? null : result.PrintAllErrors(false));
        appearance = resolver.find(instance, true);
        Assert.Null(appearance.Sprite);
        Assert.Null(appearance.Texture);
    }
}

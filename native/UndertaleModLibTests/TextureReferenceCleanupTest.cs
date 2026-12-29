using UndertaleModLib;
using UndertaleModLib.Models;
using Xunit;

namespace UndertaleModLibTests;

public class TextureReferenceCleanupTest
{
    [Fact]
    public void clean_supports_new_win_without_optional_embedded_images_chunk()
    {
        using var data = UndertaleData.CreateNew();
        Assert.Null(data.EmbeddedImages);
        Assert.Equal((0, 0), TextureReferenceCleanup.RemoveUnusedTextureData(data));
    }

    [Fact]
    public void clean_retains_referenced_page_item_without_embedded_images_chunk()
    {
        using var data = UndertaleData.CreateNew();
        var used = new UndertaleTexturePageItem { Name = data.Strings.MakeString("used") };
        var unused = new UndertaleTexturePageItem { Name = data.Strings.MakeString("unused") };
        data.TexturePageItems.Add(used);
        data.TexturePageItems.Add(unused);
        data.Backgrounds.Add(new UndertaleBackground { Name = data.Strings.MakeString("background"), Texture = used });
        Assert.Equal((1, 0), TextureReferenceCleanup.RemoveUnusedTextureData(data));
        Assert.Same(used, Assert.Single(data.TexturePageItems));
    }
}

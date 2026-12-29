using Xunit;

namespace UndertaleModLibTests;

public class RoomAppearanceAssignmentsTest
{
    [Fact]
    public void donor_appearance_assignment_checks()
    {
        var read = RoomAppearanceAssignments.read("sprite_index = spr_a; image_blend = c_red;");
        Assert.True(read.Sprite.Expression == "spr_a" && read.Blend.Expression == "c_red", "direct assignments");
        read = RoomAppearanceAssignments.read("self.sprite_index = spr_b; self.image_blend = make_color_rgb(1, 2, 3);");
        Assert.True(read.Sprite.Expression == "spr_b" && read.Blend.Expression == "make_color_rgb(1, 2, 3)", "self and rgb");
        read = RoomAppearanceAssignments.read("// sprite_index = spr_wrong;\nvar text = \"image_blend = c_black;\"; /* sprite_index = spr_wrong; */ sprite_index = spr_right;");
        Assert.True(read.Sprite.Expression == "spr_right" && !read.Blend.Present, "comments and strings");
        read = RoomAppearanceAssignments.read("sprite_index = spr_a; sprite_index = spr_b;");
        Assert.True(read.Sprite.Expression == "spr_b", "last assignment");
        read = RoomAppearanceAssignments.read("sprite_index = spr_a; if (flag) sprite_index = spr_b;");
        Assert.True(read.Sprite.Present && read.Sprite.Expression == "spr_a", "conditional write retains preview baseline");
        read = RoomAppearanceAssignments.read("if (flag) { sprite_index = spr_a; } sprite_index = spr_b;");
        Assert.True(read.Sprite.Expression == "spr_b", "later unconditional write");
        read = RoomAppearanceAssignments.read("if (flag) { image_blend = c_red; } else image_blend = c_blue;");
        Assert.True(read.Blend.Present && read.Blend.Expression == null, "conditional blocks");
        read = RoomAppearanceAssignments.read("with (other) { sprite_index = spr_a; }");
        Assert.True(!read.Sprite.Present, "with block ignored");
        read = RoomAppearanceAssignments.read("other.sprite_index = spr_a;");
        Assert.True(read.Sprite.Expression == null, "other scope");
        read = RoomAppearanceAssignments.read("sprite_index = spr_a; sprite_index += 1;");
        Assert.True(read.Sprite.Expression == null, "compound write");
        read = RoomAppearanceAssignments.read("if (flag) exit; sprite_index = spr_a;");
        Assert.True(read.Sprite.Expression == null, "early exit");
        read = RoomAppearanceAssignments.read("sprite_index = -1; image_blend = $ff0000");
        Assert.True(read.Sprite.Expression == "-1" && read.Blend.Expression == "$ff0000", "no sprite and trailing expression");
        var pre = RoomAppearanceAssignments.read("sprite_index = spr_pre; image_blend = c_red;");
        var create = RoomAppearanceAssignments.read("sprite_index = spr_create;");
        read = RoomAppearanceAssignments.combine(pre, create);
        Assert.True(read.Sprite.Expression == "spr_create" && read.Blend.Expression == "c_red", "creation precedence");
        read = RoomAppearanceAssignments.combine(pre, RoomAppearanceAssignments.read("if (flag) sprite_index = spr_create;"));
        Assert.True(read.Sprite.Present && read.Sprite.Expression == "spr_pre" && read.Blend.Expression == "c_red", "conditional creation retains precreate baseline");
        read = RoomAppearanceAssignments.read("if (sprite_index == spr_a) foo(); image_blend = c_white;");
        Assert.True(!read.Sprite.Present && read.Blend.Expression == "c_white", "comparison not a write");
        read = RoomAppearanceAssignments.read("sprite_index = spr_a; ++sprite_index;");
        Assert.True(read.Sprite.Present && read.Sprite.Expression == null, "prefix increment");
        read = RoomAppearanceAssignments.read("sprite_index = spr_floradinn_gawk2; if (flag) { sprite_index = spr_disappointed; x = 3; y = 1; } if (!scr_check()) i_ds();");
        Assert.True(read.Sprite.Expression == "spr_floradinn_gawk2", "Floradinn unconditional sprite baseline");
        read = RoomAppearanceAssignments.read("sprite_index = spr_a; other.sprite_index = spr_b; with (other) sprite_index = spr_c;");
        Assert.True(read.Sprite.Expression == "spr_a", "other instance writes retain baseline");
        read = RoomAppearanceAssignments.read("sprite_index = spr_a; if (flag) { sprite_index = spr_b; } sprite_index = spr_c;");
        Assert.True(read.Sprite.Expression == "spr_c", "later direct write replaces baseline");
        read = RoomAppearanceAssignments.read("sprite_index = spr_a; sprite_index = unknown_sprite();");
        Assert.True(read.Sprite.Expression == "unknown_sprite()", "unconditional dynamic write still overrides baseline");
        read = RoomAppearanceAssignments.read("sprite_index = spr_a; image_index = lastframe(); if (flag) image_index = 1;");
        Assert.True(read.Frame.Expression == "lastframe()", "conditional frame keeps baseline");
        Assert.True(RoomAppearanceAssignments.find_frame(read.Frame.Expression, 6, out int index) && index == 5, "lastframe uses resolved sprite count");
        Assert.True(RoomAppearanceAssignments.find_frame("image_number - 1", 3, out index) && index == 2, "image_number minus one");
        Assert.True(RoomAppearanceAssignments.find_frame("lastframe( id )", 8, out index) && index == 7, "explicit self id");
        Assert.True(RoomAppearanceAssignments.find_frame("2.5", 8, out index) && index == 2, "literal frame truncates");
        Assert.True(!RoomAppearanceAssignments.find_frame("lastframe(other)", 8, out _), "other instance not assumed");
        Assert.True(!RoomAppearanceAssignments.find_frame("random(4)", 8, out _), "dynamic frame not assumed");
        read = RoomAppearanceAssignments.combine(RoomAppearanceAssignments.read("image_index = 2;"), RoomAppearanceAssignments.read("image_index = lastframe();"));
        Assert.True(read.Frame.Expression == "lastframe()", "creation frame precedence");
        read = RoomAppearanceAssignments.read("image_index = 1; image_index += 2;");
        Assert.True(read.Frame.Present && read.Frame.Expression == null, "compound frame write invalidates baseline");
        byte[] pixel = { 80, 120, 200, 210 };
        RoomAppearanceAssignments.multiply_bgra(pixel, 0x0000ff);
        Assert.True(pixel[0] == 0 && pixel[1] == 0 && pixel[2] == 200 && pixel[3] == 210, "GameMaker red and alpha");
        pixel = new byte[] { 80, 120, 200, 210 };
        RoomAppearanceAssignments.multiply_bgra(pixel, 0x804020);
        Assert.True(pixel[0] == 40 && pixel[1] == 30 && pixel[2] == 25 && pixel[3] == 210, "per-channel multiplication");
    }
}

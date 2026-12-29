using UndertaleModLib.Compiler;
using Xunit;
using static UndertaleModTool.FeatherDialogueFaces;

namespace UndertaleModLibTests;

public class FeatherDialogueTest
{
    [Theory]
    [InlineData('0', 0)]
    [InlineData('9', 9)]
    [InlineData('A', 10)]
    [InlineData('Z', 35)]
    [InlineData('a', 36)]
    [InlineData('z', 61)]
    public void expression_codes_round_trip(char code, int expression)
    {
        string source = "c_msgset(\"\\\\E" + code + "\");";
        Assert.True(get_face_escape_at(source, source.IndexOf('E'), out int start, out int length, out int actual, out _));
        Assert.Equal(expression, actual);
        Assert.Equal(code, DialogueExpressionCode(expression));
        Assert.Equal("\\\\E" + code, source.Substring(start, length));
    }

    [Fact]
    public void ignores_commented_dialogue()
    {
        string source = "// c_msgset(\"\\\\EA\");";
        Assert.False(get_face_escape_at(source, source.IndexOf('E'), out _, out _, out _, out _));
    }

    [Theory]
    [InlineData("c_pinkmsg(2);", "pink_ext")]
    [InlineData("c_maddiemsg(1);", "maddie")]
    public void following_portrait_commands_change_speaker_mode(string next, string expected)
    {
        string source = "c_speaker(\"pink\"); c_msgset(\"\\\\EA\"); " + next;
        string clean = NativeIdentifierScope.strip_strings_and_comments(source);
        Assert.True(get_face_escape_at(source, source.IndexOf('E'), out int start, out _, out _, out int end));
        var state = AnalyzeDialogueFaceSourceState(source, clean, 0, start);
        apply_next_face_cmd(source, clean, end, source.Length, state);
        Assert.Equal("pink", state.Speaker);
        Assert.True(state.SpecialModeKnown);
        Assert.Equal(expected, state.SpecialMode);
    }

    [Theory]
    [InlineData(5, "spr_face_susie_alt", 2)]
    [InlineData(4, "spr_face_susie", 4)]
    public void chapter_condition_selects_original_face(int chapter, string expected, int expectedFrame)
    {
        const string source = "face = spr_face_susie; face_index = global.fe; if (global.chapter == 5) { face = spr_face_susie_alt; face_index = 2; } draw_sprite(face, face_index, x, y);";
        Assert.True(EvaluateDialogueFaceBlock(source, 4, chapter, out string sprite, out int frame, out bool ambiguous));
        Assert.Equal(expected, sprite);
        Assert.Equal(expectedFrame, frame);
        Assert.False(ambiguous);
    }
}

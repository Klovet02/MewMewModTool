using System;
using System.Linq;
using Xunit;
using UndertaleModTool;

namespace UndertaleModLibTests;

public class FeatherOverflowTest
{
    [Fact]
    public void donor_overflow_cases()
    {
        static string Red(string text, bool portrait = false, bool pink = false,
            bool battle = false, bool platform = false, bool japanese = false, int? typer = null) =>
            string.Concat(DialogueOverflow.Find(text, portrait: portrait, pink: pink,
                battle: battle, platform: platform, japanese: japanese, typer: typer)
                .Select(span => text.Substring(span.Start, span.End - span.Start)));

        static void Check(bool condition, string name) => Assert.True(condition, name);

        Check(Red("first&second&third&fourth") == "fourth", "fourth explicit line");
        Check(Red("&&&fourth") == "fourth", "three empty lines");
        Check(Red("first&second&third").Length == 0, "three lines fit");
        Check(Red(new string('x', 99)).Length == 0, "three full unbroken lines");
        Check(Red(new string('x', 100)) == "x", "one character overflow");
        Check(Red(new string('x', 79), portrait: true) == "x", "portrait width");
        Check(Red(new string('x', 70), pink: true) == "x", "Pink width");
        Check(Red(new string('x', 70), pink: true, platform: true).Length == 0, "platforming exception");
        Check(Red(new string('x', 88), portrait: true, pink: true, battle: true) == "x", "battle portrait override");
        Check(Red(@"a&b&c&\E0^1red/%") == "red", "formatting excluded");
        Check(Red(@"a\nb\nc\nred") == "red", "escaped newlines");
        Check(Red("a&b&c&" + (char)96 + "&") == "&", "literal writer break");
        Check(Red("a&b&" + new string('x', 30) + " word") == "word", "overflow wraps complete word");
        Check(Red("*&" + new string('x', 31) + "&" + new string('x', 31)).Length == 0, "English asterisk indentation");
        Check(Red("*&" + new string('x', 32) + "&" + new string('x', 31)).Length > 0, "indentation consumes positions");
        Check(Red("*&" + new string('x', 33) + "&" + new string('x', 33), japanese: true).Length == 0, "Japanese explicit break has no auto indent");
        Check(Red("a&b&c&😀") == "😀", "UTF-16 span preserves surrogate pair");

        Check(Red("first&second&third&fourth", typer: 666).Length == 0, "typer 666 exempt");
        Check(Red("first&second&third&fourth", typer: 667).Length == 0, "typer 667 exempt");
        Check(Red("first&second&third&fourth", typer: 36) == "fourth", "silent speaker is not exempt");
        Check(Red(new string('x', 70), typer: 97) == "x", "explicit Pink typer");
        Check(Red(new string('x', 70), pink: true, typer: 36).Length == 0, "explicit ordinary typer overrides Pink");

        static int? Typer(string source) => DialogueOverflow.FindTyperOverride(source, 0, source.IndexOf("MESSAGE", StringComparison.Ordinal));
        static bool Standalone(string source) => DialogueOverflow.UsesStandaloneWriter(source, 0,
            source.IndexOf("MESSAGE", StringComparison.Ordinal), source.Length);

        Check(Typer("global.typer = 667; MESSAGE") == 667, "direct typer assignment");
        Check(Typer("global.typer = 666\nMESSAGE") == 666, "assignment without semicolon");
        Check(Typer("global.typer = 667; scr_speaker(        ); MESSAGE") == null, "speaker call invalidates explicit typer");
        Check(Typer("global.typer = 667; global.typer = 36; MESSAGE") == 36, "normal typer restores highlighting");
        Check(Typer("if (a) { global.typer = 667; } if (b) { MESSAGE }") == null, "sibling branch does not leak typer");
        Check(Typer("global.typer = 666; if (a) { MESSAGE }") == 666, "enclosing typer applies");
        Check(Typer("global.typer = 667; global.typer = value; MESSAGE") == null, "dynamic assignment clears literal typer");
        Check(Typer("global.typer = 36; if (global.typer == 666) { MESSAGE }") == 36, "comparison is not an assignment");

        Check(Standalone("if (a) { scr_speaker(        ); global.msg[1] = stringset(MESSAGE); W = instance_create(70, 80, obj_writer); }"),
            "DEVICE_FAILURE standalone writer");
        Check(Standalone("if (a) { if (b) { MESSAGE } else { global.msg[0] =    ; } W = instance_create(70, 80, obj_writer); }"),
            "standalone writer after enclosing branch");
        Check(!Standalone("if (a) { global.msg[0] = stringset(MESSAGE); d_make(); }"),
            "DEVICE_FAILURE boxed message remains eligible");
        Check(!Standalone("if (a) { MESSAGE; d_make(); } if (b) { W = instance_create(70, 80, obj_writer); }"),
            "boxed consumer before standalone consumer");
        Check(!Standalone("if (a) { MESSAGE; } if (b) { W = instance_create(70, 80, obj_writer); }"),
            "unrelated sibling writer is not a consumer");

        var meter = new DialogueOverflow.Meter();
        DialogueOverflow.Find("short", meter: meter);
        Check(meter.Lines.SequenceEqual(new[] {
            new DialogueOverflow.LineUsage(5, 33), new DialogueOverflow.LineUsage(0, 33),
            new DialogueOverflow.LineUsage(0, 33) }), "short dialogue meter includes available lines");
        Check(meter.Remaining == 94, "short dialogue has 94 character slots remaining");
        DialogueOverflow.Find(new string('x', 23) + "&" + new string('x', 22) + "&" + new string('x', 19),
            portrait: true, meter: meter);
        Check(meter.Remaining == 14, "portrait meter sums unused space across all three lines");
        DialogueOverflow.Find(new string('x', 98), meter: meter);
        Check(meter.Remaining == 1, "one character remaining");
        DialogueOverflow.Find(new string('x', 99), meter: meter);
        Check(meter.Remaining == 0, "full dialogue has no remaining space");
        DialogueOverflow.Find("a&b&" + new string('x', 30) + " word", meter: meter);
        Check(meter.Lines.Count == 3 && meter.Lines[2].Used == 31 &&
            meter.Overflow == 4, "meter agrees with word-wrap overflow");
        Check(meter.Remaining == 0, "overflow cannot report spare capacity");
        DialogueOverflow.Find(@"a&b&c&\E0^1red/%", meter: meter);
        Check(meter.Overflow == 3, "meter excludes control tokens");
        DialogueOverflow.Find("*&x", meter: meter);
        Check(meter.Lines[1] == new DialogueOverflow.LineUsage(3, 33) &&
            meter.Lines[2] == new DialogueOverflow.LineUsage(0, 31), "meter accounts for automatic indentation");
        DialogueOverflow.Find(new string('x', 79), portrait: true, meter: meter);
        Check(meter.Lines.All(line => line.Limit == 26) && meter.Overflow == 1, "portrait meter width");
        DialogueOverflow.Find("a&b&c&😀", meter: meter);
        Check(meter.Overflow == 1, "meter counts one surrogate pair as one visible character");
        DialogueOverflow.Find("first&second&third&fourth", typer: 666, meter: meter);
        Check(meter.Lines.Count == 0 && meter.Overflow == 0, "exempt writer has no meter");

        string contexts = "global.typer = 36; MESSAGE; if (a) { global.typer = 97; MESSAGE; " +
            "if (b) { scr_speaker(        ); MESSAGE; d_make(); } else { MESSAGE; } " +
            "MESSAGE; W = instance_create(70, 80, obj_writer); } MESSAGE; " +
            "global.typer = 667; MESSAGE; global.typer = dynamic; MESSAGE; d_make_plat();";
        var typerCursor = new DialogueOverflow.TyperCursor(contexts, 0);
        var writerIndex = new DialogueOverflow.WriterIndex(contexts, 0, contexts.Length);
        for (int offset = contexts.IndexOf("MESSAGE", StringComparison.Ordinal); offset >= 0;
            offset = contexts.IndexOf("MESSAGE", offset + 7, StringComparison.Ordinal))
        {
            Check(typerCursor.At(offset) == DialogueOverflow.FindTyperOverride(contexts, 0, offset),
                "incremental typer agrees at " + offset);
            Check(writerIndex.IsStandalone(offset, typerCursor.Path) == DialogueOverflow.UsesStandaloneWriter(contexts, 0, offset, contexts.Length),
                "indexed writer agrees at " + offset);
        }
    }
}

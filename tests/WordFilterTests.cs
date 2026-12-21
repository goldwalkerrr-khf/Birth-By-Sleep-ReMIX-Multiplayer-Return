using System;
using System.Diagnostics;
using System.Text;
using MirageNet.Net;

/// <summary>
/// The word filter for text other players see: links, a few mild words and the ways of hiding them, and innocent
/// words that contain listed ones. Adapted from insaniquarium-remastered (MIT): hosttests/wordfilter_test.cpp.
/// </summary>
internal static class WordFilterTests
{
    private static void Bad(string text)
    {
        if (!WordFilter.IsBad(text)) throw new Exception("should be filtered: \"" + text + "\"");
    }

    private static void Fine(string text)
    {
        if (WordFilter.IsBad(text)) throw new Exception("should pass: \"" + text + "\"");
    }

    public static void Links()
    {
        Bad("http://example.com"); Bad("see www.example"); Bad("example.com"); Bad("Example.COM");
        Bad("example dot com"); Bad("example . com"); Bad("join foo.gg now"); Bad("x://y");
        Fine("hello. nice game"); Fine("version 1.2"); Fine("cool... right?"); Fine("MirageNet 0.1.0+abc");
    }

    public static void Disguised()
    {
        // plain and leetspeak
        Bad("porn"); Bad("PORN"); Bad("p0rn"); Bad("ppporn"); Bad("$ex"); Bad("sh1t"); Bad("NUD3");
        // spaced and dotted letters
        Bad("p o r n"); Bad("p.o.r.n"); Bad("s e x"); Bad("well p o r n then");
        // short words on their own
        Bad("sex"); Bad("so sex"); Bad("nude");
    }

    public static void Scunthorpe()
    {
        Fine("class"); Fine("Scunthorpe"); Fine("therapist"); Fine("torpedo"); Fine("assess"); Fine("Middlesex");
        Fine("Penistone"); Fine("Cockburn"); Fine("grape"); Fine("analysis"); Fine("Insaniquarium");
        Fine("nice tank! 3 fish left"); Fine("Ventus"); Fine("Terra's Mirage Arena");
    }

    public static void EmptyAndLong()
    {
        Fine(""); Fine(null); Fine("   ");
        Check(WordFilter.Clean("") == "", "empty text must stay empty");
        Check(WordFilter.Clean(null) == null, "null must stay null");
        Check(WordFilter.Clean("porn") == WordFilter.Mask && WordFilter.Mask == "***", "Clean replaces the whole text");
        Check(WordFilter.Clean("hello") == "hello", "clean text is unchanged");

        // Long input in the shapes that stress each step (a long word, many single letters, many dots, " dot ")
        // must stay linear: 200 000 characters each, checked twice, takes under a second (a quadratic step would take
        // minutes). Real text is short: chat lines are cut at 300 characters and names at 32.
        string[] shapes = { "a", "a ", "a.", " dot " };
        var sw = Stopwatch.StartNew();
        foreach (string shape in shapes)
        {
            var sb = new StringBuilder();
            while (sb.Length < 200000) sb.Append(shape);
            string text = sb.ToString();
            Fine(text);
            Bad(text + " porn");
        }
        Check(sw.ElapsedMilliseconds < 5000, "long input took " + sw.ElapsedMilliseconds + " ms");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}

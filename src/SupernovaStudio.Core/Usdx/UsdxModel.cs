namespace SupernovaStudio.Core.Usdx;

public enum NoteKind : byte { Normal, Golden, Freestyle, Rap, GoldenRap }

public sealed class Note
{
    public uint StartMs { get; set; }
    public uint EndMs { get; set; }
    public sbyte Pitch { get; set; }
    public NoteKind Kind { get; set; }
    public string Text { get; set; } = "";
    /// <summary>0-based line in the source file (for writing edits back); -1 if unknown.</summary>
    public int SourceLine { get; set; } = -1;
}

public sealed class Phrase
{
    public uint StartMs { get; set; }
    public uint EndMs { get; set; }
    /// <summary>0 = solo/everyone, 1 = P1, 2 = P2 (duets).</summary>
    public byte Singer { get; set; }
    public string Text { get; set; } = "";
    public List<Note> Notes { get; } = new();
}

/// <summary>Mirrors SupernovaLyrics::Document in the firmware repo. Times are milliseconds.</summary>
public sealed class UsdxDocument
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public double Bpm { get; set; }
    public int GapMs { get; set; }
    public bool Relative { get; set; }
    /// <summary>#START (file unit: seconds).</summary>
    public uint StartMs { get; set; }
    /// <summary>#END (file unit: milliseconds); 0 = play to the end.</summary>
    public uint EndMs { get; set; }
    /// <summary>#VIDEOGAP (file unit: seconds); video runs this much ahead of the audio.</summary>
    public int VideoGapMs { get; set; }
    /// <summary>#PREVIEWSTART (file unit: seconds).</summary>
    public uint PreviewMs { get; set; }
    public bool Duet { get; set; }
    /// <summary>True if the body has BPM changes (B lines); Studio does not write those back.</summary>
    public bool HasTempoChanges { get; set; }
    public string Audio { get; set; } = "";
    public string Instrumental { get; set; } = "";
    public string Vocals { get; set; } = "";
    public string Cover { get; set; } = "";
    public string Background { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Language { get; set; } = "";
    public string Year { get; set; } = "";
    public string Edition { get; set; } = "";
    public string Tags { get; set; } = "";
    public string Creator { get; set; } = "";
    public string P1 { get; set; } = "";
    public string P2 { get; set; } = "";
    public List<Phrase> Phrases { get; } = new();
}

public enum UsdxError : byte
{
    Ok,
    Empty,
    TooBig,
    InvalidUtf8,
    BadHeader,
    BadNote,
    UnsupportedVersion,
    TooManyNotes,
    TooManyPhrases,
    LineTooLong,
}

public readonly record struct UsdxParseResult(UsdxError Error, UsdxDocument? Document)
{
    public bool Success => Error == UsdxError.Ok;
}

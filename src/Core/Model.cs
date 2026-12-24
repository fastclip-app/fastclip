namespace FastClip;

public enum ClipKind { Text = 1, Link = 2, Image = 3, Files = 4 }

[Flags] public enum ClipFlags { None = 0, Pinned = 1, Html = 2, Rtf = 4, Partial = 8, Alpha = 16, Whole = 32 /* Preview и есть весь текст */ }

/// <summary>Что лежит в теле записи. Числа записаны в базу: не менять.</summary>
public enum Part { Text = 1, Html = 2, Rtf = 3, Image = 4, Files = 5, Jpeg = 6, Png = 7, Raw = 8 }

/// <summary>Сырые данные из буфера обмена до разбора. Ключ: имя формата.</summary>
public sealed class RawClip
{
    public long Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string AppPath = "", Title = "", Url = "";
    public bool Partial;
    public readonly Dictionary<string, byte[]> Formats = [];
}

/// <summary>Разобранная запись, готовая к сохранению.</summary>
public sealed class NewClip
{
    public required ClipKind Kind; public ClipFlags Flags;
    public required byte[] Hash;            // по содержанию: одинаковое скопированное = одна запись
    public required string Preview;
    public long Time, Size; public int Width, Height, Color;
    public string AppPath = "", Title = "", Url = "", SearchText = "";
    public readonly List<(Part part, byte[] data)> Parts = [];
    public Pixels? Pixels;                  // кодируется при записи, если такой картинки ещё нет
    public byte[]? OriginalPng, Thumb;
    public bool Prepared, Draft;            // Draft: картинка записана быстро, плотно её сожмут позже
    public Dictionary<byte[], (byte[] stored, int codec)> Packed = new(ReferenceEqualityComparer.Instance);
}

public sealed record ClipRow(long Id, long Time, ClipKind Kind, ClipFlags Flags, int App, int Copies, long Size,
    int Width, int Height, int Color, string Preview, string Url, string Title, long ImageBlob)
{
    public bool Pinned => (Flags & ClipFlags.Pinned) != 0;
}

public sealed record AppInfo(int Id, string Path, string Name, long Count);

public readonly record struct Filter(ClipKind? Kind = null, int App = 0, bool Pinned = false, bool Deleted = false);

namespace Crew.Core.Board;

/// <summary>Compact person names for tight columns.</summary>
public static class Names
{
    public const int FirstNameMax = 6;

    /// <summary>
    /// "Mohamad Arfah Dabberni" → "Dabberni, Mohama"; "aya.shahal" → "shahal, aya". The last part, then the
    /// first part cut to <see cref="FirstNameMax"/> letters. One-part names are unchanged.
    /// </summary>
    public static string Short(string name)
    {
        var parts = name.Trim().Split([' ', '.', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return name.Trim();
        var first = parts[0].Length > FirstNameMax ? parts[0][..FirstNameMax] : parts[0];
        return $"{parts[^1]}, {first}";
    }
}

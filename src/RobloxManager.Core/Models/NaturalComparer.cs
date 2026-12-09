using System.Globalization;

namespace RobloxManager.Core.Models;

/// <summary>Compares names the way people read them: "Alt Farm 2" before "Alt Farm 10" (case-insensitive, current culture).</summary>
public sealed class NaturalComparer : IComparer<string?>
{
    public static NaturalComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i]))
                {
                    i++;
                }

                while (j < y.Length && char.IsAsciiDigit(y[j]))
                {
                    j++;
                }

                var a = x.AsSpan(si, i - si).TrimStart('0');
                var b = y.AsSpan(sj, j - sj).TrimStart('0');
                int byValue = a.Length != b.Length ? a.Length.CompareTo(b.Length) : a.SequenceCompareTo(b);
                if (byValue != 0)
                {
                    return byValue;
                }
            }
            else
            {
                int si = i, sj = j;
                while (i < x.Length && !char.IsAsciiDigit(x[i]))
                {
                    i++;
                }

                while (j < y.Length && !char.IsAsciiDigit(y[j]))
                {
                    j++;
                }

                int byText = string.Compare(x.Substring(si, i - si), y.Substring(sj, j - sj), CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
                if (byText != 0)
                {
                    return byText;
                }
            }
        }

        return (x.Length - i).CompareTo(y.Length - j);
    }
}

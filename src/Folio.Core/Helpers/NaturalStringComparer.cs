using System.Runtime.InteropServices;

namespace Folio.Core.Helpers;

/// <summary>
/// Compares strings using natural numeric ordering (e.g. "page2.png" before "page10.png"),
/// matching macOS localizedStandardCompare / Windows Explorer StrCmpLogicalW.
/// </summary>
public sealed class NaturalStringComparer : IComparer<string?>
{
    public static NaturalStringComparer Instance { get; } = new();

    private NaturalStringComparer() { }

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        if (OperatingSystem.IsWindows())
        {
            return StrCmpLogicalW(x, y);
        }

        return CompareFallback(x, y);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);

    private static int CompareFallback(string x, string y)
    {
        int ix = 0, iy = 0;
        while (ix < x.Length && iy < y.Length)
        {
            if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
            {
                int startX = ix;
                while (ix < x.Length && char.IsDigit(x[ix])) ix++;
                int startY = iy;
                while (iy < y.Length && char.IsDigit(y[iy])) iy++;

                var numX = x[startX..ix].TrimStart('0');
                var numY = y[startY..iy].TrimStart('0');

                if (numX.Length != numY.Length)
                {
                    return numX.Length.CompareTo(numY.Length);
                }

                int digitCmp = string.CompareOrdinal(numX, numY);
                if (digitCmp != 0) return digitCmp;

                int rawLenCmp = (ix - startX).CompareTo(iy - startY);
                if (rawLenCmp != 0) return rawLenCmp;
            }
            else
            {
                int cmp = string.Compare(
                    x.AsSpan(ix, 1).ToString(),
                    y.AsSpan(iy, 1).ToString(),
                    StringComparison.CurrentCultureIgnoreCase);
                if (cmp != 0) return cmp;
                ix++;
                iy++;
            }
        }
        return x.Length.CompareTo(y.Length);
    }
}

using System.Runtime.InteropServices;

namespace VideoTranslator.App;

/// <summary>Safety net: converts any Simplified characters in a translation with Windows' own table.</summary>
internal static class ChineseText
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(string locale, uint flags, string src, int srcLen,
        char[]? dest, int destLen, IntPtr version, IntPtr reserved, IntPtr sort);

    public static string ToTraditional(string text)
    {
        if (text.Length == 0) return text;
        const uint traditional = 0x04000000;
        var buffer = new char[text.Length * 2];
        int n = LCMapStringEx("zh-TW", traditional, text, text.Length, buffer, buffer.Length,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return n > 0 ? new string(buffer, 0, n) : text;
    }
}

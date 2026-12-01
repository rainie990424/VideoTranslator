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
        if (n <= 0) return text;
        // The table writes 臺 for 台, which is unusual in everyday Taiwan text (100 臺), so 台 is kept.
        if (n == text.Length)
            for (int i = 0; i < n; i++)
                if (text[i] == '台') buffer[i] = '台';
        return new string(buffer, 0, n);
    }
}

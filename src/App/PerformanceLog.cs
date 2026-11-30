using System.Globalization;
using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>Timing numbers only. What was said is never written to disk.</summary>
internal static class PerformanceLog
{
    public static void Write(SubtitleUpdate u, string setting, string mode)
    {
        try
        {
            var dir = Path.Combine(AppPaths.Root, "logs");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "performance-v2.csv");
            if (!File.Exists(file))
                File.WriteAllText(file, "time,setting,mode,language,audio_s,asr_s,translate_s,delay_s\r\n");
            File.AppendAllText(file, string.Format(CultureInfo.InvariantCulture,
                "{0:yyyy-MM-dd HH:mm:ss},{6},{7},{1},{2:0.0},{3:0.0},{4:0.0},{5:0.0}\r\n",
                DateTime.Now, u.Language, u.AudioSeconds, u.AsrSeconds, u.TranslateSeconds, u.DelaySeconds, setting, mode));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

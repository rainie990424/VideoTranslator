namespace VideoTranslator.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try { JobObject.ProtectChildren(); }
        catch (Exception e)
        {
            if (args.Length == 0)
                MessageBox.Show("無法建立背景程序保護，為避免停止後留下背景程序，程式不會啟動。\n" + e.Message, "VideoTranslator");
            return 2;
        }

        if (args.Length >= 3 && args[0] == "--selftest")
            return SelfTest.RunAsync(args[1], args[2]).GetAwaiter().GetResult();
        if (args.Length >= 2 && args[0] == "--hold")
            return SelfTest.HoldAsync(args[1]).GetAwaiter().GetResult();

        if (args.Length >= 2 && args[0] == "--uitest")
            return UiTest(args[1]);

        using var single = new Mutex(true, "VideoTranslator.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("VideoTranslator 已經開啟了。", "VideoTranslator");
            return 0;
        }
        ApplicationConfiguration.Initialize();
        UseDarkMode();
        // A plain message instead of the technical .NET error window.
        Application.ThreadException += (_, e) => MessageBox.Show(
            "程式發生錯誤。請把這個畫面截圖回報；建議關閉程式後重新開啟。\n\n" + e.Exception.Message,
            "VideoTranslator");
        Application.Run(new MainForm());
        return 0;
    }

    // Dark title bars, scroll bars and message boxes to match the window colours.
    private static void UseDarkMode()
    {
#pragma warning disable WFO5001
        Application.SetColorMode(SystemColorMode.Dark);
#pragma warning restore WFO5001
    }

    private static int UiTest(string reportPath)
    {
        var lines = new List<string>();
        int code = 1;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        ApplicationConfiguration.Initialize();
        UseDarkMode();
        var form = new MainForm();
        form.Shown += async (_, _) =>
        {
            try
            {
                await form.RunUiTestAsync(lines.Add, Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
                lines.Add("RESULT: PASS");
                code = 0;
            }
            catch (Exception e) { lines.Add("RESULT: FAIL " + e); }
            form.Close();
        };
        Application.Run(form);
        File.WriteAllLines(reportPath, lines);
        return code;
    }
}

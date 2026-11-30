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

        using var single = new Mutex(true, "VideoTranslator.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("VideoTranslator 已經開啟了。", "VideoTranslator");
            return 0;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace VaalCheck;

internal static class Program
{
    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            Console.OutputEncoding = Encoding.UTF8;
            return RunCli(args);
        }

        using var mutex = new Mutex(true, "Local\\PoE2PriceConverterTrayMutex", out bool createdNew);
        if (!createdNew)
        {
            return 0;
        }

        ApplicationConfiguration.Initialize();
        try
        {
            Application.Run(new TrayApp());
        }
        catch (Exception ex)
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            File.AppendAllText(Path.Combine(dir, "VaalCheck.log"), $"[FATAL] {ex}{Environment.NewLine}");
            return 1;
        }
        return 0;
    }

    private static string ResolveDictPath(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--dict") return args[i + 1];
        }

        var local = Path.Combine(AppContext.BaseDirectory, "dict_uk_en.json");
        if (File.Exists(local)) return local;

        var cwd = Path.Combine(Directory.GetCurrentDirectory(), "dict_uk_en.json");
        if (File.Exists(cwd)) return cwd;

        var parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "dict_uk_en.json"));
        if (File.Exists(parent)) return parent;

        return local;
    }

    private static int RunCli(string[] args)
    {
        if (args[0] == "--check-update")
        {
            var latest = UpdateChecker.GetLatestAsync().GetAwaiter().GetResult();
            Console.WriteLine($"зараз {UpdateChecker.Current}, останній випуск {latest?.ToString() ?? "невідомо"}");
            return latest is null ? 1 : 0;
        }

        var dictPath = ResolveDictPath(args);
        if (!File.Exists(dictPath))
        {
            Console.Error.WriteLine($"Словник не знайдено: {dictPath}");
            return 2;
        }

        var conv = ItemConverter.Load(dictPath);

        if (args[0] == "--convert" && args.Length >= 3)
        {
            var inPath = args[1];
            var outPath = args[2];
            var input = File.ReadAllText(inPath, Encoding.UTF8);
            var sw = Stopwatch.StartNew();
            var res = conv.ConvertText(input);
            sw.Stop();

            if (res is null)
            {
                Console.Error.WriteLine($"Вхідний файл не починається з '{conv.Trigger}'.");
                return 3;
            }

            File.WriteAllText(outPath, res.Text, new UTF8Encoding(false));
            Console.WriteLine($"OK {sw.Elapsed.TotalMilliseconds:F2} мс | рядків {res.TotalLines}, невпізнано {res.Unmatched.Count}");
            foreach (var m in res.Unmatched)
            {
                Console.WriteLine("  ? " + m);
            }
            return 0;
        }

        if (args[0] == "--selftest" && args.Length >= 2)
        {
            var dir = args[1];
            var files = Directory.GetFiles(dir, "*.uk.txt").OrderBy(f => f, StringComparer.Ordinal).ToArray();
            int total = 0;
            int bad = 0;
            var sw = Stopwatch.StartNew();

            foreach (var ukFile in files)
            {
                var enFile = Path.Combine(Path.GetDirectoryName(ukFile)!, Path.GetFileName(ukFile).Replace(".uk.", ".en."));
                var ukText = File.ReadAllText(ukFile, Encoding.UTF8);
                var expText = File.ReadAllText(enFile, Encoding.UTF8);
                var got = conv.ConvertText(ukText)?.Text ?? "";

                var gotLines = got.Split("\r\n");
                var expLines = expText.Replace("\r\n", "\n").Split('\n');
                int len = Math.Min(gotLines.Length, expLines.Length);
                for (int i = 0; i < len; i++)
                {
                    total++;
                    if (gotLines[i] != expLines[i])
                    {
                        bad++;
                        Console.WriteLine($"{Path.GetFileName(ukFile)}:");
                        Console.WriteLine($"  чекали {expLines[i]}");
                        Console.WriteLine($"  маємо  {gotLines[i]}");
                    }
                }
            }

            sw.Stop();
            Console.WriteLine($"рядків {total}, розбіжних {bad} ({sw.Elapsed.TotalMilliseconds:F2} мс)");
            return bad == 0 ? 0 : 1;
        }

        Console.WriteLine("Використання:");
        Console.WriteLine("  VaalCheck.exe --convert <вхід.txt> <вихід.txt> [--dict <словник.json>]");
        Console.WriteLine("  VaalCheck.exe --check-update");
        Console.WriteLine("  VaalCheck.exe --selftest <тека> [--dict <словник.json>]");
        return 1;
    }
}

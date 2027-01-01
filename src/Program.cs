using System.Text;

namespace Lux;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0)
            return RunCommand(args);

        // Schon offen: das vorhandene Fenster reicht.
        using var mutex = new Mutex(true, @"Local\Lux", out bool firstInstance);
        if (!firstInstance)
            return 0;

        Updater.CleanUp();
        ApplicationConfiguration.Initialize();
        Application.Run(new Flyout());
        return 0;
    }

    /// <summary>Für Verknüpfungen und Tastenkürzel: --set 50, --change +10 / -10, --dump; --restore für die Anmeldung.</summary>
    static int RunCommand(string[] args)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        if (args[0] == "--version")
        {
            output.WriteLine(Updater.Current);
            return 0;
        }
        if (args[0] == "--update")
            return Updater.RunCommand(output);
        var settings = Settings.Load();
        var monitors = Monitor.All();
        try
        {
            // Bei der Anmeldung: zuletzt gewählte Helligkeit erneut setzen, ohne erst zu lesen (der Samsung
            // verweigert das Lesen nach einem Neustart, nimmt Befehle aber an).
            if (args[0] == "--restore")
            {
                foreach (var monitor in monitors)
                    if (settings.For(monitor) is { } last)
                    {
                        monitor.Assume(last);
                        monitor.Set(last.Value);
                        output.WriteLine($"{monitor.Name}: {last.Value * 100 / last.Max} %");
                    }
                return 0;
            }
            // Alle gleichzeitig lesen. Wer nicht antwortet, behält die gemerkte Skala.
            Task.WaitAll(monitors.Select(monitor => Task.Run(() =>
            {
                if (!monitor.Read() && settings.For(monitor) is { } saved)
                    monitor.Assume(saved);
            })).ToArray());
            switch (args[0])
            {
                // Setzen geht auch bei Monitoren, die das Lesen verweigern; sie nehmen Befehle trotzdem an.
                case "--set" when args.Length > 1 && int.TryParse(args[1].TrimEnd('%'), out int percent):
                    foreach (var monitor in monitors)
                        monitor.Set(percent * monitor.Max / 100);
                    break;
                case "--change" when args.Length > 1 && int.TryParse(args[1].TrimEnd('%'), out int delta):
                    foreach (var monitor in monitors)
                        if ((monitor.Brightness ?? settings.For(monitor)?.Value) is int current)
                            monitor.Set(current + delta * monitor.Max / 100);
                    break;
                case "--dump":
                    break;
                default:
                    output.WriteLine("Aufruf: Lux.exe [--set <Prozent> | --change <+/-Prozent> | --dump | --restore | --update | --version]");
                    return 2;
            }
            foreach (var monitor in monitors)
                output.WriteLine($"{monitor.Name}{(monitor.IsPrimary ? " (Hauptmonitor)" : "")}: "
                    + (monitor.Brightness is int value ? $"{value * 100 / monitor.Max} %" : "antwortet nicht"));
            if (settings.Remember(monitors))
                settings.Save();
            return 0;
        }
        finally
        {
            Monitor.DisposeAll(monitors);
        }
    }
}

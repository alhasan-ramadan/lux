using System.Runtime.CompilerServices;

namespace Lux.Tests;

static class TestData
{
    /// <summary>Lenkt alle Dateien in einen Temp-Ordner um, damit Tests nie echte Einstellungen anfassen.</summary>
    [ModuleInitializer]
    internal static void UseTempFolder() =>
        Settings.Folder = Directory.CreateTempSubdirectory("lux-tests-").FullName;

    public static string PathOf(string file) => Path.Combine(Settings.Folder, file);
}

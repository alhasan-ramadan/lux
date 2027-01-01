namespace Lux.Tests;

// Gleiche Datei wie in FlyoutTests, deshalb nacheinander.
[Collection("settings.json")]
public class SettingsTests
{
    static Monitor Named(string key) => new(new FakeChannel(), key, key, true);

    [Fact]
    public void Werte_aus_Version_0_2_werden_uebernommen()
    {
        File.WriteAllText(TestData.PathOf("settings.json"), """{"Together":true,"LastBrightness":{"Samsung C24F390":25}}""");
        var settings = Settings.Load();
        Assert.True(settings.Together);
        Assert.Equal(new SavedBrightness(25, 100), settings.For(Named("Samsung C24F390")));
        settings.Save();
        Assert.DoesNotContain("LastBrightness", File.ReadAllText(TestData.PathOf("settings.json")));
        Assert.Equal(new SavedBrightness(25, 100), Settings.Load().For(Named("Samsung C24F390")));
    }

    [Theory]
    [InlineData("{kaputt")]
    [InlineData("""{"Monitors":null}""")]
    [InlineData("""{"Monitors":{"Test":{"Value":5,"Max":0}}}""")]
    public void Unbrauchbare_Werte_stoeren_nicht(string json)
    {
        File.WriteAllText(TestData.PathOf("settings.json"), json);
        Assert.Null(Settings.Load().For(Named("Test")));
    }

    [Fact]
    public void Skala_bleibt_beim_Wiederherstellen_erhalten()
    {
        var channel = new FakeChannel(200, 255);
        var monitor = new Monitor(channel, "Test", "Test", true);
        monitor.Read();
        var settings = new Settings();
        Assert.True(settings.Remember([monitor]));
        Assert.False(settings.Remember([monitor]));

        var later = new FakeChannel();
        var restored = new Monitor(later, "Test", "Test", true);
        restored.Assume(settings.For(restored)!);
        restored.Set(settings.For(restored)!.Value);
        restored.Dispose();
        Assert.Equal([200], later.Written);
    }

    [Fact]
    public void Gesperrte_Datei_bleibt_heil()
    {
        var path = TestData.PathOf("gesperrt.json");
        File.WriteAllText(path, "alt");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(DataFile.TryWrite(path, "neu"));
        Assert.Equal("alt", File.ReadAllText(path));
    }
}

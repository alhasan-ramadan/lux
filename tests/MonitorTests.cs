using System.Text;

namespace Lux.Tests;

public class MonitorTests
{
    static Monitor Create(FakeChannel channel) => new(channel, "Test", "Test", true);

    [Fact]
    public void Liest_Wert_und_Skala()
    {
        var monitor = Create(new(200, 255));
        Assert.True(monitor.Read());
        Assert.Equal((200, 255), (monitor.Brightness, monitor.Max));
    }

    [Fact]
    public void Gesetzter_Wert_gewinnt_gegen_spaetere_Antwort()
    {
        var channel = new FakeChannel(current: 40);
        var monitor = Create(channel);
        monitor.Set(70);
        monitor.Read();
        Assert.Equal(70, monitor.Brightness);
        monitor.Dispose();
        Assert.Equal(70, channel.Written[^1]);
    }

    [Fact]
    public void Schnelles_Ziehen_schreibt_den_letzten_Wert_und_speichert_einmal()
    {
        var channel = new FakeChannel();
        var monitor = Create(channel);
        for (int value = 0; value <= 100; value++)
            monitor.Set(value);
        monitor.Dispose();
        Assert.Equal(100, channel.Written[^1]);
        Assert.True(channel.Written.Count < 10);
        Assert.Equal(1, channel.Saves);
        Assert.True(channel.Disposed);
    }

    [Fact]
    public void Ohne_Aenderung_wird_nichts_im_Monitor_gespeichert()
    {
        var channel = new FakeChannel();
        var monitor = Create(channel);
        monitor.Read();
        monitor.Dispose();
        Assert.Equal(0, channel.Saves);
    }

    [Fact]
    public async Task Befehle_ueberschneiden_sich_nie()
    {
        var channel = new FakeChannel(answers: false);
        var monitor = Create(channel);
        var reading = Task.Run(monitor.Read, TestContext.Current.CancellationToken);
        for (int value = 0; value < 20; value++)
        {
            monitor.Set(value);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        monitor.Dispose();
        Assert.False(await reading);
        Assert.False(channel.Overlapped);
    }

    [Fact]
    public void Einzelnes_Modell_behaelt_seinen_Namen_als_Schluessel() =>
        Assert.Equal([("Acer A", "Acer A"), ("Samsung B", "Samsung B")],
            Monitor.Distinguish([("Acer A", "1"), ("Samsung B", "2")]));

    [Fact]
    public void Gleiche_Modelle_bekommen_eigene_Schluessel() =>
        Assert.Equal([("Dell X 1", "Dell X [5&a]"), ("Acer A", "Acer A"), ("Dell X 2", "Dell X [5&b]")],
            Monitor.Distinguish([("Dell X", "5&a"), ("Acer A", "1"), ("Dell X", "5&b")]));

    [Fact]
    public void Modellname_kommt_aus_den_Monitordaten()
    {
        var edid = new byte[128];
        edid[72 + 3] = 0xFC;
        Encoding.ASCII.GetBytes("C24F390\n     ").CopyTo(edid, 72 + 5);
        Assert.Equal("C24F390", Monitor.ModelFromEdid(edid));
        Assert.Null(Monitor.ModelFromEdid(new byte[10]));
    }
}

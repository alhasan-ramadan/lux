using System.Runtime.ExceptionServices;

namespace Lux.Tests;

[Collection("settings.json")]
public class FlyoutTests
{
    /// <summary>Führt den Test auf einem Fenster-Thread aus, ohne das Fenster zu zeigen.</summary>
    static void OnWindowThread(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            try { test(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            ExceptionDispatchInfo.Throw(error);
    }

    static void Pump(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.True(task.IsCompletedSuccessfully);
    }

    static Monitor Create(FakeChannel channel, string name) => new(channel, name, name, false);

    [Fact]
    public void Stufe_gilt_auch_fuer_Monitore_die_noch_nicht_geantwortet_haben() => OnWindowThread(() =>
    {
        FakeChannel fast = new(40), slow = new(80, 200);
        slow.Ready.Reset();
        using var flyout = new Flyout(new Settings(), [Create(fast, "A"), Create(slow, "B")]);
        var loading = flyout.LoadValuesAsync();
        flyout.SetAll(50);
        slow.Ready.Set();
        Pump(loading);
        Assert.Equal([50, 100], flyout.Rows.Select(r => r.Bar.Value));
        Monitor.DisposeAll(flyout.Rows.Select(r => r.Monitor));
        Assert.Equal(50, fast.Written[^1]);
        Assert.Equal(100, slow.Written[^1]);
    });

    [Fact]
    public void Mit_gemerktem_Wert_sofort_bedienbar_und_die_Wahl_bleibt() => OnWindowThread(() =>
    {
        var channel = new FakeChannel(80);
        channel.Ready.Reset();
        var settings = new Settings { Monitors = { ["A"] = new(25, 100) } };
        using var flyout = new Flyout(settings, [Create(channel, "A")]);
        var row = flyout.Rows[0];
        Assert.True(row.Bar.Enabled);
        Assert.Equal("≈ 25 %", row.Value.Text);
        var loading = flyout.LoadValuesAsync();
        row.Bar.Value = 60;
        channel.Ready.Set();
        Pump(loading);
        Assert.Equal(60, row.Bar.Value);
        row.Monitor.Dispose();
        Assert.Equal(60, channel.Written[^1]);
    });

    [Fact]
    public void Schliessen_versteckt_zuerst_und_laeuft_nur_einmal() => OnWindowThread(() =>
    {
        var channel = new FakeChannel(40);
        var flyout = new Flyout(new Settings { CheckForUpdates = false }, [Create(channel, "A")]) { Opacity = 0 };
        int closedCount = 0;
        flyout.FormClosed += (_, _) => closedCount++;
        flyout.Show();
        Pump(Task.Delay(500));   // Erst nach 300 ms schließt ein Fokusverlust das Fenster.
        if (closedCount == 0)
        {
            flyout.SetAll(50);
            flyout.Close();
            Assert.Equal(50, channel.Written[^1]);
        }
        Assert.Equal(1, closedCount);
        Assert.True(channel.Disposed);
        Assert.False(channel.Overlapped);
    });

    [Fact]
    public void Ohne_Wahl_zaehlt_die_Antwort_des_Monitors() => OnWindowThread(() =>
    {
        var channel = new FakeChannel(80);
        var settings = new Settings { Monitors = { ["A"] = new(25, 100) } };
        using var flyout = new Flyout(settings, [Create(channel, "A")]);
        Pump(flyout.LoadValuesAsync());
        Assert.Equal(80, flyout.Rows[0].Bar.Value);
        Assert.Equal("80 %", flyout.Rows[0].Value.Text);
        Assert.Empty(channel.Written);
    });
}

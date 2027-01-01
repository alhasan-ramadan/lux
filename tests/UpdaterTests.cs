using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Lux.Tests;

public sealed class UpdaterTests : IDisposable
{
    const string Base = "https://github.com/alhasan-ramadan/lux/releases/download/v9.1.0/";
    static readonly byte[] NewProgram = Encoding.ASCII.GetBytes("neues Programm");

    readonly string folder = Directory.CreateTempSubdirectory("lux-update-").FullName;
    string Program => Path.Combine(folder, "Lux.exe");

    public UpdaterTests() => File.WriteAllText(Program, "alt");

    public void Dispose()
    {
        Updater.Handler = null;
        Directory.Delete(folder, recursive: true);
    }

    static string Json(string tag = "v9.1.0", string location = Base) => $$"""
        {"tag_name":"{{tag}}","assets":[
          {"name":"Lux.exe","browser_download_url":"{{location}}Lux.exe"},
          {"name":"Lux.exe.sha256","browser_download_url":"{{location}}Lux.exe.sha256"}]}
        """;

    sealed class FakeNet(string checksum) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(request.RequestUri!.AbsoluteUri switch
            {
                "https://api.github.com/repos/alhasan-ramadan/lux/releases/latest" => Answer(Encoding.UTF8.GetBytes(Json())),
                Base + "Lux.exe" => Answer(NewProgram),
                Base + "Lux.exe.sha256" => Answer(Encoding.ASCII.GetBytes($"{checksum}  Lux.exe\r\n")),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });

        static HttpResponseMessage Answer(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
    }

    static string GoodChecksum => Convert.ToHexString(SHA256.HashData(NewProgram)).ToLowerInvariant();

    [Fact]
    public async Task Tauscht_das_Programm_aus_und_behaelt_das_alte_daneben()
    {
        Updater.Handler = new FakeNet(GoodChecksum);
        await Updater.InstallAsync(await Updater.LatestAsync(), Program, _ => "9.1.0");
        Assert.Equal("neues Programm", File.ReadAllText(Program));
        Assert.Equal("alt", File.ReadAllText(Path.Combine(folder, "Lux.alt.exe")));
        Assert.False(File.Exists(Path.Combine(folder, "Lux.neu.exe")));
    }

    [Theory]
    [InlineData(false, "9.1.0")]   // Prüfsumme falsch
    [InlineData(true, "")]         // startet nicht
    [InlineData(true, "9.0.0")]    // andere Version als angekündigt
    public async Task Bei_Fehlern_bleibt_das_alte_Programm(bool checksumFits, string started)
    {
        Updater.Handler = new FakeNet(checksumFits ? GoodChecksum : new string('0', 64));
        var release = await Updater.LatestAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => Updater.InstallAsync(release, Program, _ => started));
        Assert.Equal("alt", File.ReadAllText(Program));
        Assert.Equal([Program], Directory.GetFiles(folder));
    }

    [Theory]
    [InlineData("v9.1.0", "https://example.com/")]
    [InlineData("v9.1.0", "https://github.com/jemand-anders/lux/releases/download/v9.1.0/")]
    [InlineData("neueste", Base)]
    public void Fremde_Adressen_und_Versionen_werden_abgelehnt(string tag, string location) =>
        Assert.Throws<InvalidDataException>(() => Updater.Parse(Json(tag, location)));

    [Fact]
    public void Vergleicht_Versionen_als_Zahlen()
    {
        var current = Updater.Current;
        Assert.False(Updater.IsNewer(current.ToString()));
        Assert.True(Updater.IsNewer($"{current.Major}.{current.Minor + 10}.0"));
        Assert.False(Updater.IsNewer("0.0.9"));
        Assert.False(Updater.IsNewer(null));
    }
}

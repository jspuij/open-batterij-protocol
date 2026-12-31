using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Obp.Node.Storage;

namespace Obp.Node.Tests;

/// <summary>
/// De records uit de E2E-simulatie van firmware v1 (testvectors/fw/e2e-v1-*.hex, gemaakt door
/// firmware/test_host/main/test_e2e.c: P1, Growatt met vertraging, Envoy, v0 → v1-epoch, volle ring) gaan door
/// de opslag van het knooppunt. Elk record moet opgeslagen worden zonder weigering en zonder bijzonderheid (ook
/// geen <c>opgeslagen-ongeldig</c>). Eén uitzondering bij de volle ring: een <c>q</c> vóór de eerste <c>d</c> die
/// nog in de ring staat, verwijst naar een <c>d</c> die al gewist is (ouder dan de capaciteit van de ring); dat
/// mag <c>beschrijving-onbekend</c> zijn. Elke <c>q</c> ná die <c>d</c> moet schoon zijn (vastpinnen werkt).
/// </summary>
public sealed class FirmwareE2eStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("obp-fw-e2e-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static List<byte[]> Records(string naam)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName, "testvectors", "fw", naam);
        return File.ReadAllLines(path).Where(l => l.Length > 0).Select(Convert.FromHexString).ToList();
    }

    [Theory]
    [InlineData("e2e-v1-v60.hex")]
    [InlineData("e2e-v1-vmax.hex")]
    [InlineData("e2e-v1-ringvol.hex")]
    public void Firmware_e2e_records_are_stored_clean(string naam)
    {
        var records = Records(naam);
        Assert.NotEmpty(records);
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1798761600 + 200000));
        var store = new RecordStore(_dir, clock);
        var soorten = new List<string>();
        foreach (var b in records)
        {
            var outcome = store.Store("obp-0123456789ab", b);
            var d = Obp.Core.Records.ObpDecoder.Decode(b);
            var soort = $"{d.Envelope?.Versie}/{d.Envelope?.Soort}";
            var stored = Assert.IsType<StoreOutcome.Stored>(outcome);
            Assert.False(stored.Duplicate);
            if (stored.Marker is not null)
            {
                Assert.Equal(StoreOutcome.BeschrijvingOnbekend, stored.Marker);
                Assert.Equal("1/q", soort);
                Assert.DoesNotContain("1/d", soorten);
            }
            soorten.Add(soort);
        }
        // er zit een v1-d en minstens één v1-q in
        Assert.Contains("1/d", soorten);
        Assert.Contains("1/q", soorten);
    }
}

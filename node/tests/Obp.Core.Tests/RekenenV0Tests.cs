using System.Text.Json;
using Obp.Core.Rekenen;

namespace Obp.Core.Tests;

/// <summary>De v0-port moet <c>testvectors/correctie/scenarios.json</c> exact halen (zoals test_correctie.py).</summary>
public class RekenenV0Tests
{
    private static readonly V0Params P = new();

    private static JsonDocument Vectoren() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(TestVectorTests.RepoRoot(), "testvectors", "correctie", "scenarios.json")));

    private static decimal? Dec(JsonElement e, string naam) =>
        e.TryGetProperty(naam, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetDecimal() : null;

    internal static V0Invoer Invoer(JsonElement d) => new(
        d.GetProperty("ts").GetInt64(), Dec(d, "afname"), Dec(d, "terug"), Dec(d, "geladen"), Dec(d, "ontladen"),
        Dec(d, "soc_min"), d.GetProperty("pv_max").GetDecimal(), d.GetProperty("nacht").GetBoolean(),
        d.TryGetProperty("reden", out var r) ? r.GetString() : null);

    [Fact]
    public void Afgeleide_parameters()
    {
        Assert.Equal(257.5m, P.EpsWh);
        Assert.Equal(4610m, P.MaxNetWh);
        Assert.Equal(2872m, P.MaxBatWh);
        Assert.Equal(2598.75m, P.VervalWh);
    }

    public static TheoryData<string> Namen()
    {
        using var doc = Vectoren();
        var t = new TheoryData<string>();
        foreach (var s in doc.RootElement.GetProperty("scenarios").EnumerateArray())
        {
            t.Add(s.GetProperty("naam").GetString()!);
        }

        return t;
    }

    [Theory]
    [MemberData(nameof(Namen))]
    public void Scenario(string naam)
    {
        using var doc = Vectoren();
        var echtVanaf = doc.RootElement.GetProperty("echt_vanaf").GetInt64();
        var sc = doc.RootElement.GetProperty("scenarios").EnumerateArray().Single(s => s.GetProperty("naam").GetString() == naam);
        var kw = sc.GetProperty("kwartieren").EnumerateArray().ToList();
        var (res, _) = V0Correctie.Bereken(kw.Select(k => Invoer(k.GetProperty("in"))),
            new V0Toestand(sc.GetProperty("start_g").GetDecimal()), P, echtVanaf);
        Assert.Equal(kw.Count, res.Count);
        for (var i = 0; i < kw.Count; i++)
        {
            var r = res[i];
            foreach (var veld in kw[i].GetProperty("uit").EnumerateObject())
            {
                object? werkelijk = veld.Name switch
                {
                    "geldig" => r.Geldig,
                    "reden" => r.Reden,
                    "proef" => r.Proef,
                    "netlading" => r.Netlading,
                    "naar_net" => r.NaarNet,
                    "eps" => r.Eps,
                    "huisdeel" => r.Huisdeel,
                    "correctie" => r.Correctie,
                    "g" => r.G,
                    _ => throw new InvalidOperationException(veld.Name),
                };
                object? verwacht = veld.Value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.String => veld.Value.GetString(),
                    JsonValueKind.Number => veld.Value.GetDecimal(),
                    _ => null,
                };
                Assert.True(Equals(verwacht, werkelijk), $"{naam} {r.Ts} {veld.Name}: verwacht {verwacht}, kreeg {werkelijk}");
            }
        }

        var tot = V0Correctie.Totaal(res, P);
        var t = sc.GetProperty("totaal");
        Assert.Equal(t.GetProperty("correctie").GetDecimal(), tot.Correctie);
        Assert.Equal(t.GetProperty("netlading").GetDecimal(), tot.Netlading);
        Assert.Equal(t.GetProperty("nl_maand").GetDecimal(), tot.NlMaand);
        Assert.Equal(t.GetProperty("bn_maand").GetDecimal(), tot.BnMaand);
        Assert.Equal(t.GetProperty("maandmethode").GetDecimal(), tot.Maandmethode);
    }

    [Fact]
    public void Pv_grens()
    {
        const decimal nom = 950m;
        Assert.Equal((0m, "nacht"), V0Correctie.PvGrens(100, 400, true, false, nom));
        Assert.Equal((300m, "teller"), V0Correctie.PvGrens(100, 400, false, true, nom));
        Assert.Equal((nom, "nominaal"), V0Correctie.PvGrens(null, 400, false, true, nom));
        Assert.Equal((nom, "terugloop"), V0Correctie.PvGrens(400, 300, false, true, nom));
        Assert.Equal((nom, "stilstand"), V0Correctie.PvGrens(400, 400, false, true, nom));
        Assert.Equal((0m, "teller"), V0Correctie.PvGrens(400, 400, false, false, nom));
    }

    [Fact]
    public void Maandmethode_per_kalendermaand()
    {
        V0Resultaat R(long ts, decimal nl, decimal bn) => new(ts, true, null, 0, 0, 0, 0, 0, 0, nl, bn, true);
        var rs = new[] { R(0, 1000, 0), R(1, 0, 1000) };
        Assert.Equal(1000m, V0Correctie.Totaal(rs, P).Maandmethode);
        Assert.Equal(0m, V0Correctie.Totaal(rs, P, ts => ts == 0 ? "2027-01" : "2027-02").Maandmethode);
    }
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Obp.Core.Cbor;
using Obp.Core.Records.V1;

namespace Obp.Node.Storage;

/// <summary>
/// JSON-weergave van een apparaatbeschrijving (<c>d</c>), met de veldnamen van records-v1.md. Informatief: de CBOR is
/// normatief en de hash gaat altijd over de CBOR-bytes. Ontbrekende optionele velden worden weggelaten.
/// </summary>
public static class DescriptionJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static Dictionary<string, object?> From(DeviceDescription d, IReadOnlyDictionary<string, CborNode>? vendor = null)
    {
        var json = new Dictionary<string, object?>
        {
            ["apparaat"] = new Dictionary<string, object?>
            {
                ["merk"] = d.Device.Brand,
                ["model"] = d.Device.Model,
                ["hardware"] = d.Device.Hardware,
                ["firmware"] = d.Device.Firmware,
                ["serie"] = d.Device.Serial,
            },
            ["bronnen"] = d.Sources.OrderBy(kv => kv.Key).ToDictionary(kv => Id(kv.Key), kv => (object?)new Dictionary<string, object?>
            {
                ["type"] = kv.Value.Type,
                ["serienummers"] = kv.Value.Serials.Select(s => new Dictionary<string, string> { ["rol"] = s.Role, ["serie"] = s.Serial }).ToList(),
                ["meter_id"] = kv.Value.MeterId,
                ["label"] = kv.Value.Label,
            }),
            ["kanalen"] = d.Channels.OrderBy(kv => kv.Key).ToDictionary(kv => Id(kv.Key), kv => (object?)Channel(kv.Value)),
            ["tijdstip_ms"] = d.CreatedMs,
        };
        if (vendor is not null) json["leverancier"] = vendor.ToDictionary(kv => kv.Key, kv => Value(kv.Value));
        return json;
    }

    private static Dictionary<string, object?> Channel(ChannelInfo c) => new()
    {
        ["bron"] = c.Source,
        ["grootheid"] = c.Quantity,
        ["richting"] = c.Direction,
        ["meetpunt"] = c.MeasuringPoint,
        ["instantie"] = c.Instance,
        ["eenheid"] = c.Unit,
        ["exponent"] = c.Exponent,
        ["factor"] = c.Factor is { } f ? new object[] { f.Numerator, f.Denominator } : null,
        ["resolutie"] = c.Resolution,
        ["soort"] = c.Kind,
        ["reset"] = c.Reset,
        ["wrap"] = c.Wrap,
        ["interval_ms"] = c.IntervalMs,
        ["vertraging_s"] = c.DelayS,
        ["verversing_s"] = c.RefreshS,
        ["tijdsoort"] = c.TimeKind,
        ["bron_klok_onzeker_s"] = c.SourceClockUncertaintyS,
        ["methode"] = c.Method is { } m
            ? new Dictionary<string, object?> { ["naam"] = m.Name, ["gap_max_s"] = m.GapMaxS, ["dode_zone_w"] = m.DeadZoneW }
            : null,
        ["label"] = c.Label,
    };

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Willekeurige CBOR als JSON-waarde: bytes als hex, mapsleutels als tekst.</summary>
    public static object? Value(CborNode n) => n switch
    {
        CUInt u => u.Value,
        CNInt i => i.Value,
        CText t => t.Value,
        CBytes b => Convert.ToHexStringLower(b.Value),
        CArray a => a.Items.Select(Value).ToList(),
        CMap m => m.Entries.ToDictionary(e => e.Key switch
        {
            CText t => t.Value,
            CUInt u => Id(u.Value),
            _ => e.Key.ToString(),
        }, e => Value(e.Value)),
        _ => null,
    };
}

using System.Formats.Cbor;

namespace Obp.Core.Cbor;

/// <summary>Waarom een record is geweigerd. De namen zijn die uit het contract.</summary>
public enum RejectReason
{
    NietCanoniek,
    Schema,

    /// <summary>Recordversie (sleutel 0) die dit knooppunt niet kent. Tijdelijk: het apparaat bewaart het record.</summary>
    VersieOnbekend,
}

public sealed class CborRejectException(RejectReason reason, string detail) : Exception(detail)
{
    public RejectReason Reason { get; } = reason;

    public string WireReason => Reason.Wire();
}

public static class RejectReasonExtensions
{
    /// <summary>De reden zoals die op de lijn staat.</summary>
    public static string Wire(this RejectReason r) => r switch
    {
        RejectReason.NietCanoniek => "niet-canoniek",
        RejectReason.VersieOnbekend => "versie-onbekend",
        _ => "schema",
    };
}

/// <summary>Het deel van het CBOR-datamodel dat het OBP-contract toestaat.</summary>
public abstract record CborNode;

public sealed record CUInt(ulong Value) : CborNode;

/// <summary>Negatief geheel getal (major type 1). Value is altijd &lt; 0.</summary>
public sealed record CNInt(long Value) : CborNode;

public sealed record CText(string Value) : CborNode;

public sealed record CBytes(byte[] Value) : CborNode
{
    public bool Equals(CBytes? other) => other is not null && Value.AsSpan().SequenceEqual(other.Value);
    public override int GetHashCode() => Value.Length;
}

public sealed record CNull : CborNode
{
    public static readonly CNull Instance = new();
}

public sealed record CArray(IReadOnlyList<CborNode> Items) : CborNode;

public sealed record CMap(IReadOnlyList<KeyValuePair<CborNode, CborNode>> Entries) : CborNode;

/// <summary>
/// Leest en schrijft deterministische CBOR (RFC 8949 §4.2.1) binnen het OBP-contract:
/// alleen uint, nint, tekst, bytes, null, arrays en maps; per map één sleuteltype.
/// Omdat alle sleutels in een map hetzelfde major type hebben, valt de .NET-volgorde
/// "eerst op lengte" (Canonical) samen met de volgorde op bytes van het contract.
/// </summary>
public static class CborTree
{
    /// <summary>Maximaal aantal niveaus; de bovenste waarde is niveau 1 (diepte 0).</summary>
    public const int MaxDepth = 16;

    public static CborNode Read(ReadOnlyMemory<byte> bytes)
    {
        var reader = new CborReader(bytes, CborConformanceMode.Canonical, allowMultipleRootLevelValues: false);
        try
        {
            var node = ReadNode(reader, 0);
            if (reader.BytesRemaining != 0)
            {
                throw new CborRejectException(RejectReason.NietCanoniek, "extra bytes na de waarde");
            }

            // Vangnet: wat .NET accepteert, moet opnieuw gecodeerd exact dezelfde bytes geven.
            if (!Write(node).AsSpan().SequenceEqual(bytes.Span))
            {
                throw new CborRejectException(RejectReason.NietCanoniek, "opnieuw coderen geeft andere bytes");
            }

            return node;
        }
        catch (CborContentException e)
        {
            throw new CborRejectException(RejectReason.NietCanoniek, e.Message);
        }
        catch (InvalidOperationException e)
        {
            throw new CborRejectException(RejectReason.NietCanoniek, e.Message);
        }
    }

    private static CborNode ReadNode(CborReader r, int depth)
    {
        if (depth >= MaxDepth)
        {
            throw new CborRejectException(RejectReason.Schema, "te diep genest");
        }

        switch (r.PeekState())
        {
            case CborReaderState.UnsignedInteger:
                return new CUInt(r.ReadUInt64());
            case CborReaderState.NegativeInteger:
            {
                // -1 - n; n past in een ulong, maar het contract staat alleen long toe.
                var n = r.ReadCborNegativeIntegerRepresentation();
                if (n > long.MaxValue)
                {
                    throw new CborRejectException(RejectReason.Schema, "negatief getal buiten bereik");
                }

                return new CNInt(-1L - (long)n);
            }
            case CborReaderState.TextString:
                return new CText(r.ReadTextString());
            case CborReaderState.ByteString:
                return new CBytes(r.ReadByteString());
            case CborReaderState.Null:
                r.ReadNull();
                return CNull.Instance;
            case CborReaderState.StartArray:
            {
                var len = r.ReadStartArray() ?? throw new CborRejectException(RejectReason.NietCanoniek, "indefinite array");
                var items = new List<CborNode>(len);
                for (var i = 0; i < len; i++)
                {
                    items.Add(ReadNode(r, depth + 1));
                }

                r.ReadEndArray();
                return new CArray(items);
            }
            case CborReaderState.StartMap:
            {
                var len = r.ReadStartMap() ?? throw new CborRejectException(RejectReason.NietCanoniek, "indefinite map");
                var entries = new List<KeyValuePair<CborNode, CborNode>>(len);
                Type? keyType = null;
                for (var i = 0; i < len; i++)
                {
                    var key = ReadNode(r, depth + 1);
                    var kt = key switch
                    {
                        CUInt => typeof(CUInt),
                        CText => typeof(CText),
                        _ => throw new CborRejectException(RejectReason.NietCanoniek, "mapsleutel moet uint of tekst zijn"),
                    };
                    if (keyType is not null && keyType != kt)
                    {
                        throw new CborRejectException(RejectReason.NietCanoniek, "gemengde sleuteltypes in een map");
                    }

                    keyType = kt;
                    entries.Add(new(key, ReadNode(r, depth + 1)));
                }

                r.ReadEndMap();
                return new CMap(entries);
            }
            case CborReaderState.StartIndefiniteLengthByteString or CborReaderState.StartIndefiniteLengthTextString:
                throw new CborRejectException(RejectReason.NietCanoniek, "indefinite string");
            default:
                throw new CborRejectException(RejectReason.Schema, $"type niet toegestaan: {r.PeekState()}");
        }
    }

    public static byte[] Write(CborNode node)
    {
        var w = new CborWriter(CborConformanceMode.Canonical, convertIndefiniteLengthEncodings: false);
        WriteNode(w, node);
        return w.Encode();
    }

    private static void WriteNode(CborWriter w, CborNode node)
    {
        switch (node)
        {
            case CUInt u: w.WriteUInt64(u.Value); break;
            case CNInt n: w.WriteInt64(n.Value); break;
            case CText t: w.WriteTextString(t.Value); break;
            case CBytes b: w.WriteByteString(b.Value); break;
            case CNull: w.WriteNull(); break;
            case CArray a:
                w.WriteStartArray(a.Items.Count);
                foreach (var item in a.Items)
                {
                    WriteNode(w, item);
                }

                w.WriteEndArray();
                break;
            case CMap m:
                w.WriteStartMap(m.Entries.Count);
                foreach (var (k, v) in m.Entries)
                {
                    WriteNode(w, k);
                    WriteNode(w, v);
                }

                w.WriteEndMap(); // Canonical: de writer sorteert en weigert dubbele sleutels
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(node));
        }
    }
}

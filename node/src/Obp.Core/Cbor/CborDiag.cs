using System.Text;

namespace Obp.Core.Cbor;

/// <summary>CBOR diagnostic notation (RFC 8949 §8), voor leesbare testvectoren en logs.</summary>
public static class CborDiag
{
    public static string Format(CborNode node)
    {
        var sb = new StringBuilder();
        Write(sb, node);
        return sb.ToString();
    }

    private static void Write(StringBuilder sb, CborNode node)
    {
        switch (node)
        {
            case CUInt u: sb.Append(u.Value); break;
            case CNInt n: sb.Append(n.Value); break;
            case CText t:
                sb.Append('"').Append(t.Value.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
                break;
            case CBytes b: sb.Append("h'").Append(Convert.ToHexString(b.Value).ToLowerInvariant()).Append('\''); break;
            case CNull: sb.Append("null"); break;
            case CArray a:
                sb.Append('[');
                for (var i = 0; i < a.Items.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    Write(sb, a.Items[i]);
                }

                sb.Append(']');
                break;
            case CMap m:
                sb.Append('{');
                for (var i = 0; i < m.Entries.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    Write(sb, m.Entries[i].Key);
                    sb.Append(": ");
                    Write(sb, m.Entries[i].Value);
                }

                sb.Append('}');
                break;
        }
    }
}

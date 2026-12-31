using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Obp.Node.Storage;

public enum Role
{
    /// <summary>Een ESP32: mag records en blokken aanleveren, niet lezen.</summary>
    Device,

    /// <summary>Alleen-lezen (bijvoorbeeld Home Assistant): mag <c>GET /v1/devices*</c>, verder niets.</summary>
    Lezer,

    /// <summary>Beheer: mag lezen.</summary>
    Beheer,
}

/// <summary>Wie er achter een token zit.</summary>
public sealed record Principal(string Name, Role Role)
{
    public bool CanRead => Role is Role.Lezer or Role.Beheer;
}

/// <summary>
/// Tokens. Alleen de SHA-256 van een token wordt bewaard. Een token is 32 willekeurige
/// bytes (base64url); opzoeken gebeurt op de hash, dus de looptijd verraadt niets over het token zelf.
/// </summary>
public sealed class TokenStore
{
    public const string AdminDevice = "beheer";

    private readonly string _cs;

    public TokenStore(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _cs = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dataDir, "obp.db") }.ToString();
        using var c = Open();
        Schema.Migrate(c);
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        using var p = c.CreateCommand();
        p.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        p.ExecuteNonQuery();
        return c;
    }

    /// <summary>
    /// Maakt een nieuw token en geeft het (eenmalig) terug. Een apparaattoken moet een geldig device_id hebben
    /// (<c>obp-</c> plus 12 hex-tekens in kleine letters, of de v1-vorm <c>soort:id</c>); anders weigert het knooppunt elk record als <c>ander-apparaat</c>.
    /// </summary>
    /// <exception cref="ArgumentException">Ongeldig device_id bij een apparaattoken.</exception>
    public string Create(string name, Role role)
    {
        if (role == Role.Device && !Obp.Core.Records.V1.RecordCodecV1.IsValidDeviceId(name))
        {
            throw new ArgumentException(
                $"'{name}' is geen geldig device_id: verwacht 'obp-' plus 12 hex-tekens in kleine letters (obp-0123456789ab) " +
                "of de v1-vorm soort:id (esp32:0123456789ab)",
                nameof(name));
        }

        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO tokens(token_hash, device_id, created_at, role) VALUES ($h, $d, $t, $r)";
        cmd.Parameters.AddWithValue("$h", SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(token)));
        cmd.Parameters.AddWithValue("$d", name);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$r", RoleName(role));
        cmd.ExecuteNonQuery();
        return token;
    }

    /// <summary>Apparaattoken; de naam <see cref="AdminDevice"/> geeft (zoals vroeger) een beheertoken.</summary>
    public string Create(string deviceId) => Create(deviceId, deviceId == AdminDevice ? Role.Beheer : Role.Device);

    /// <summary>De houder van een token, of null.</summary>
    public Principal? Resolve(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128)
        {
            return null;
        }

        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT device_id, role FROM tokens WHERE token_hash = $h";
        cmd.Parameters.AddWithValue("$h", SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(token)));
        using var rd = cmd.ExecuteReader();
        if (!rd.Read())
        {
            return null;
        }

        Role? role = rd.GetString(1) switch
        {
            "device" => Role.Device,
            "lezer" => Role.Lezer,
            "beheer" => Role.Beheer,
            _ => null,
        };
        return role is { } r ? new Principal(rd.GetString(0), r) : null;
    }

    private static string RoleName(Role r) => r switch
    {
        Role.Device => "device",
        Role.Lezer => "lezer",
        Role.Beheer => "beheer",
        _ => throw new ArgumentOutOfRangeException(nameof(r)),
    };

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

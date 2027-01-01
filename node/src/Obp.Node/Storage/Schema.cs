using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Obp.Node.Storage;

internal static class Schema
{
    private static string AppendOnly(string table) => $"""
        CREATE TRIGGER IF NOT EXISTS {table}_geen_update BEFORE UPDATE ON {table}
        BEGIN SELECT RAISE(ABORT, '{table}: alleen toevoegen'); END;
        CREATE TRIGGER IF NOT EXISTS {table}_geen_delete BEFORE DELETE ON {table}
        BEGIN SELECT RAISE(ABORT, '{table}: alleen toevoegen'); END;
        """;

    public static readonly string Sql = $"""
        CREATE TABLE IF NOT EXISTS records (
            device_id    TEXT    NOT NULL,
            epoch        INTEGER NOT NULL,
            seq          INTEGER NOT NULL,
            kind         TEXT    NOT NULL CHECK (kind IN ('q','gap')),
            period_start INTEGER,
            hash         BLOB    NOT NULL UNIQUE,
            prev_hash    BLOB    NOT NULL,
            gap_kind     TEXT,
            gap_epoch    INTEGER,
            gap_from     INTEGER,
            gap_to       INTEGER,
            bytes        BLOB    NOT NULL,
            received_at  INTEGER NOT NULL,
            PRIMARY KEY (device_id, epoch, seq)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS records_gap ON records(device_id, gap_epoch, gap_from) WHERE kind = 'gap';

        CREATE TABLE IF NOT EXISTS rejected (
            id          INTEGER PRIMARY KEY,
            device_id   TEXT    NOT NULL,
            epoch       INTEGER,
            seq         INTEGER,
            reason      TEXT    NOT NULL,
            detail      TEXT,
            hash        BLOB    NOT NULL,
            bytes       BLOB    NOT NULL,
            received_at INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS rejected_dev ON rejected(device_id, hash);
        CREATE INDEX IF NOT EXISTS rejected_seq ON rejected(device_id, epoch, seq);

        CREATE TABLE IF NOT EXISTS blocks (
            hash        BLOB    PRIMARY KEY,
            size        INTEGER NOT NULL,
            received_at INTEGER NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS block_refs (
            record_hash BLOB NOT NULL,
            device_id   TEXT NOT NULL,
            source      TEXT NOT NULL,
            block_hash  BLOB NOT NULL,
            PRIMARY KEY (record_hash, source)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS block_refs_hash ON block_refs(block_hash, device_id);

        CREATE TABLE IF NOT EXISTS block_lost (
            device_id   TEXT    NOT NULL,
            block_hash  BLOB    NOT NULL,
            reported_at INTEGER NOT NULL,
            PRIMARY KEY (device_id, block_hash)
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS tokens (
            token_hash BLOB PRIMARY KEY,
            device_id  TEXT NOT NULL,
            created_at INTEGER NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS meta (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS arrivals (
            rx_id     INTEGER PRIMARY KEY AUTOINCREMENT,
            device_id TEXT    NOT NULL,
            epoch     INTEGER NOT NULL,
            seq       INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS arrivals_dev ON arrivals(device_id, rx_id);
        CREATE INDEX IF NOT EXISTS records_time ON records(device_id, period_start) WHERE kind = 'q';

        CREATE TABLE IF NOT EXISTS beschrijvingen (
            hash        BLOB    PRIMARY KEY,
            device_id   TEXT    NOT NULL,
            epoch       INTEGER NOT NULL,
            seq         INTEGER NOT NULL,
            bytes       BLOB    NOT NULL,
            json        TEXT    NOT NULL,
            received_at INTEGER NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS onbekend (
            hash        BLOB    PRIMARY KEY,
            device_id   TEXT    NOT NULL,
            epoch       INTEGER NOT NULL,
            seq         INTEGER NOT NULL,
            versie      INTEGER NOT NULL,
            soort       TEXT    NOT NULL,
            received_at INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS onbekend_dev ON onbekend(device_id, epoch, seq);

        CREATE TABLE IF NOT EXISTS installaties (
            id          TEXT    PRIMARY KEY,
            aangemaakt  INTEGER NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS installatie_versies (
            installatie_id TEXT    NOT NULL,
            versie         INTEGER NOT NULL,
            hash           BLOB    NOT NULL,
            cbor           BLOB    NOT NULL,
            geldig_vanaf   INTEGER NOT NULL,
            aangemaakt     INTEGER NOT NULL,
            verbintenis    BLOB,
            PRIMARY KEY (installatie_id, versie)
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS registratie (
            installatie_id TEXT    NOT NULL,
            versie         INTEGER NOT NULL,
            hash           BLOB    NOT NULL,
            cbor           BLOB    NOT NULL,
            geldig_vanaf   INTEGER NOT NULL,
            aangemaakt     INTEGER NOT NULL,
            verbintenis    BLOB,
            PRIMARY KEY (installatie_id, versie)
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS apparaat_installatie (
            device_id      TEXT    PRIMARY KEY,
            installatie_id TEXT    NOT NULL,
            aangemaakt     INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS apparaat_installatie_inst ON apparaat_installatie(installatie_id);

        CREATE TABLE IF NOT EXISTS installatie_kwartieren (
            installatie_id TEXT    NOT NULL,
            period_start   INTEGER NOT NULL,
            bibliotheek    TEXT    NOT NULL,
            combinator     TEXT    NOT NULL,
            eta_versie     TEXT    NOT NULL,
            geldig         INTEGER NOT NULL,
            reden          TEXT,
            json           TEXT    NOT NULL,
            toestand       TEXT    NOT NULL,
            aangemaakt     INTEGER NOT NULL,
            PRIMARY KEY (installatie_id, period_start)
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS stempels (
            volgnummer   INTEGER PRIMARY KEY,
            kwartier     INTEGER NOT NULL,
            gebouwd_op   INTEGER NOT NULL,
            wortel       BLOB    NOT NULL UNIQUE,
            vorige       INTEGER UNIQUE,
            aantal       INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS stempel_bladen (
            volgnummer     INTEGER NOT NULL,
            deel           TEXT    NOT NULL,
            idx            INTEGER NOT NULL,
            soort          TEXT    NOT NULL,
            blad           BLOB    NOT NULL,
            device_id      TEXT,
            epoch          INTEGER,
            seq            INTEGER,
            installatie_id TEXT,
            versiesoort    TEXT,
            versie         INTEGER,
            PRIMARY KEY (volgnummer, deel, idx)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS stempels_gebouwd ON stempels(gebouwd_op);
        CREATE INDEX IF NOT EXISTS stempel_bladen_keten ON stempel_bladen(device_id, epoch, seq) WHERE soort = 'keten';
        CREATE INDEX IF NOT EXISTS stempel_bladen_versie ON stempel_bladen(installatie_id, versiesoort, versie) WHERE soort = 'versie';

        CREATE TABLE IF NOT EXISTS stempel_pogingen (
            id INTEGER PRIMARY KEY, volgnummer INTEGER NOT NULL, dienst TEXT NOT NULL, url TEXT NOT NULL,
            tijd INTEGER NOT NULL, http INTEGER, uitkomst TEXT NOT NULL, detail TEXT
        );
        CREATE INDEX IF NOT EXISTS stempel_pogingen_stempel ON stempel_pogingen(volgnummer, dienst);

        CREATE TABLE IF NOT EXISTS stempel_tokens (
            id           INTEGER PRIMARY KEY,
            volgnummer   INTEGER NOT NULL,
            dienst       TEXT    NOT NULL,
            rol          TEXT    NOT NULL,
            url          TEXT    NOT NULL,
            token        BLOB    NOT NULL,
            tokenhash    BLOB    NOT NULL UNIQUE,
            gen_time     INTEGER NOT NULL,
            accuracy_us  INTEGER,
            policy       TEXT    NOT NULL,
            serienummer  BLOB    NOT NULL,
            signer       BLOB    NOT NULL,
            ontvangen    INTEGER NOT NULL,
            status       TEXT    NOT NULL CHECK (status IN ('geldig','afwijkend')),
            verzonden    INTEGER,
            UNIQUE (volgnummer, dienst, serienummer)
        );

        CREATE TABLE IF NOT EXISTS certificaten (
            hash BLOB PRIMARY KEY, der BLOB NOT NULL, onderwerp TEXT NOT NULL, uitgever TEXT NOT NULL,
            geldig_van INTEGER NOT NULL, geldig_tot INTEGER NOT NULL, eerst_gezien INTEGER NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS token_certificaten (
            token INTEGER NOT NULL, certificaat BLOB NOT NULL, PRIMARY KEY (token, certificaat)
        ) WITHOUT ROWID;

        CREATE TABLE IF NOT EXISTS intrekking (
            id INTEGER PRIMARY KEY, certificaat BLOB NOT NULL, soort TEXT NOT NULL CHECK (soort IN ('crl','ocsp')),
            url TEXT NOT NULL, bytes BLOB NOT NULL, this_update INTEGER, next_update INTEGER, opgehaald INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS intrekking_cert ON intrekking(certificaat, opgehaald);

        CREATE TRIGGER IF NOT EXISTS stempel_bladen_dicht BEFORE INSERT ON stempel_bladen
        WHEN EXISTS (SELECT 1 FROM stempels WHERE volgnummer = NEW.volgnummer)
        BEGIN SELECT RAISE(ABORT, 'stempel_bladen: de stempel is al opgeslagen, zijn bladen liggen vast'); END;

        CREATE TRIGGER IF NOT EXISTS meta_store_id_vast BEFORE UPDATE ON meta WHEN OLD.key = 'store_id'
        BEGIN SELECT RAISE(ABORT, 'meta: store_id verandert niet (alleen verwijderen bij herstel)'); END;

        {AppendOnly("records")}
        {AppendOnly("arrivals")}
        {AppendOnly("rejected")}
        {AppendOnly("blocks")}
        {AppendOnly("block_refs")}
        {AppendOnly("block_lost")}
        {AppendOnly("beschrijvingen")}
        {AppendOnly("onbekend")}
        {AppendOnly("installaties")}
        {AppendOnly("installatie_versies")}
        {AppendOnly("registratie")}
        {AppendOnly("apparaat_installatie")}
        {AppendOnly("installatie_kwartieren")}
        {AppendOnly("stempels")}
        {AppendOnly("stempel_bladen")}
        {AppendOnly("stempel_pogingen")}
        {AppendOnly("stempel_tokens")}
        {AppendOnly("certificaten")}
        {AppendOnly("token_certificaten")}
        {AppendOnly("intrekking")}
        """;

    /// <summary>
    /// De tabel <c>records</c> vanaf schemaversie 2: ook <c>d</c> en <c>onbekend</c> als soort, plus versie, status
    /// (<c>ongeldig</c> of null), detail en de hash van de geldende beschrijving (v1-<c>q</c>).
    /// </summary>
    private const string RecordsV2 = """
        CREATE TABLE records_v2 (
            device_id    TEXT    NOT NULL,
            epoch        INTEGER NOT NULL,
            seq          INTEGER NOT NULL,
            kind         TEXT    NOT NULL CHECK (kind IN ('q','gap','d','onbekend')),
            period_start INTEGER,
            hash         BLOB    NOT NULL UNIQUE,
            prev_hash    BLOB    NOT NULL,
            gap_kind     TEXT,
            gap_epoch    INTEGER,
            gap_from     INTEGER,
            gap_to       INTEGER,
            bytes        BLOB    NOT NULL,
            received_at  INTEGER NOT NULL,
            versie       INTEGER NOT NULL DEFAULT 0,
            status       TEXT    CHECK (status IS NULL OR status = 'ongeldig'),
            detail       TEXT,
            d_hash       BLOB,
            PRIMARY KEY (device_id, epoch, seq)
        ) WITHOUT ROWID;
        """;

    public const int Version = 4;

    /// <summary>
    /// Maakt het schema aan en migreert een bestaande database naar <see cref="Version"/>.
    /// Idempotent en veilig als RecordStore en TokenStore het allebei aanroepen.
    /// </summary>
    /// <remarks>
    /// Review B9: een database met een hogere <c>user_version</c> komt van een nieuwere versie van het knooppunt; die wordt niet
    /// geopend (een oudere versie kent de nieuwe tabellen en regels niet en zou ze stil overslaan). Terug naar een oudere versie
    /// kan alleen met een reservekopie van vóór de upgrade.
    /// </remarks>
    public static void Migrate(SqliteConnection c)
    {
        using var tx = c.BeginTransaction(deferred: false);
        var version = Convert.ToInt32(Scalar(c, "PRAGMA user_version"));
        if (version > Version)
        {
            throw new InvalidOperationException(
                $"de database heeft schemaversie {version}, deze versie van het knooppunt kent tot en met {Version}; gebruik de nieuwere versie of een reservekopie");
        }

        Exec(c, Sql);
        if (version < 1)
        {
            // v1: rollen voor tokens, aankomstvolgorde, store-id.
            if (Convert.ToInt32(Scalar(c, "SELECT COUNT(*) FROM pragma_table_info('tokens') WHERE name = 'role'")) == 0)
            {
                Exec(c, "ALTER TABLE tokens ADD COLUMN role TEXT NOT NULL DEFAULT 'device'");
            }

            Exec(c, $"UPDATE tokens SET role = 'beheer' WHERE device_id = '{TokenStore.AdminDevice}'");
            Exec(c, """
                INSERT INTO arrivals(device_id, epoch, seq)
                SELECT r.device_id, r.epoch, r.seq FROM records r
                WHERE NOT EXISTS (SELECT 1 FROM arrivals a WHERE a.device_id = r.device_id AND a.epoch = r.epoch AND a.seq = r.seq)
                ORDER BY r.received_at, r.device_id, r.epoch, r.seq
                """);
            Exec(c, "PRAGMA user_version = 1");
        }

        if (version < 2)
        {
            // v2: v1-records naast v0. SQLite kan een CHECK niet wijzigen, dus records wordt opnieuw opgebouwd
            // (zelfde rijen, zelfde bytes; de triggers en indexen worden hieronder opnieuw aangemaakt). DROP TABLE
            // start geen DELETE-triggers.
            if (Convert.ToInt32(Scalar(c, "SELECT COUNT(*) FROM pragma_table_info('records') WHERE name = 'versie'")) == 0)
            {
                Exec(c, RecordsV2);
                Exec(c, """
                    INSERT INTO records_v2(device_id, epoch, seq, kind, period_start, hash, prev_hash, gap_kind, gap_epoch,
                                           gap_from, gap_to, bytes, received_at)
                    SELECT device_id, epoch, seq, kind, period_start, hash, prev_hash, gap_kind, gap_epoch,
                           gap_from, gap_to, bytes, received_at FROM records
                    """);
                Exec(c, "DROP TABLE records");
                Exec(c, "ALTER TABLE records_v2 RENAME TO records");
                Exec(c, Sql);
            }

            Exec(c, "PRAGMA user_version = 2");
        }

        if (version < 3)
        {
            // v3: installaties, beschrijvings- en registratieversies, koppelingen en definitieve kwartieren. Alleen nieuwe
            // tabellen (hierboven met CREATE TABLE IF NOT EXISTS aangemaakt); bestaande rijen blijven onaangeroerd.
            Exec(c, "PRAGMA user_version = 3");
        }

        if (version < 4)
        {
            // v4: tijdstempels (ontwerp tijdstempels §8.1) en een trigger die UPDATE van store_id weigert. Alleen nieuwe
            // tabellen en triggers (hierboven aangemaakt); bestaande rijen blijven onaangeroerd.
            Exec(c, "PRAGMA user_version = 4");
        }

        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "INSERT OR IGNORE INTO meta(key, value) VALUES ('store_id', $v)";
            cmd.Parameters.AddWithValue("$v", Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}

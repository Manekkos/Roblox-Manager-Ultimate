namespace RobloxManager.Data;

public sealed record Migration(int Version, string Description, string Sql);

/// <summary>Ordered, append-only schema migrations. Never edit a released migration: add a new one.</summary>
public static class Migrations
{
    public static readonly IReadOnlyList<Migration> All = new[]
    {
        new Migration(1, "Esquema inicial", """
            CREATE TABLE Accounts (
                Id              INTEGER PRIMARY KEY AUTOINCREMENT,
                RobloxUserId    INTEGER NULL UNIQUE,
                Username        TEXT    NOT NULL,
                DisplayName     TEXT    NULL,
                Alias           TEXT    NULL,
                NotesProtected  BLOB    NULL,          -- DPAPI (CurrentUser). No passwords / cookies, ever.
                AvatarUrl       TEXT    NULL,
                AvatarCachePath TEXT    NULL,
                CreatedAtUtc    INTEGER NOT NULL,
                UpdatedAtUtc    INTEGER NOT NULL,
                LastVerifiedUtc INTEGER NULL
            );

            CREATE TABLE Profiles (
                Id                    INTEGER PRIMARY KEY AUTOINCREMENT,
                Name                  TEXT    NOT NULL UNIQUE COLLATE NOCASE,
                Description           TEXT    NULL,
                IsBuiltIn             INTEGER NOT NULL DEFAULT 0,
                MemoryLimitMb         INTEGER NULL,
                MemoryMode            INTEGER NOT NULL DEFAULT 0,
                JobMemoryLimitMb      INTEGER NULL,
                WorkingSetMaxMb       INTEGER NULL,
                CpuLimitPercent       REAL    NULL,
                AffinityMask          TEXT    NULL,     -- decimal UInt64
                IncludeChildProcesses INTEGER NOT NULL DEFAULT 0,
                MonitorGpu            INTEGER NOT NULL DEFAULT 1,
                MonitorFps            INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc          INTEGER NOT NULL,
                UpdatedAtUtc          INTEGER NOT NULL
            );

            CREATE TABLE Instances (
                Id                   INTEGER PRIMARY KEY AUTOINCREMENT,
                Pid                  INTEGER NOT NULL,
                CreationTimeFileTime INTEGER NOT NULL,
                ExecutablePath       TEXT    NOT NULL,
                AccountId            INTEGER NULL REFERENCES Accounts(Id) ON DELETE SET NULL,
                ProfileId            INTEGER NULL REFERENCES Profiles(Id) ON DELETE SET NULL,
                Label                TEXT    NULL,
                FirstSeenUtc         INTEGER NOT NULL,
                LastSeenUtc          INTEGER NOT NULL,
                ExitedUtc            INTEGER NULL,
                UNIQUE (Pid, CreationTimeFileTime, ExecutablePath)
            );

            CREATE TABLE ResourceLimits (
                Id                      INTEGER PRIMARY KEY AUTOINCREMENT,
                InstanceId              INTEGER NOT NULL REFERENCES Instances(Id) ON DELETE CASCADE,
                ProfileId               INTEGER NULL REFERENCES Profiles(Id) ON DELETE SET NULL,
                ProcessMemoryLimitBytes INTEGER NULL,
                MemoryMode              INTEGER NOT NULL DEFAULT 0,
                JobMemoryLimitBytes     INTEGER NULL,
                WorkingSetMaxBytes      INTEGER NULL,
                CpuRatePercent          REAL    NULL,
                AffinityMask            TEXT    NULL,
                Status                  INTEGER NOT NULL,
                Details                 TEXT    NULL,
                CreatedAtUtc            INTEGER NOT NULL
            );

            CREATE TABLE Settings (
                Key   TEXT PRIMARY KEY,
                Value TEXT NULL
            );

            CREATE TABLE PerformanceHistory (
                Id              INTEGER PRIMARY KEY AUTOINCREMENT,
                TimestampUtc    INTEGER NOT NULL,
                InstanceId      INTEGER NULL REFERENCES Instances(Id) ON DELETE SET NULL,
                Pid             INTEGER NOT NULL,
                WorkingSetMb    REAL    NOT NULL,
                PrivateMb       REAL    NOT NULL,
                CpuPercent      REAL    NOT NULL,
                GpuPercent      REAL    NULL,
                DedicatedVramMb REAL    NULL,
                SharedVramMb    REAL    NULL,
                Fps             REAL    NULL
            );
            """),

        new Migration(2, "Índices y perfiles predefinidos", """
            CREATE INDEX IX_Instances_AccountId ON Instances(AccountId);
            CREATE INDEX IX_ResourceLimits_InstanceId ON ResourceLimits(InstanceId, CreatedAtUtc);
            CREATE INDEX IX_PerformanceHistory_Timestamp ON PerformanceHistory(TimestampUtc);
            CREATE INDEX IX_PerformanceHistory_Instance ON PerformanceHistory(InstanceId, TimestampUtc);

            INSERT INTO Profiles (Name, Description, IsBuiltIn, MemoryLimitMb, MemoryMode, CpuLimitPercent, MonitorGpu, MonitorFps, CreatedAtUtc, UpdatedAtUtc)
            VALUES
              ('Low Resources', 'Límite estricto de 2 GB de memoria comprometida y 15 % de la CPU total. Ideal para cuentas en segundo plano.', 1, 2048, 0, 15, 1, 0, strftime('%s','now') * 10000000 + 621355968000000000, strftime('%s','now') * 10000000 + 621355968000000000),
              ('Balanced', 'Límite estricto de 3 GB y 35 % de la CPU total.', 1, 3072, 0, 35, 1, 1, strftime('%s','now') * 10000000 + 621355968000000000, strftime('%s','now') * 10000000 + 621355968000000000),
              ('Performance', 'Sin límites: solo monitorización completa.', 1, NULL, 0, NULL, 1, 1, strftime('%s','now') * 10000000 + 621355968000000000, strftime('%s','now') * 10000000 + 621355968000000000),
              ('Custom', 'Perfil libre para tus propios valores.', 1, NULL, 1, NULL, 1, 1, strftime('%s','now') * 10000000 + 621355968000000000, strftime('%s','now') * 10000000 + 621355968000000000);
            """),

        new Migration(3, "Sesiones guardadas (cifradas con DPAPI), perfil y Place ID por cuenta", """
            ALTER TABLE Accounts ADD COLUMN SessionProtected BLOB NULL;          -- DPAPI CurrentUser, never plaintext
            ALTER TABLE Accounts ADD COLUMN SessionState INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE Accounts ADD COLUMN SessionUpdatedUtc INTEGER NULL;
            ALTER TABLE Accounts ADD COLUMN ProfileId INTEGER NULL REFERENCES Profiles(Id) ON DELETE SET NULL;
            ALTER TABLE Accounts ADD COLUMN DefaultPlaceId INTEGER NULL;
            ALTER TABLE Accounts ADD COLUMN LastLaunchUtc INTEGER NULL;
            """),

        // v1.2: RAM limits move to the Working Set cap (what Task Manager shows; Roblox keeps running).
        // The old built-ins used a strict COMMIT limit that can make Roblox (≈4 GB committed) fail; fix them unless edited.
        new Migration(4, "Modo ligero, tope de RAM en uso y perfiles predefinidos seguros", """
            ALTER TABLE Profiles ADD COLUMN BackgroundLightMode INTEGER NOT NULL DEFAULT 0;

            UPDATE Profiles SET MemoryLimitMb = NULL, MemoryMode = 1, WorkingSetMaxMb = 1024, CpuLimitPercent = 15, BackgroundLightMode = 1,
                Description = 'Máximo 1 GB de RAM en uso y 15 % de CPU; en segundo plano, prioridad baja y modo eficiencia. Para cuentas que no estás mirando.'
            WHERE Name = 'Low Resources' AND IsBuiltIn = 1 AND UpdatedAtUtc = CreatedAtUtc;

            UPDATE Profiles SET MemoryLimitMb = NULL, MemoryMode = 1, WorkingSetMaxMb = 2048, CpuLimitPercent = 35,
                Description = 'Máximo 2 GB de RAM en uso y 35 % de CPU. Para jugar con varias cuentas a la vez.'
            WHERE Name = 'Balanced' AND IsBuiltIn = 1 AND UpdatedAtUtc = CreatedAtUtc;

            INSERT OR IGNORE INTO Profiles (Name, Description, IsBuiltIn, MemoryLimitMb, MemoryMode, WorkingSetMaxMb, CpuLimitPercent,
                BackgroundLightMode, MonitorGpu, MonitorFps, CreatedAtUtc, UpdatedAtUtc)
            VALUES ('Mínimo (AFK)', 'Lo mínimo para cuentas AFK: 750 MB de RAM en uso, 10 % de CPU y modo ligero. Usa «Calcular configuración mínima» para ajustarlo a tu PC.',
                1, NULL, 1, 750, 10, 1, 1, 0,
                strftime('%s','now') * 10000000 + 621355968000000000, strftime('%s','now') * 10000000 + 621355968000000000);
            """),

        // Profiles saved with a strict COMMIT limit far below what Roblox reserves (≈3–5 GB) make its allocations fail.
        // The user's intent with such values (e.g. 750 MB) is the RAM-in-use cap, so the value is moved there.
        new Migration(5, "Mover límites estrictos de memoria comprometida demasiado bajos al tope de RAM en uso", """
            UPDATE Profiles SET WorkingSetMaxMb = MemoryLimitMb, MemoryLimitMb = NULL, MemoryMode = 1
            WHERE MemoryMode = 0 AND MemoryLimitMb IS NOT NULL AND MemoryLimitMb < 2560 AND WorkingSetMaxMb IS NULL;

            UPDATE Profiles SET Description = 'Tope de RAM en uso y 15 % de CPU. Para cuentas en segundo plano.'
            WHERE Name = 'Low Resources' AND IsBuiltIn = 1 AND Description LIKE 'Límite estricto de 2 GB%';
            """),

        new Migration(6, "Auto-reconectar por cuenta", """
            ALTER TABLE Accounts ADD COLUMN AutoReconnect INTEGER NOT NULL DEFAULT 0;
            """),

        // Playtime per account and local day. Backfilled from the performance history the app already
        // recorded (one sample every HistoryIntervalSeconds per instance while the app was open).
        new Migration(7, "Tiempo jugado por cuenta", """
            CREATE TABLE Playtime (
                AccountId INTEGER NOT NULL REFERENCES Accounts(Id) ON DELETE CASCADE,
                Day       TEXT    NOT NULL,              -- local date yyyy-MM-dd
                Seconds   INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (AccountId, Day)
            );

            INSERT INTO Playtime (AccountId, Day, Seconds)
            SELECT i.AccountId,
                   date((ph.TimestampUtc - 621355968000000000) / 10000000, 'unixepoch', 'localtime') AS Day,
                   COUNT(*) * COALESCE((SELECT CAST(Value AS INTEGER) FROM Settings WHERE Key = 'HistoryIntervalSeconds'), 10)
            FROM PerformanceHistory ph
            JOIN Instances i ON i.Id = ph.InstanceId
            JOIN Accounts a ON a.Id = i.AccountId
            GROUP BY i.AccountId, Day;
            """),

        // Playtime is permanent: hours only ever accumulate. The table is rebuilt without the ON DELETE CASCADE link to
        // Accounts (deleting an account used to delete its hours), the account's name is archived when it is removed,
        // and triggers reject any DELETE or any UPDATE that would lower a value.
        new Migration(8, "Horas jugadas permanentes", """
            CREATE TABLE Playtime_v8 (
                AccountId INTEGER NOT NULL,
                Day       TEXT    NOT NULL,
                Seconds   INTEGER NOT NULL DEFAULT 0 CHECK (Seconds >= 0),
                PRIMARY KEY (AccountId, Day)
            );
            INSERT INTO Playtime_v8 (AccountId, Day, Seconds) SELECT AccountId, Day, Seconds FROM Playtime;
            DROP TABLE Playtime;
            ALTER TABLE Playtime_v8 RENAME TO Playtime;

            CREATE TABLE RemovedAccounts (
                AccountId    INTEGER PRIMARY KEY,
                RobloxUserId INTEGER NULL,
                Username     TEXT    NOT NULL,
                DisplayName  TEXT    NULL,
                Alias        TEXT    NULL,
                AvatarPath   TEXT    NULL,
                RemovedUtc   INTEGER NOT NULL
            );

            CREATE TRIGGER Playtime_NoDelete BEFORE DELETE ON Playtime
            BEGIN
                SELECT RAISE(ABORT, 'Las horas jugadas son permanentes y no se pueden borrar');
            END;

            CREATE TRIGGER Playtime_NoDecrease BEFORE UPDATE ON Playtime
            WHEN NEW.Seconds < OLD.Seconds OR NEW.AccountId <> OLD.AccountId OR NEW.Day <> OLD.Day
            BEGIN
                SELECT RAISE(ABORT, 'Las horas jugadas solo pueden aumentar');
            END;

            CREATE TRIGGER Accounts_KeepPlaytimeName BEFORE DELETE ON Accounts
            WHEN EXISTS (SELECT 1 FROM Playtime WHERE AccountId = OLD.Id)
            BEGIN
                INSERT OR REPLACE INTO RemovedAccounts (AccountId, RobloxUserId, Username, DisplayName, Alias, AvatarPath, RemovedUtc)
                VALUES (OLD.Id, OLD.RobloxUserId, OLD.Username, OLD.DisplayName, OLD.Alias, OLD.AvatarCachePath,
                        CAST((julianday('now') - 1721425.5) * 864000000000 AS INTEGER));
            END;
            """),

        // Accounts get a manual order. 0 = no position yet: AccountRepository.EnsureOrder numbers those by name (natural
        // order, "Alt 2" before "Alt 10") when the app starts. Auto-reconnect was removed in 1.5.0: its column stays
        // (SQLite) but is cleared and no longer read.
        new Migration(9, "Orden manual de las cuentas", """
            ALTER TABLE Accounts ADD COLUMN SortOrder INTEGER NOT NULL DEFAULT 0;
            UPDATE Accounts SET AutoReconnect = 0;
            """),
    };
}

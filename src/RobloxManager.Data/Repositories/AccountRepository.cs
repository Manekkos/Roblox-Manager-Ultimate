using Microsoft.Data.Sqlite;
using RobloxManager.Core.Models;
using RobloxManager.Core.Security;

namespace RobloxManager.Data.Repositories;

/// <summary>
/// Accounts. The saved Roblox session is stored only DPAPI-encrypted and is decrypted exclusively through
/// <see cref="GetSession"/> at launch time; normal loads never decrypt it.
/// </summary>
public sealed class AccountRepository(AppDatabase db, ProtectedDataService protector)
{
    private const string Columns = """
        Id, RobloxUserId, Username, DisplayName, Alias, NotesProtected, AvatarUrl, AvatarCachePath, CreatedAtUtc, UpdatedAtUtc,
        LastVerifiedUtc, (SessionProtected IS NOT NULL) AS HasSession, SessionState, SessionUpdatedUtc, ProfileId, DefaultPlaceId, LastLaunchUtc, AutoReconnect
        """;

    public List<Account> GetAll()
    {
        using var c = db.Open();
        return c.Query($"SELECT {Columns} FROM Accounts ORDER BY COALESCE(Alias, DisplayName, Username) COLLATE NOCASE", Map);
    }

    public Account? GetById(long id)
    {
        using var c = db.Open();
        return c.Query($"SELECT {Columns} FROM Accounts WHERE Id = $id", Map, ("$id", id)).FirstOrDefault();
    }

    public Account? GetByRobloxUserId(long robloxUserId)
    {
        using var c = db.Open();
        return c.Query($"SELECT {Columns} FROM Accounts WHERE RobloxUserId = $u", Map, ("$u", robloxUserId)).FirstOrDefault();
    }

    public bool ExistsRobloxUser(long robloxUserId, long? exceptId = null)
    {
        using var c = db.Open();
        return Convert.ToInt64(c.Scalar("SELECT COUNT(*) FROM Accounts WHERE RobloxUserId = $u AND Id <> $id", null,
            ("$u", robloxUserId), ("$id", exceptId ?? -1))) > 0;
    }

    public Account Insert(Account account)
    {
        var now = DateTime.UtcNow;
        account.CreatedAtUtc = account.UpdatedAtUtc = now;
        using var c = db.Open();
        account.Id = Convert.ToInt64(c.Scalar("""
            INSERT INTO Accounts (RobloxUserId, Username, DisplayName, Alias, NotesProtected, AvatarUrl, AvatarCachePath, CreatedAtUtc, UpdatedAtUtc,
                LastVerifiedUtc, ProfileId, DefaultPlaceId, LastLaunchUtc, AutoReconnect)
            VALUES ($uid, $user, $display, $alias, $notes, $avatar, $cache, $created, $updated, $verified, $profile, $place, $launch, $reconnect);
            SELECT last_insert_rowid();
            """, null, Params(account)));
        return account;
    }

    public void Update(Account account)
    {
        account.UpdatedAtUtc = DateTime.UtcNow;
        using var c = db.Open();
        c.Execute("""
            UPDATE Accounts SET RobloxUserId=$uid, Username=$user, DisplayName=$display, Alias=$alias, NotesProtected=$notes,
                AvatarUrl=$avatar, AvatarCachePath=$cache, UpdatedAtUtc=$updated, LastVerifiedUtc=$verified,
                ProfileId=$profile, DefaultPlaceId=$place, LastLaunchUtc=$launch, AutoReconnect=$reconnect
            WHERE Id = $id
            """, null, Params(account).Append(("$id", (object?)account.Id)).ToArray());
    }

    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM Accounts WHERE Id = $id", null, ("$id", id));
    }

    // ---------------- Session (sensitive) ----------------

    /// <summary>Decrypts the saved session for a launch. Returns null if none is saved or it cannot be decrypted.</summary>
    public string? GetSession(long accountId)
    {
        using var c = db.Open();
        var blob = c.Scalar("SELECT SessionProtected FROM Accounts WHERE Id = $id", null, ("$id", accountId)) as byte[];
        return protector.UnprotectSession(blob);
    }

    public void SetSession(long accountId, string session, SessionState state = SessionState.Valid)
    {
        using var c = db.Open();
        c.Execute("UPDATE Accounts SET SessionProtected=$s, SessionState=$st, SessionUpdatedUtc=$t WHERE Id=$id", null,
            ("$s", protector.ProtectSession(session)), ("$st", (int)state), ("$t", SqliteExtensions.Ticks(DateTime.UtcNow)), ("$id", accountId));
    }

    public void SetSessionState(long accountId, SessionState state)
    {
        using var c = db.Open();
        c.Execute("UPDATE Accounts SET SessionState=$st WHERE Id=$id", null, ("$st", (int)state), ("$id", accountId));
    }

    /// <summary>Removes the saved session from disk (the account entry stays).</summary>
    public void ClearSession(long accountId)
    {
        using var c = db.Open();
        c.Execute("UPDATE Accounts SET SessionProtected=NULL, SessionState=0, SessionUpdatedUtc=NULL WHERE Id=$id", null, ("$id", accountId));
    }

    public void MarkLaunched(long accountId)
    {
        using var c = db.Open();
        c.Execute("UPDATE Accounts SET LastLaunchUtc=$t WHERE Id=$id", null, ("$t", SqliteExtensions.Ticks(DateTime.UtcNow)), ("$id", accountId));
    }

    private (string, object?)[] Params(Account a) => new (string, object?)[]
    {
        ("$uid", a.RobloxUserId),
        ("$user", a.Username),
        ("$display", a.DisplayName),
        ("$alias", a.Alias),
        ("$notes", protector.Protect(a.Notes)),
        ("$avatar", a.AvatarUrl),
        ("$cache", a.AvatarCachePath),
        ("$created", SqliteExtensions.Ticks(a.CreatedAtUtc)),
        ("$updated", SqliteExtensions.Ticks(a.UpdatedAtUtc)),
        ("$verified", a.LastVerifiedUtc is { } v ? SqliteExtensions.Ticks(v) : null),
        ("$profile", a.ProfileId),
        ("$place", a.DefaultPlaceId),
        ("$launch", a.LastLaunchUtc is { } l ? SqliteExtensions.Ticks(l) : null),
        ("$reconnect", a.AutoReconnect ? 1 : 0),
    };

    private Account Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt64("Id"),
        RobloxUserId = r.GetInt64OrNull("RobloxUserId"),
        Username = r.GetString("Username"),
        DisplayName = r.GetStringOrNull("DisplayName"),
        Alias = r.GetStringOrNull("Alias"),
        Notes = protector.Unprotect(r.GetBytesOrNull("NotesProtected")),
        AvatarUrl = r.GetStringOrNull("AvatarUrl"),
        AvatarCachePath = r.GetStringOrNull("AvatarCachePath"),
        CreatedAtUtc = r.GetDate("CreatedAtUtc"),
        UpdatedAtUtc = r.GetDate("UpdatedAtUtc"),
        LastVerifiedUtc = r.GetDateOrNull("LastVerifiedUtc"),
        HasSession = r.GetBool("HasSession"),
        SessionState = (SessionState)r.GetInt64("SessionState"),
        SessionUpdatedUtc = r.GetDateOrNull("SessionUpdatedUtc"),
        ProfileId = r.GetInt64OrNull("ProfileId"),
        DefaultPlaceId = r.GetInt64OrNull("DefaultPlaceId"),
        LastLaunchUtc = r.GetDateOrNull("LastLaunchUtc"),
        AutoReconnect = r.GetBool("AutoReconnect"),
    };
}

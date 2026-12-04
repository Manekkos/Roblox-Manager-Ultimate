using System.Text;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Core.Security;
using RobloxManager.Core.Sync;
using RobloxManager.Data;
using RobloxManager.Data.Repositories;

namespace RobloxManager.Tests;

public sealed class SyncAndLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rmu-sync-" + Guid.NewGuid().ToString("N"));

    public SyncAndLogTests() => Directory.CreateDirectory(_dir);

    // ---------------- portable profile crypto ----------------

    [Fact]
    public void Profile_RoundTrips_WithCorrectPassword_AndRejectsWrongOrTampered()
    {
        var config = new PortableConfig
        {
            UpdatedUtc = DateTime.UtcNow,
            Settings = new PortableSettings { LaunchDelaySeconds = 12, MultiInstanceEnabled = true },
            Profiles = { new PortableProfile { Name = "Farm", WorkingSetMaxMb = 600, BackgroundLightMode = true } },
        };
        byte[] salt = PortableProfileCrypto.NewSalt();
        byte[] key = PortableProfileCrypto.DeriveKey("correct horse", salt, 10_000);
        string sealedJson = PortableProfileCrypto.Seal("Manu", config, key, salt, 10_000);

        Assert.DoesNotContain("Farm", sealedJson); // contents are encrypted
        var envelope = PortableProfileCrypto.ReadEnvelope(sealedJson);
        Assert.Equal("Manu", envelope.Name);

        var opened = PortableProfileCrypto.OpenWithPassword(envelope, "correct horse", out _);
        Assert.Equal(600, opened.Profiles.Single().WorkingSetMaxMb);
        Assert.Equal(12, opened.Settings.LaunchDelaySeconds);

        Assert.Throws<WrongPasswordException>(() => PortableProfileCrypto.OpenWithPassword(envelope, "wrong password", out _));

        envelope.Name = "Otro"; // the name is authenticated: renaming the envelope breaks it
        Assert.Throws<WrongPasswordException>(() => PortableProfileCrypto.Open(envelope, key));

        var tampered = PortableProfileCrypto.ReadEnvelope(sealedJson);
        var data = Convert.FromBase64String(tampered.Data);
        data[0] ^= 0xFF;
        tampered.Data = Convert.ToBase64String(data);
        Assert.Throws<WrongPasswordException>(() => PortableProfileCrypto.Open(tampered, key));
    }

    [Fact]
    public void ReadEnvelope_RejectsForeignFiles() =>
        Assert.Throws<InvalidDataException>(() => PortableProfileCrypto.ReadEnvelope("{\"Format\":\"something-else\",\"Version\":1}"));

    // ---------------- roaming apply: new install gets settings/profiles, never accounts ----------------

    private (AppDatabase Db, ProfileRepository Profiles, SettingsRepository Settings, AccountRepository Accounts) NewDb(string name)
    {
        var db = new AppDatabase(Path.Combine(_dir, name + ".db"));
        db.MigrateOrRecover(out _);
        return (db, new ProfileRepository(db), new SettingsRepository(db), new AccountRepository(db, new ProtectedDataService()));
    }

    [Fact]
    public void Config_MovesSettingsAndProfiles_ToFreshInstall_ButNotAccounts()
    {
        var pcA = NewDb("pcA");
        pcA.Accounts.Insert(new Account { Username = "SecretMainAccount", RobloxUserId = 1 });
        var custom = pcA.Profiles.Insert(new ResourceProfile { Name = "Óptimo (calculado)", WorkingSetMaxMb = 550, CpuLimitPercent = 4, BackgroundLightMode = true });
        var settingsA = pcA.Settings.Load();
        settingsA.LaunchDelaySeconds = 15;
        settingsA.DefaultProfileId = custom.Id;
        settingsA.AutoApplyDefaultProfile = true;
        pcA.Settings.Save(settingsA);

        var config = PortableConfigApplier.Build(pcA.Profiles, settingsA, "1.3.0");
        string json = System.Text.Json.JsonSerializer.Serialize(config);
        Assert.DoesNotContain("SecretMainAccount", json);

        // reinstall / other PC: empty database
        var pcB = NewDb("pcB");
        var applied = PortableConfigApplier.Apply(config, pcB.Profiles, pcB.Settings, pcB.Settings.Load(), replace: false);
        var profileB = pcB.Profiles.GetAll().Single(p => p.Name == "Óptimo (calculado)");
        Assert.Equal(550, profileB.WorkingSetMaxMb);
        Assert.True(profileB.BackgroundLightMode);
        Assert.Equal(15, applied.LaunchDelaySeconds);
        Assert.Equal(profileB.Id, applied.DefaultProfileId); // mapped by name to the new local id
        Assert.Equal(15, pcB.Settings.Load().LaunchDelaySeconds); // persisted
        Assert.Empty(pcB.Accounts.GetAll()); // Roblox accounts never roam
    }

    [Fact]
    public void Config_Replace_KeepsProfileIds_AndRemovesDeletedCustomProfiles()
    {
        var pc = NewDb("pc");
        var keep = pc.Profiles.Insert(new ResourceProfile { Name = "Keep", WorkingSetMaxMb = 900 });
        pc.Profiles.Insert(new ResourceProfile { Name = "DeletedElsewhere" });
        var account = pc.Accounts.Insert(new Account { Username = "alt", ProfileId = keep.Id });

        var config = PortableConfigApplier.Build(pc.Profiles, pc.Settings.Load(), "1.3.0");
        config.Profiles.RemoveAll(p => p.Name == "DeletedElsewhere");
        config.Profiles.Single(p => p.Name == "Keep").WorkingSetMaxMb = 700;

        PortableConfigApplier.Apply(config, pc.Profiles, pc.Settings, pc.Settings.Load(), replace: true);
        var profiles = pc.Profiles.GetAll();
        Assert.DoesNotContain(profiles, p => p.Name == "DeletedElsewhere");
        Assert.Equal(700, profiles.Single(p => p.Name == "Keep").WorkingSetMaxMb);
        Assert.Equal(keep.Id, pc.Accounts.GetById(account.Id)!.ProfileId); // the account keeps its profile
        Assert.Equal(5, profiles.Count(p => p.IsBuiltIn)); // built-ins are never deleted
    }

    // ---------------- Roblox log tracking ----------------

    private static string Line(DateTime t, string text) => $"{t:yyyy-MM-ddTHH:mm:ss.fffZ},1.0,abcd,6 [FLog::Output] {text}";

    [Fact]
    public void Log_TeleportIsNotADisconnect_ButARealDisconnectIs()
    {
        var t0 = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        var state = new RobloxLogState("x");
        RobloxLogTracker.ParseLine(state, Line(t0, "! Joining game '5ee8b1e3-d8cb-4b29-9eac-f113d18f43a4' place 13764885284 at 1.2.3.4"));
        RobloxLogTracker.ParseLine(state, Line(t0.AddMinutes(15), "Disconnection Notification. Reason: 285"));
        RobloxLogTracker.ParseLine(state, Line(t0.AddMinutes(15).AddSeconds(1), "! Joining game 'aaaaaaaa-d8cb-4b29-9eac-f113d18f43a4' place 13764885284 at 1.2.3.5"));
        Assert.False(state.IsDisconnected(t0.AddMinutes(20), TimeSpan.FromSeconds(45))); // server teleport
        Assert.Equal("aaaaaaaa-d8cb-4b29-9eac-f113d18f43a4", state.LastJoin!.JobId);
        Assert.Equal(13764885284, state.LastJoin.PlaceId);

        var cut = t0.AddMinutes(30);
        RobloxLogTracker.ParseLine(state, Line(cut, "Client has been disconnected with reason: Disconnected from game, please reconnect"));
        Assert.False(state.IsDisconnected(cut.AddSeconds(10), TimeSpan.FromSeconds(45))); // grace period
        Assert.True(state.IsDisconnected(cut.AddSeconds(50), TimeSpan.FromSeconds(45)));

        RobloxLogTracker.ParseLine(state, Line(cut.AddSeconds(60), "DM notification received. Type 35"));
        Assert.NotNull(state.CloseRequestedUtc);
        Assert.False(state.IsDisconnected(cut.AddSeconds(90), TimeSpan.FromSeconds(45))); // user closed it: no reconnect
    }

    [Fact]
    public void Log_IsReadIncrementally_AndHalfWrittenLinesWait()
    {
        string path = Path.Combine(_dir, "0.1_20261204T000000Z_Player_ABCDE_last.log");
        var t0 = DateTime.UtcNow;
        File.WriteAllText(path, Line(t0, "! Joining game '11111111-d8cb-4b29-9eac-f113d18f43a4' place 42 at 1.1.1.1") + "\n" +
                                Line(t0, "WndProcessCheck noise") + "\n");
        var state = new RobloxLogState(path);
        RobloxLogTracker.Update(state);
        Assert.Equal(42, state.LastJoin!.PlaceId);

        using (var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            byte[] partial = Encoding.UTF8.GetBytes(Line(t0.AddSeconds(5), "! Joining game '22222222-d8cb-4b29-9eac-f113d18f43a4' place 43"));
            writer.Write(partial);
        }

        RobloxLogTracker.Update(state);
        Assert.Equal(42, state.LastJoin.PlaceId); // incomplete line not consumed yet

        File.AppendAllText(path, " at 2.2.2.2\n");
        RobloxLogTracker.Update(state);
        Assert.Equal(43, state.LastJoin!.PlaceId);
    }

    [Fact]
    public void Log_IsFoundByProcessStartTime()
    {
        string logs = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(logs);
        string mine = Path.Combine(logs, "0.1_X_Player_AAAAA_last.log");
        string other = Path.Combine(logs, "0.1_Y_Player_BBBBB_last.log");
        string crash = Path.Combine(logs, "0.1_X_Player_CCCCC_CrashHandler_last.log");
        foreach (var f in new[] { mine, other, crash })
        {
            File.WriteAllText(f, "x");
        }

        var start = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(mine, start.AddSeconds(2));
        File.SetCreationTimeUtc(crash, start.AddSeconds(2));
        File.SetCreationTimeUtc(other, start.AddMinutes(10));

        Assert.Equal(mine, RobloxLogTracker.FindLogForProcess(start, logs));
        Assert.Null(RobloxLogTracker.FindLogForProcess(start.AddHours(5), logs));
    }

    public void Dispose()
    {
        AppDatabase.ClearPools();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }
}

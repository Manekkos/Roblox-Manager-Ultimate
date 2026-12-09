using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Core.Security;
using RobloxManager.Data;
using RobloxManager.Data.Repositories;

namespace RobloxManager.Tests;

/// <summary>Account order (Accounts page arrows) and the "Organizar ventanas" grid.</summary>
public sealed class WindowsAndOrderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rmu-order-" + Guid.NewGuid().ToString("N"));

    public WindowsAndOrderTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void Layout_TwelveWindowsOnFullHd_IsFourByThree_AndCoversTheArea()
    {
        var area = new ScreenRect(0, 0, 1920, 1032);
        var cells = RobloxWindowTools.Layout(12, area);

        Assert.Equal(12, cells.Count);
        Assert.Equal(4, cells.Select(c => c.X).Distinct().Count());
        Assert.Equal(3, cells.Select(c => c.Y).Distinct().Count());
        Assert.Equal((long)area.Width * area.Height, cells.Sum(c => (long)c.Width * c.Height)); // no gaps, no overlaps
        Assert.All(cells, c => Assert.True(c.X >= 0 && c.Y >= 0 && c.X + c.Width <= 1920 && c.Y + c.Height <= 1032));

        // Row by row, left to right: the 1st account top-left, the 5th starts the second row.
        Assert.Equal((0, 0), (cells[0].X, cells[0].Y));
        Assert.Equal((0, cells[0].Height), (cells[4].X, cells[4].Y));
        Assert.True(cells[1].X > cells[0].X);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(2, 2, 1)]
    [InlineData(3, 2, 2)]
    [InlineData(4, 2, 2)]
    [InlineData(6, 3, 2)]
    [InlineData(9, 3, 3)]
    public void Layout_PicksTheGridWithTheBiggestPicture(int count, int columns, int rows)
    {
        var area = new ScreenRect(100, 50, 2560, 1400); // a second monitor does not start at 0,0
        var cells = RobloxWindowTools.Layout(count, area);

        Assert.Equal(count, cells.Count);
        Assert.Equal(columns, cells.Select(c => c.X).Distinct().Count());
        Assert.Equal(rows, cells.Select(c => c.Y).Distinct().Count());
        Assert.All(cells, c => Assert.True(c.X >= 100 && c.Y >= 50 && c.X + c.Width <= 2660 && c.Y + c.Height <= 1450));
    }

    [Fact]
    public void Layout_NothingToArrange_IsEmpty()
    {
        Assert.Empty(RobloxWindowTools.Layout(0, new ScreenRect(0, 0, 1920, 1080)));
        Assert.Empty(RobloxWindowTools.Layout(3, new ScreenRect(0, 0, 0, 0)));
    }

    [Fact]
    public void NaturalOrder_ReadsNumbersByValue()
    {
        var names = new[] { "Alt Farm 10", "alt farm 2", "Main", "Alt Farm 1", "Alt Farm 02b", "Alt", "Alt Farm 11" };
        Assert.Equal(new[] { "Alt", "Alt Farm 1", "alt farm 2", "Alt Farm 02b", "Alt Farm 10", "Alt Farm 11", "Main" },
            names.OrderBy(n => n, NaturalComparer.Instance));
    }

    [Fact]
    public void WindowTitle_NamesTheAccount() => Assert.Equal("Roblox · Main", RobloxWindowTools.TitleFor("Main"));

    [Fact]
    public void NewAccounts_GoLast_AndSetOrder_IsKept()
    {
        var db = new AppDatabase(Path.Combine(_dir, "a.db"));
        db.MigrateOrRecover(out _);
        var repo = new AccountRepository(db, new ProtectedDataService());
        var zed = repo.Insert(new Account { Username = "zed" });
        var amy = repo.Insert(new Account { Username = "amy" });
        var bob = repo.Insert(new Account { Username = "bob" });

        // Order of addition, not alphabetical.
        Assert.Equal(new[] { "zed", "amy", "bob" }, repo.GetAll().Select(a => a.Username));

        repo.SetOrder(new[] { bob.Id, zed.Id, amy.Id });
        Assert.Equal(new[] { "bob", "zed", "amy" }, repo.GetAll().Select(a => a.Username));

        // Editing an account (alias, notes…) does not move it.
        var z = repo.GetById(zed.Id)!;
        z.Alias = "Aaa first alphabetically";
        repo.Update(z);
        Assert.Equal(new[] { "bob", "zed", "amy" }, repo.GetAll().Select(a => a.Username));

        var cat = repo.Insert(new Account { Username = "cat" });
        Assert.Equal(cat.Id, repo.GetAll().Last().Id);
    }

    [Fact]
    public void Migration9_NumbersExistingAccountsByName_AndClearsAutoReconnect()
    {
        var db = new AppDatabase(Path.Combine(_dir, "m9.db"));
        using (var c = db.Open())
        {
            foreach (var m in Migrations.All.Where(m => m.Version <= 8))
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = m.Sql + $"; PRAGMA user_version = {m.Version};";
                cmd.ExecuteNonQuery();
            }

            using var insert = c.CreateCommand();
            insert.CommandText = """
                INSERT INTO Accounts (Username, Alias, CreatedAtUtc, UpdatedAtUtc, AutoReconnect) VALUES
                    ('u10', 'Alt Farm 10', 0, 0, 1), ('u2', 'Alt Farm 2', 0, 0, 1), ('main', NULL, 0, 0, 0), ('u1', 'Alt Farm 1', 0, 0, 0);
                """;
            insert.ExecuteNonQuery();
        }

        db.Migrate();
        var repo = new AccountRepository(db, new ProtectedDataService());
        repo.EnsureOrder(); // what the app does when it starts
        Assert.Equal(new[] { "u1", "u2", "u10", "main" }, repo.GetAll().Select(a => a.Username)); // Alt Farm 1, 2, 10, main
        Assert.Equal(new[] { 1, 2, 3, 4 }, repo.GetAll().Select(a => a.SortOrder));

        // A manual order is never touched again by EnsureOrder; SortByName restores the name order.
        var ids = repo.GetAll().Select(a => a.Id).Reverse().ToList();
        repo.SetOrder(ids);
        repo.EnsureOrder();
        Assert.Equal(ids, repo.GetAll().Select(a => a.Id));
        repo.SortByName();
        Assert.Equal(new[] { "u1", "u2", "u10", "main" }, repo.GetAll().Select(a => a.Username));

        using var check = db.Open();
        Assert.Equal(0L, Convert.ToInt64(check.Scalar("SELECT SUM(AutoReconnect) FROM Accounts")));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

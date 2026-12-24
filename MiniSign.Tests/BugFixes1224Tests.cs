using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniSign.Controllers;
using MiniSign.Data;
using MiniSign.Models;
using Xunit;

// Test dùng chung đổi ASPNETCORE_ENVIRONMENT của cả tiến trình nên không chạy song song.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MiniSign.Tests;

public class BugFixes1224Tests
{
    private static AppDbContext Open(SqliteConnection conn, Guid org) => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options, new TenantContext { OrgId = org });

    [Theory]
    [InlineData("demo-sign", true)]
    [InlineData("demo-sign", false)]
    [InlineData("demo-sign-south", true)]
    [InlineData("demo-sign-south", false)]
    public async Task Khoa_mau_bi_tu_choi_o_ca_header_lan_cookie(string sample, bool byHeader)
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        await using var db = Open(conn, TenantContext.DefaultOrgId);
        await Seeder.SeedAsync(db);
        Assert.DoesNotContain(await db.Orgs.ToListAsync(), o => TenantContext.IsSampleKey(o.ApiKey));

        async Task<Org?> Find(string key, bool isDevelopment)
        {
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            if (byHeader) http.Request.Headers["X-Api-Key"] = key;
            else http.Request.Headers.Cookie = $"{TenantContext.CookieName}={key}";
            return await TenantContext.FindOrgByKeyAsync(http.Request, db, isDevelopment);
        }

        var org = await db.Orgs.FirstAsync(o => o.Id == TenantContext.DefaultOrgId);
        Assert.Equal(org.Id, (await Find(org.ApiKey, false))?.Id);
        org.ApiKey = sample; // DB cũ còn khóa mẫu
        await db.SaveChangesAsync();
        Assert.Null(await Find(sample, false));
        Assert.NotNull(await Find(sample, true));

        await Seeder.SeedAsync(db); // khởi động lại thì khóa mẫu bị thay
        Assert.False(TenantContext.IsSampleKey(org.ApiKey));
    }

    [Fact]
    public async Task Ma_to_chuc_do_nguoi_gui_tu_khai_bi_bo_qua()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        await using var db = Open(conn, TenantContext.DefaultOrgId);
        await Seeder.SeedAsync(db);
        var row = new SignMediaBundle { OrgId = Guid.NewGuid(), Scope = "x" };
        db.SignMediaBundles.Add(row);
        await db.SaveChangesAsync();
        Assert.Equal(TenantContext.DefaultOrgId, row.OrgId);

        row.OrgId = Guid.NewGuid();
        await db.SaveChangesAsync();
        Assert.Equal(TenantContext.DefaultOrgId, (await db.SignMediaBundles.IgnoreQueryFilters().AsNoTracking().SingleAsync()).OrgId);
    }

    [Fact]
    public async Task Tep_kem_chung_thu_luu_tren_may_chu_va_tach_theo_to_chuc()
    {
        using var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        await using (var db = Open(conn, TenantContext.DefaultOrgId))
        {
            await Seeder.SeedAsync(db);
            var c = new MediaBundlesController(db);
            Assert.IsType<OkObjectResult>(await c.Save(new("cts:1", "https://a/1.png", null, null)));
            Assert.IsType<OkObjectResult>(await c.Save(new("cts:1", "https://a/2.png", null, null)));
            Assert.IsType<BadRequestObjectResult>(await c.Save(new("cts:1", "javascript:alert(1)", null, null)));
        }
        await using (var same = Open(conn, TenantContext.DefaultOrgId))
            Assert.Contains("https://a/2.png", JsonSerializer.Serialize(((OkObjectResult)await new MediaBundlesController(same).Get("cts:1")).Value));
        await using var other = Open(conn, Guid.NewGuid());
        Assert.DoesNotContain("https://a", JsonSerializer.Serialize(((OkObjectResult)await new MediaBundlesController(other).Get("cts:1")).Value));
    }
}

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using ReportManager.Api.Data;

namespace ReportManager.Api.Tests;

// テスト1つごとに作る。テストどうしで DB を共有すると、前のテストの行が残って結果が変わるため
public sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
{
    // メモリ上の SQLite は接続を閉じると中身が消えるので、テストの間ずっと開いたままにする。
    // テストから DB に保存された生の値を読むためにも使う
    public SqliteConnection Connection { get; }

    public TestWebApplicationFactory()
    {
        Connection = new SqliteConnection("Data Source=:memory:");
        Connection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // WebApplicationFactory は Development で立ち上がるので、上書きしないと
        // appsettings.Development.json のリポジトリの隣のフォルダ（開発用のデータ）を使ってしまう
        builder.UseSetting("Storage:DataDirectory", Path.Combine(Path.GetTempPath(), "ReportManager.Api.Tests"));

        builder.ConfigureTestServices(services =>
        {
            // IDbContextOptionsConfiguration も消さないと、Program.cs の UseSqlite（ファイルの DB）の設定が残る
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(Connection));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Connection.Dispose();
        }
    }
}
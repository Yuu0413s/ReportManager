using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using ReportManager.Api.Data;

namespace ReportManager.Api.Tests;

// テスト1つごとに作る。テストどうしで DB や保存したファイルを共有すると、前のテストの行やファイルが残って結果が変わるため
public sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
{
    // usesFileDatabase が true のときは null（Program.cs のとおり、データのフォルダの中のファイルの SQLite を使う）
    private readonly SqliteConnection? connection;

    private readonly IInterceptor[] interceptors;

    // usesFileDatabase は、同時に送るテストだけで true にする。
    // メモリ上の SQLite は1本の接続を使い回すので、同時に届いた処理を本番と同じ形で確かめられないため。
    // interceptors は、もう1人の更新を決まった時点に割り込ませるテストで使う（並べて送るだけだと、割り込みが起きるかが運しだいになるため）
    public TestWebApplicationFactory(bool usesFileDatabase = false, IInterceptor[]? interceptors = null)
    {
        // ファイルの SQLite の設定は Program.cs のものをそのまま使うので、割り込みを差し込む場所が無い。黙って無視しないよう断る
        if (usesFileDatabase && interceptors is { Length: > 0 })
        {
            throw new ArgumentException("ファイルの SQLite と割り込みは一緒に使えません。", nameof(interceptors));
        }

        this.interceptors = interceptors ?? [];
        DataDirectory = Path.Combine(Path.GetTempPath(), "ReportManager.Api.Tests", Guid.NewGuid().ToString("N"));

        if (!usesFileDatabase)
        {
            connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
        }
    }

    public string DataDirectory { get; }

    public string ReportFilesDirectory => Path.Combine(DataDirectory, "reports");

    // UTC の 15 時（日本時間の翌日 0 時）にしておき、9 時間を足し忘れると日付までずれて気づけるようにする
    public FixedTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 16, 15, 0, 0, TimeSpan.Zero));

    // メモリ上の SQLite は接続を閉じると中身が消えるので、テストの間ずっと開いたままにする。
    // テストから DB に保存された生の値を読むためにも使う
    public SqliteConnection Connection =>
        connection ?? throw new InvalidOperationException(
            "ファイルの SQLite を使うときは Connection を使えません。Services から AppDbContext を取り出して読んでください。");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // WebApplicationFactory は Development で立ち上がるので、上書きしないと
        // appsettings.Development.json のリポジトリの隣のフォルダ（開発用のデータ）を使ってしまう
        builder.UseSetting("Storage:DataDirectory", DataDirectory);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);

            if (connection is null)
            {
                return;
            }

            // IDbContextOptionsConfiguration も消さないと、Program.cs の UseSqlite（ファイルの DB）の設定が残る
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection).AddInterceptors(interceptors));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        connection?.Dispose();

        // Microsoft.Data.Sqlite は接続を使い回すために DB のファイルを開いたまま持っていて、
        // そのままだと Windows ではフォルダを消せないので、先に閉じさせる
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(DataDirectory))
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
    }
}
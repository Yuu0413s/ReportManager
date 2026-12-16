using Microsoft.EntityFrameworkCore;

using ReportManager.Api.Data;

var builder = WebApplication.CreateBuilder(args);

var dataDirectory = ResolveDataDirectory(builder.Configuration, builder.Environment);
Directory.CreateDirectory(dataDirectory);
var databasePath = Path.Combine(dataDirectory, "ReportManager.db");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite($"Data Source={databasePath}"));

var app = builder.Build();

// wwwroot に出力された画面（client を組み立てたもの）を配る
app.UseDefaultFiles();
app.UseStaticFiles();

app.Run();

// 相対パスは appsettings のある場所（ContentRoot）から数える。
// 開発中はリポジトリの外を指し、データをリポジトリに混ぜないため。
static string ResolveDataDirectory(IConfiguration configuration, IWebHostEnvironment environment)
{
    var configuredDirectory = configuration["Storage:DataDirectory"];
    if (string.IsNullOrWhiteSpace(configuredDirectory))
    {
        throw new InvalidOperationException(
            "Storage:DataDirectory が設定されていません。appsettings.json か環境変数で指定してください。");
    }

    return Path.GetFullPath(configuredDirectory, environment.ContentRootPath);
}
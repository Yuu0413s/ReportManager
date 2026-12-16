using System.Text.Json.Serialization;

using Microsoft.EntityFrameworkCore;

using ReportManager.Api.Data;
using ReportManager.Api.Reports;

var builder = WebApplication.CreateBuilder(args);

var dataDirectory = ResolveDataDirectory(builder.Configuration, builder.Environment);
Directory.CreateDirectory(dataDirectory);
var databasePath = Path.Combine(dataDirectory, "ReportManager.db");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite($"Data Source={databasePath}"));

builder.Services.AddProblemDetails();

// 初期設定のままだと enum が数字で返り、画面が数字と意味の対応を持つことになるので、文字列で返す
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

// dotnet ef database update を手で打つ形にしないのは、配置の手順を減らすため。
// サーバーは1台なので、2つのサーバーが同時にマイグレーションを当てる心配は無い
using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
}

// wwwroot に出力された画面（client を組み立てたもの）を配る
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapReportEndpoints();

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
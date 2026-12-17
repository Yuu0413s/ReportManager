using System.Text.Json.Serialization;

using Microsoft.EntityFrameworkCore;

using ReportManager.Api.Data;
using ReportManager.Api.Reports;
using ReportManager.Api.Storage;

var builder = WebApplication.CreateBuilder(args);

var dataDirectory = ResolveDataDirectory(builder.Configuration, builder.Environment);
Directory.CreateDirectory(dataDirectory);
var databasePath = Path.Combine(dataDirectory, "ReportManager.db");
var maxUploadBytes = ResolveMaxUploadBytes(builder.Configuration);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite($"Data Source={databasePath}"));

builder.Services.AddProblemDetails();

// テストで「今」を決まった時刻に差し替えられるよう、DateTime.Now を直接使わずに TimeProvider から読む
builder.Services.AddSingleton(TimeProvider.System);

// Word ファイルは DB のファイルと分けて、データのフォルダの中の reports/ に置く
builder.Services.AddSingleton(serviceProvider => new ReportFileStorage(
    Path.Combine(dataDirectory, "reports"),
    serviceProvider.GetRequiredService<ILogger<ReportFileStorage>>()));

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

app.MapReportEndpoints(maxUploadBytes);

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

// 1回に送れる大きさの上限（バイト）。報告書の大きさによって変えるので、コードに書かず設定から読む
static long ResolveMaxUploadBytes(IConfiguration configuration)
{
    var maxUploadBytes = configuration.GetValue<long?>("Upload:MaxRequestBytes");
    if (maxUploadBytes is null or <= 0)
    {
        throw new InvalidOperationException(
            "Upload:MaxRequestBytes が設定されていないか、0 以下です。appsettings.json か環境変数で 1 以上のバイト数を指定してください。");
    }

    return maxUploadBytes.Value;
}
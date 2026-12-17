namespace ReportManager.Api.Storage;

// 保存先のフォルダはプロパティにしない。Directory という名前のプロパティを置くと、
// このクラスの中の Directory.CreateDirectory などがそのプロパティを指してしまうため
public sealed class ReportFileStorage
{
    private readonly string directory;
    private readonly ILogger<ReportFileStorage> logger;

    public ReportFileStorage(string directory, ILogger<ReportFileStorage> logger)
    {
        this.directory = directory;
        this.logger = logger;
        Directory.CreateDirectory(directory);
    }

    // 保存名は施設名や元のファイル名から作らず、GUID にする。
    // 全角の ＼．．＼ が正規化で \..\ になり（#2 で分かったこと）、保存先のフォルダの外に書けてしまうため
    public async Task<string> SaveAsync(Stream content, CancellationToken cancellationToken)
    {
        var storedFileName = $"{Guid.NewGuid():N}.docx";
        var path = Path.Combine(directory, storedFileName);

        // 既定の FileMode.Create にしないのは、万一 GUID が重なったときに、ほかの報告書のファイルを黙って上書きしないため。
        // 作るのを下の try の外に置くのは、名前が重なって作れなかったとき、catch でそのほかの報告書のファイルを消さないため
        var fileStream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            // 閉じる（書き残しを書き出す）ところまで try の中に入れる。閉じるときの失敗でも書きかけが残らないようにするためと、
            // catch に入る前に閉じておくため（Windows は開いたままのファイルを消せない）
            await using (fileStream)
            {
                await content.CopyToAsync(fileStream, cancellationToken);
            }
        }
        catch
        {
            // 書きかけのファイルは、どの行からも指されないまま残るので消す
            TryDelete(storedFileName);
            throw;
        }

        return storedFileName;
    }

    // 消すのは要らなくなったファイルだけで、消せなくても利用者に見える結果（登録・重複・差し替え）は正しいので、例外にせず記録だけ残す。
    // 例外にすると、Windows で誰かが古いファイルを開いていたとき、差し替えは済んでいるのに失敗と返ってしまう
    public bool TryDelete(string storedFileName)
    {
        // 呼ぶ側の誤り（DB の値が壊れているなど）で、保存先のフォルダの外のファイルを消さないため
        if (Path.GetFileName(storedFileName) != storedFileName)
        {
            throw new ArgumentException($"保存名にフォルダの部分が含まれています: {storedFileName}", nameof(storedFileName));
        }

        try
        {
            // File.Delete は、無いファイルを指定しても例外を投げない
            File.Delete(Path.Combine(directory, storedFileName));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "要らなくなった報告書のファイルを消せませんでした: {StoredFileName}", storedFileName);
            return false;
        }
    }
}
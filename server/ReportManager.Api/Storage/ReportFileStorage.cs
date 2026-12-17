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

    // 無いときは null。差し替えと重なったときにも起きる想定内の失敗なので、例外にしない。
    // File.Exists で確かめてから開かないのは、確かめてから開くまでの間に差し替えや削除で消されうるため
    public FileStream? TryOpenRead(string storedFileName)
    {
        ThrowIfContainsDirectory(storedFileName);

        try
        {
            // FileShare.Delete を付けて、開いている間も差し替え・削除が古いファイルを消せるようにする。
            // Windows は既定（File.OpenRead の FileShare.Read）だと開いているファイルを消せず、ダウンロード中に差し替えると
            // 古いファイルがどの行からも指されずに残る。macOS・Linux は初めから消せるので、この違いはテストで確かめられない
            return new FileStream(
                Path.Combine(directory, storedFileName),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete);
        }
        // 権限が無いなど（UnauthorizedAccessException）は捕まえずにそのまま投げる（500）。null にすると、本当の権限の誤りまで
        // 「ファイルが見つからないので置き換えてください」と案内してしまうため。
        // そのため古い Windows では、差し替えで消されて「削除保留」（名前は残るが開けない）になったファイルを開くと、
        // DownloadReportFile は保存名を読み直さずに 500 を返す。起きるのは別のダウンロード中に差し替えが重なったときだけで、押し直せば直る。
        // Windows のどの版から、消したファイルの名前がすぐ消えるのが既定になったかは確かめていない（#9 で配置先の版を確かめる）
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    // 消すのは要らなくなったファイルだけで、消せなくても利用者に見える結果（登録・重複・差し替え・削除）は正しいので、例外にせず記録だけ残す。
    // 例外にすると、Windows で誰かが古いファイルを開いていたとき、差し替えは済んでいるのに失敗と返ってしまう
    public bool TryDelete(string storedFileName)
    {
        ThrowIfContainsDirectory(storedFileName);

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

    // 呼ぶ側の誤り（DB の値が壊れているなど）で、保存先のフォルダの外のファイルを読んだり消したりしないため
    private static void ThrowIfContainsDirectory(string storedFileName)
    {
        if (Path.GetFileName(storedFileName) != storedFileName)
        {
            throw new ArgumentException($"保存名にフォルダの部分が含まれています: {storedFileName}", nameof(storedFileName));
        }
    }
}
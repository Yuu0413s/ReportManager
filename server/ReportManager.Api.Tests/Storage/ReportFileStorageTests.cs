using Microsoft.Extensions.Logging.Abstractions;

using ReportManager.Api.Storage;

namespace ReportManager.Api.Tests.Storage;

public sealed class ReportFileStorageTests : IDisposable
{
    private readonly string rootDirectory =
        Path.Combine(Path.GetTempPath(), "ReportManager.Api.Tests", Guid.NewGuid().ToString("N"));
    private readonly string reportsDirectory;
    private readonly ReportFileStorage storage;

    public ReportFileStorageTests()
    {
        reportsDirectory = Path.Combine(rootDirectory, "reports");
        storage = new ReportFileStorage(reportsDirectory, NullLogger<ReportFileStorage>.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(rootDirectory))
        {
            Directory.Delete(rootDirectory, recursive: true);
        }
    }

    // ---- 保存 ----

    [Fact]
    public async Task 保存するとフォルダの中に返した名前で送った中身のファイルができる()
    {
        byte[] content = [1, 2, 3, 4];

        var storedFileName = await storage.SaveAsync(new MemoryStream(content), CancellationToken.None);

        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(reportsDirectory, storedFileName)));
    }

    [Fact]
    public async Task 保存した名前はフォルダの部分を含まずdocxで終わる()
    {
        var storedFileName = await storage.SaveAsync(new MemoryStream([1]), CancellationToken.None);

        Assert.Equal(Path.GetFileName(storedFileName), storedFileName);
        Assert.EndsWith(".docx", storedFileName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ファイルを2回保存すると別々の名前になりファイルが2つできる()
    {
        var firstName = await storage.SaveAsync(new MemoryStream([1]), CancellationToken.None);
        var secondName = await storage.SaveAsync(new MemoryStream([2]), CancellationToken.None);

        Assert.NotEqual(firstName, secondName);
        Assert.Equal(2, Directory.GetFiles(reportsDirectory).Length);
    }

    [Fact]
    public async Task 書き込みの途中で読み出し元が失敗すると例外を投げ書きかけのファイルを残さない()
    {
        await Assert.ThrowsAsync<IOException>(
            () => storage.SaveAsync(new FailingAfterFirstReadStream(), CancellationToken.None));

        Assert.Empty(Directory.GetFiles(reportsDirectory));
    }

    // ---- 削除 ----

    [Fact]
    public async Task 削除するとファイルが無くなりtrueを返す()
    {
        var storedFileName = await storage.SaveAsync(new MemoryStream([1]), CancellationToken.None);

        var isDeleted = storage.TryDelete(storedFileName);

        Assert.True(isDeleted);
        Assert.False(File.Exists(Path.Combine(reportsDirectory, storedFileName)));
    }

    [Fact]
    public void 無いファイルを削除してもtrueを返す()
    {
        var isDeleted = storage.TryDelete("0123456789abcdef0123456789abcdef.docx");

        Assert.True(isDeleted);
    }

    [Fact]
    public async Task フォルダの部分を含む名前を削除しようとするとArgumentExceptionを投げフォルダの外のファイルは消えない()
    {
        // 保存を1回呼んで、保存先のフォルダを作らせておく（フォルダが無いせいで消えなかった、とならないように）
        await storage.SaveAsync(new MemoryStream([1]), CancellationToken.None);
        var outsideFilePath = Path.Combine(rootDirectory, "a.docx");
        await File.WriteAllBytesAsync(outsideFilePath, [9]);

        Assert.Throws<ArgumentException>(() => storage.TryDelete("../a.docx"));

        Assert.True(File.Exists(outsideFilePath));
    }

    // ---- 読み出し ----

    [Fact]
    public async Task 保存したファイルを開くと保存した中身を読める()
    {
        byte[] content = [1, 2, 3, 4];
        var storedFileName = await storage.SaveAsync(new MemoryStream(content), CancellationToken.None);

        using var fileStream = storage.TryOpenRead(storedFileName);

        Assert.NotNull(fileStream);
        using var readContent = new MemoryStream();
        await fileStream.CopyToAsync(readContent);
        Assert.Equal(content, readContent.ToArray());
    }

    [Fact]
    public void 無いファイルを開こうとするとnullを返す()
    {
        var fileStream = storage.TryOpenRead("0123456789abcdef0123456789abcdef.docx");

        Assert.Null(fileStream);
    }

    [Fact]
    public async Task フォルダの部分を含む名前を開こうとするとArgumentExceptionを投げる()
    {
        // フォルダの外に実際のファイルを置いておく（ファイルが無いせいで開けなかった、とならないように）
        await storage.SaveAsync(new MemoryStream([1]), CancellationToken.None);
        await File.WriteAllBytesAsync(Path.Combine(rootDirectory, "a.docx"), [9]);

        Assert.Throws<ArgumentException>(() => storage.TryOpenRead("../a.docx"));
    }

    // 1回目の読み出しでは少しだけ中身を返し、2回目で失敗する。ファイルに一部を書いたあとで失敗する場面を作るため
    private sealed class FailingAfterFirstReadStream : Stream
    {
        private bool hasRead;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (hasRead)
            {
                throw new IOException("読み出しに失敗しました（テスト用）");
            }
            hasRead = true;
            buffer[offset] = 1;
            return 1;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (hasRead)
            {
                throw new IOException("読み出しに失敗しました（テスト用）");
            }
            hasRead = true;
            buffer.Span[0] = 1;
            return ValueTask.FromResult(1);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
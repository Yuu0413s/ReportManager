using System.Data.Common;

using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ReportManager.Api.Tests;

// サーバーが決まった種類の SQL を実行する直前に、同じ接続で「もう1人の操作」の SQL を実行する。
// 2つの送信を並べて送るだけだと割り込みが起きるかが運しだいで、読み直しや条件付きの更新・削除を外してもテストが通ることがあるため。
// 割り込みの SQL は EF Core を通さずに実行するので、この割り込みにもう一度かかることはない
public sealed class RivalCommandInterceptor : DbCommandInterceptor
{
    private string? triggerSqlPrefix;
    private string? rivalSql;
    private int remainingCount;
    private int remainingSkipCount;

    public int InterruptedCount { get; private set; }

    // 先頭が triggerSqlPrefix の SQL の直前に rivalSql を実行する。最初の skipCount 回は見送り、そのあと times 回だけ実行する
    public void Arm(string triggerSqlPrefix, string rivalSql, int times, int skipCount = 0)
    {
        this.triggerSqlPrefix = triggerSqlPrefix;
        this.rivalSql = rivalSql;
        remainingCount = times;
        remainingSkipCount = skipCount;
    }

    // UPDATE・DELETE は NonQuery で動く
    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result)
    {
        RunRivalCommandIfArmed(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        RunRivalCommandIfArmed(command);
        return ValueTask.FromResult(result);
    }

    // SELECT は Reader で動く
    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        RunRivalCommandIfArmed(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        RunRivalCommandIfArmed(command);
        return ValueTask.FromResult(result);
    }

    private void RunRivalCommandIfArmed(DbCommand command)
    {
        if (triggerSqlPrefix is null || rivalSql is null || remainingCount <= 0
            || !command.CommandText.TrimStart().StartsWith(triggerSqlPrefix, StringComparison.Ordinal))
        {
            return;
        }

        if (remainingSkipCount > 0)
        {
            remainingSkipCount--;
            return;
        }

        remainingCount--;
        InterruptedCount++;
        using var rivalCommand = command.Connection!.CreateCommand();
        rivalCommand.Transaction = command.Transaction;
        rivalCommand.CommandText = rivalSql;
        rivalCommand.ExecuteNonQuery();
    }
}
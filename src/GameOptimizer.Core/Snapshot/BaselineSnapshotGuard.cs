namespace GameOptimizer.Core.Snapshot;

/// <summary>基线快照确保结局（FEAT-14）。</summary>
public enum BaselineSnapshotEnsureOutcome
{
    /// <summary>本次捕获并写入了基线快照（首次系统写入前的"什么都没改过"状态）。</summary>
    Created,

    /// <summary>快照目录内已有基线快照（state-baseline-*.json），未重复创建，零写入。</summary>
    AlreadyPresent,

    /// <summary>创建失败（<see cref="BaselineSnapshotEnsureResult.Error"/> 说明原因）；调用方提示后继续原操作。</summary>
    Failed,
}

/// <summary>基线快照确保结果：结构化结局 + 文件路径 / 失败原因（供调用方提示与日志留痕，不解析文本）。</summary>
public sealed record BaselineSnapshotEnsureResult(BaselineSnapshotEnsureOutcome Outcome, string? Path = null, string? Error = null)
{
    /// <summary>创建成功或确认已存在都算"基线有着落"；只有 Failed 需要用户知情。</summary>
    public bool Succeeded => Outcome != BaselineSnapshotEnsureOutcome.Failed;

    public bool Created => Outcome == BaselineSnapshotEnsureOutcome.Created;

    public bool AlreadyPresent => Outcome == BaselineSnapshotEnsureOutcome.AlreadyPresent;

    public bool Failed => Outcome == BaselineSnapshotEnsureOutcome.Failed;

    public static BaselineSnapshotEnsureResult CreatedResult(string path) => new(BaselineSnapshotEnsureOutcome.Created, path);

    public static BaselineSnapshotEnsureResult PresentResult(string path) => new(BaselineSnapshotEnsureOutcome.AlreadyPresent, path);

    public static BaselineSnapshotEnsureResult FailedResult(string error) => new(BaselineSnapshotEnsureOutcome.Failed, Error: error);
}

/// <summary>
/// 首次系统写入前的基线快照闸（FEAT-14）：用户第一次执行任何系统写入（订阅创建 / IFEO 写入 /
/// 电源计划创建）前，若快照目录内还没有基线快照，则先捕获一份当前系统状态写入
/// <c>state-baseline-&lt;时间戳&gt;.json</c> —— 让"效果不合预期想回退"时始终有一份改动前的基线可核对、可恢复。
/// <para>失败不阻断：创建失败只返回失败结果、绝不抛出，调用方的原操作照常进行（快照是保险，不是写入前提）；
/// 基线快照不参与"保留最近 10 份"淘汰（<see cref="StateSnapshotFileStore"/> 的保留策略豁免）。</para>
/// <para>复用 FEAT-06 的捕获管线（<see cref="StateSnapshotCapture"/>）与文件写入（<see cref="StateSnapshotFileStore"/>），
/// 不新增任何写语义；文件名沿用快照既有口径（不含用户名 / PID）。</para>
/// </summary>
public sealed class BaselineSnapshotGuard
{
    private readonly StateSnapshotCapture _capture;
    private readonly StateSnapshotFileStore _files;

    public BaselineSnapshotGuard(StateSnapshotCapture capture, StateSnapshotFileStore files)
    {
        _capture = capture;
        _files = files;
    }

    /// <summary>确保基线快照存在：没有则先捕获再写入，已存在时零写入。任何异常都折算为失败结果。</summary>
    public BaselineSnapshotEnsureResult Ensure()
    {
        try
        {
            var existing = _files.FindBaselinePath();
            if (existing is not null)
            {
                return BaselineSnapshotEnsureResult.PresentResult(existing);
            }

            var snapshot = _capture.Capture();
            var written = _files.Write(snapshot, _files.BaselinePath());
            return written.Succeeded
                ? BaselineSnapshotEnsureResult.CreatedResult(written.Path)
                : BaselineSnapshotEnsureResult.FailedResult(written.Error ?? "写入基线快照失败");
        }
        catch (Exception ex)
        {
            return BaselineSnapshotEnsureResult.FailedResult($"自动创建基线快照失败：{ex.Message}");
        }
    }
}

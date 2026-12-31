using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Stillward.VideoWorkbench;

public sealed class JobQueueManager : IDisposable
{
    private readonly object sync = new object();
    private readonly List<QueuedJob> jobs = new List<QueuedJob>();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> jobTokens = new();
    private readonly ConcurrentDictionary<string, MediaEngine> activeEngines = new();
    private int maxConcurrency;
    private int runningCount;
    private bool disposed;

    public JobQueueManager(int maxConcurrency = 1)
    {
        this.maxConcurrency = Math.Clamp(maxConcurrency, 1, 2);
    }

    public int MaxConcurrency
    {
        get
        {
            lock (sync)
            {
                return maxConcurrency;
            }
        }
        set
        {
            lock (sync)
            {
                maxConcurrency = Math.Clamp(value, 1, 2);
            }
            PumpQueue();
        }
    }

    public event Action? QueueChanged;
    public event Action<QueuedJob>? JobUpdated;
    public event Action<QueuedJob>? JobCompleted;

    public IReadOnlyList<QueuedJob> Snapshot()
    {
        lock (sync)
        {
            return jobs.ToList();
        }
    }

    public int ActiveCount
    {
        get
        {
            lock (sync)
            {
                return jobs.Count(j => j.Status is QueuedJobStatus.Queued or QueuedJobStatus.Running);
            }
        }
    }

    public int RunningCount
    {
        get
        {
            lock (sync)
            {
                return runningCount;
            }
        }
    }

    public QueuedJob Enqueue(string operationLabel, JobRequest request, string? customDisplayName = null)
    {
        JobRequest effectiveRequest = request;
        QueuedJob job;
        lock (sync)
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(JobQueueManager));
            }

            // De-conflict output path against active queued/running jobs
            if (!string.IsNullOrWhiteSpace(request.Output))
            {
                HashSet<string> activeOutputs = new HashSet<string>(
                    jobs.Where(j => j.Status is QueuedJobStatus.Queued or QueuedJobStatus.Running && !string.IsNullOrWhiteSpace(j.Request.Output))
                        .Select(j => Path.GetFullPath(j.Request.Output)),
                    StringComparer.OrdinalIgnoreCase);

                string fullOut = Path.GetFullPath(request.Output);
                if (activeOutputs.Contains(fullOut))
                {
                    string dir = Path.GetDirectoryName(fullOut) ?? AppContext.BaseDirectory;
                    string stem = Path.GetFileNameWithoutExtension(fullOut);
                    string ext = Path.GetExtension(fullOut);
                    int counter = 2;
                    string candidate;
                    do
                    {
                        candidate = Path.Combine(dir, $"{stem}_{counter}{ext}");
                        counter++;
                    }
                    while (File.Exists(candidate) || activeOutputs.Contains(Path.GetFullPath(candidate)));
                    effectiveRequest = request with { Output = candidate };
                }
            }

            string display = customDisplayName ?? BuildDisplayName(operationLabel, effectiveRequest);
            job = new QueuedJob
            {
                Operation = effectiveRequest.Operation,
                OperationLabel = operationLabel,
                DisplayName = display,
                Request = effectiveRequest,
                Status = QueuedJobStatus.Queued,
                Progress = new JobProgress(0, "排队等待", Path.GetFileName(effectiveRequest.Output), "queued")
            };

            CancellationTokenSource cts = new CancellationTokenSource();
            jobTokens[job.Id] = cts;
            jobs.Insert(0, job);
        }

        QueueChanged?.Invoke();
        PumpQueue();
        return job;
    }

    public bool CancelJob(string jobId)
    {
        QueuedJob? cancelledQueued = null;
        bool shouldCancelRunning = false;
        lock (sync)
        {
            QueuedJob? target = jobs.FirstOrDefault(j => j.Id == jobId);
            if (target == null) return false;
            if (target.Status is QueuedJobStatus.Completed or QueuedJobStatus.Failed or QueuedJobStatus.Cancelled)
            {
                return false;
            }
            if (target.Status == QueuedJobStatus.Queued)
            {
                target.Status = QueuedJobStatus.Cancelled;
                target.FinishedAt = DateTimeOffset.Now;
                target.Result = new JobResult(false, "已从队列取消", "任务尚未开始，已取消。", target.Request.Output);
                target.Progress = new JobProgress(0, "已取消", "尚未执行", "cancelled");
                if (jobTokens.TryRemove(jobId, out CancellationTokenSource? queuedCts))
                {
                    queuedCts.Dispose();
                }
                cancelledQueued = target;
            }
            else if (target.Status == QueuedJobStatus.Running)
            {
                shouldCancelRunning = true;
            }
        }

        if (cancelledQueued != null)
        {
            JobUpdated?.Invoke(cancelledQueued);
            QueueChanged?.Invoke();
            return true;
        }

        if (!shouldCancelRunning) return false;

        if (jobTokens.TryGetValue(jobId, out CancellationTokenSource? cts))
        {
            try { cts.Cancel(); } catch { }
        }
        if (activeEngines.TryGetValue(jobId, out MediaEngine? engine))
        {
            engine.Cancel();
        }
        return true;
    }

    public QueuedJob? RetryJob(string jobId)
    {
        QueuedJob? original;
        lock (sync)
        {
            original = jobs.FirstOrDefault(j => j.Id == jobId);
            if (original == null || original.Status is QueuedJobStatus.Queued or QueuedJobStatus.Running)
            {
                return null;
            }
        }
        return Enqueue(original.OperationLabel, original.Request, original.DisplayName);
    }

    public void RemoveJob(string jobId)
    {
        bool removed = false;
        lock (sync)
        {
            QueuedJob? target = jobs.FirstOrDefault(j => j.Id == jobId);
            if (target != null && target.Status is not (QueuedJobStatus.Running or QueuedJobStatus.Queued))
            {
                jobs.Remove(target);
                removed = true;
            }
        }
        if (removed) QueueChanged?.Invoke();
    }

    public void ClearFinished()
    {
        int removed;
        lock (sync)
        {
            removed = jobs.RemoveAll(j => j.Status is QueuedJobStatus.Completed or QueuedJobStatus.Failed or QueuedJobStatus.Cancelled);
        }
        if (removed > 0) QueueChanged?.Invoke();
    }

    public void CancelAll()
    {
        List<string> ids;
        lock (sync)
        {
            ids = jobs.Where(j => j.Status is QueuedJobStatus.Queued or QueuedJobStatus.Running).Select(j => j.Id).ToList();
        }
        foreach (string id in ids) CancelJob(id);
    }

    private void PumpQueue()
    {
        while (true)
        {
            QueuedJob? next = null;
            lock (sync)
            {
                if (disposed || runningCount >= maxConcurrency) return;
                // Pick the oldest queued job (FIFO order)
                next = jobs.LastOrDefault(j => j.Status == QueuedJobStatus.Queued);
                if (next == null) return;
                next.Status = QueuedJobStatus.Running;
                next.StartedAt = DateTimeOffset.Now;
                next.Progress = new JobProgress(1, "启动任务", "正在初始化本地媒体引擎…", "prepare");
                runningCount++;
            }

            JobUpdated?.Invoke(next);
            QueueChanged?.Invoke();
            _ = RunJobAsync(next);
        }
    }

    private async Task RunJobAsync(QueuedJob job)
    {
        MediaEngine engine = new MediaEngine();
        activeEngines[job.Id] = engine;
        CancellationToken token = jobTokens.TryGetValue(job.Id, out CancellationTokenSource? cts)
            ? cts.Token
            : CancellationToken.None;

        engine.Progress += p =>
        {
            bool updated = false;
            lock (sync)
            {
                if (job.Status == QueuedJobStatus.Running)
                {
                    job.Progress = p;
                    updated = true;
                }
            }
            if (updated) JobUpdated?.Invoke(job);
        };

        try
        {
            JobResult result = await engine.ExecuteAsync(job.Request, progressSink: null, token).ConfigureAwait(false);
            lock (sync)
            {
                job.Result = result;
                job.FinishedAt = DateTimeOffset.Now;

                if (token.IsCancellationRequested)
                {
                    job.Status = QueuedJobStatus.Cancelled;
                    job.Progress = new JobProgress(job.Progress.Percent, "已取消", result.Detail, "cancelled");
                }
                else if (result.Success)
                {
                    job.Status = QueuedJobStatus.Completed;
                    job.Progress = new JobProgress(100, "已完成", result.Detail, "done");
                }
                else
                {
                    job.Status = QueuedJobStatus.Failed;
                    job.Progress = new JobProgress(job.Progress.Percent, "失败", result.Detail, "failed");
                }
            }
        }
        catch (Exception ex)
        {
            lock (sync)
            {
                job.FinishedAt = DateTimeOffset.Now;
                job.Status = token.IsCancellationRequested ? QueuedJobStatus.Cancelled : QueuedJobStatus.Failed;
                job.Result = new JobResult(false, "处理失败", ex.Message, job.Request.Output);
                job.Progress = new JobProgress(0, "失败", ex.Message, "failed");
            }
        }
        finally
        {
            activeEngines.TryRemove(job.Id, out _);
            if (jobTokens.TryRemove(job.Id, out CancellationTokenSource? doneCts))
            {
                doneCts.Dispose();
            }
            lock (sync)
            {
                runningCount = Math.Max(0, runningCount - 1);
            }
            JobUpdated?.Invoke(job);
            JobCompleted?.Invoke(job);
            QueueChanged?.Invoke();
            PumpQueue();
        }
    }

    private static string BuildDisplayName(string operationLabel, JobRequest request)
    {
        string inputLabel = request.Inputs.Count switch
        {
            0 => "未命名",
            1 => Path.GetFileName(request.Inputs[0]),
            _ => $"{Path.GetFileName(request.Inputs[0])} 等 {request.Inputs.Count} 个文件"
        };
        return $"{operationLabel} · {inputLabel}";
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
        }
        CancelAll();
    }
}

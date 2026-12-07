using System.Collections.Concurrent;
using System.Threading.Channels;
using RAGNavigator.Knowledge.Models;
using RAGNavigator.Knowledge.Services;

namespace RAGNavigator.Knowledge.Service;

internal sealed partial class IngestionQueue(DocumentProcessor processor, ILogger<IngestionQueue> logger) : BackgroundService
{
    private readonly Channel<IngestionJob> _pending = Channel.CreateBounded<IngestionJob>(new BoundedChannelOptions(8)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly ConcurrentDictionary<Guid, IngestionJobStatus> _statuses = new();
    private readonly Queue<Guid> _completed = new();

    public IngestionJobStatus? Enqueue(IReadOnlyList<string> folders)
    {
        var job = new IngestionJob(Guid.NewGuid(), folders);
        var status = new IngestionJobStatus(job.Id, "queued");
        _statuses[job.Id] = status;
        if (_pending.Writer.TryWrite(job))
            return status;

        _statuses.TryRemove(job.Id, out _);
        return null;
    }

    public IngestionJobStatus? Get(Guid id) => _statuses.GetValueOrDefault(id);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _pending.Reader.ReadAllAsync(stoppingToken))
        {
            _statuses[job.Id] = new(job.Id, "running");
            try
            {
                var summary = await processor.IngestDocumentsAsync(job.Folders,
                    progress =>
                    {
                        var status = _statuses[job.Id];
                        var lastFailedFile = progress.LastFailedFile ?? status.Progress?.LastFailedFile;
                        _statuses[job.Id] = status with { Progress = progress with { LastFailedFile = lastFailedFile } };
                    }, stoppingToken);
                _statuses[job.Id] = _statuses[job.Id] with { State = "completed", Summary = summary };
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                _statuses[job.Id] = _statuses[job.Id] with { State = "cancelled" };
                return;
            }
            // This is the boundary between jobs. Ordinary errors must leave the worker available.
            catch (Exception exception) when (exception is not (OutOfMemoryException or AccessViolationException))
            {
                IngestionFailed(logger, exception, job.Id);
                _statuses[job.Id] = _statuses[job.Id] with { State = "failed", Error = "Ingestion failed. See the service logs." };
            }

            _completed.Enqueue(job.Id);
            if (_completed.Count > 100)
                _statuses.TryRemove(_completed.Dequeue(), out _);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Ingestion job {JobId} failed")]
    private static partial void IngestionFailed(ILogger logger, Exception exception, Guid jobId);

    private sealed record IngestionJob(Guid Id, IReadOnlyList<string> Folders);
}

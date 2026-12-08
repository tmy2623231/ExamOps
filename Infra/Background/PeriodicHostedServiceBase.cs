namespace ExamOps.Infra.Background;

public abstract class PeriodicHostedServiceBase(TimeSpan interval) : IHostedService, IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private Task? _loop;

    protected virtual bool RunImmediately => false;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _loop = Task.Run(() => RunAsync(_stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        if (_loop is not null) await _loop.WaitAsync(cancellationToken);
        Dispose();
    }

    public void Dispose() => _stopping.Dispose();

    protected abstract Task TickAsync(CancellationToken ct);

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            if (RunImmediately) await TickAsync(ct);
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(ct))
                await TickAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }
}

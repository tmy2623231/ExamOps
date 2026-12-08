using ExamOps.BLL;

namespace ExamOps.Infra.Background;

public sealed class ExamBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<ExamBackgroundService> logger) : PeriodicHostedServiceBase(TimeSpan.FromSeconds(15))
{
    protected override async Task TickAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ExamMaintenanceService>().SynchronizeAssignmentsAsync();
            await scope.ServiceProvider.GetRequiredService<ExamAttemptService>().AutoSubmitDueAsync();
            await scope.ServiceProvider.GetRequiredService<ResultReleaseService>().TryAutoPublishDueAsync();
            await scope.ServiceProvider.GetRequiredService<OutboxConsumerService>().ProcessDueAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "考试后台任务执行失败，下一轮继续重试");
        }
    }
}

using ExamOps.Model.Entities;

namespace ExamOps.BLL;

public interface IOutboxNotifier
{
    Task NotifyAsync(OutboxMessage message, CancellationToken cancellationToken = default);
}

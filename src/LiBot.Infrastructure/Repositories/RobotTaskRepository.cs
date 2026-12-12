using LiBot.Application.Interfaces;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LiBot.Infrastructure.Repositories;

public sealed class RobotTaskRepository(LiBotDbContext db) : IRobotTaskRepository
{
    public async Task<bool> IsSimulationTaskAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        return string.Equals(job?.ExecutionMode, "sim", StringComparison.OrdinalIgnoreCase);
    }
}

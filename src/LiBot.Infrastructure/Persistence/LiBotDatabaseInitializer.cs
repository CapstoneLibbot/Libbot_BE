using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LiBot.Infrastructure.Persistence;

/// <summary>
/// Applies database migrations and ensures the default robot model exists.
/// Library floor/map/book data and workflow definitions are managed via API/migrations.
/// </summary>
public static class LiBotDatabaseInitializer
{
    public static async Task InitializeLiBotDatabaseAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LiBotDbContext>();

        await db.Database.MigrateAsync(cancellationToken);
        await EnsureDefaultRobotModelAsync(db, cancellationToken);
    }

    private static async Task EnsureDefaultRobotModelAsync(
        LiBotDbContext db,
        CancellationToken cancellationToken)
    {
        if (await db.RobotModels.AnyAsync(cancellationToken))
            return;

        db.RobotModels.Add(new LiBot.Domain.Robot.RobotModel(
            LiBot.Domain.Robot.RobotModel.DefaultModelCode,
            LiBot.Domain.Robot.RobotModel.DefaultCapabilitiesJson,
            LiBot.Domain.Robot.RobotModel.DefaultParamsJson,
            isActive: true,
            id: LiBot.Domain.Robot.RobotModel.DefaultModelId));
        await db.SaveChangesAsync(cancellationToken);
    }
}

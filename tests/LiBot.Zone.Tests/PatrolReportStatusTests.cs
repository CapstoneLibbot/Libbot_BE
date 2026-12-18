using LiBot.Domain.Enums;
using LiBot.Domain.Job;
using LiBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LiBot.Tests.ZonePolicy;

public sealed class PatrolReportStatusTests
{
    [Theory]
    [InlineData(PatrolReportStatus.Process, "Process")]
    [InlineData(PatrolReportStatus.Complete, "Complete")]
    [InlineData(PatrolReportStatus.Fail, "Fail")]
    [InlineData(PatrolReportStatus.PartiallyCompleted, "PartiallyCompleted")]
    public void MapsPatrolReportStatusToExistingStringColumn(PatrolReportStatus status, string storedValue)
    {
        var options = new DbContextOptionsBuilder<LiBotDbContext>().UseSqlServer().Options;
        using var db = new LiBotDbContext(options);
        var property = db.Model.FindEntityType(typeof(PatrolReport))!.FindProperty(nameof(PatrolReport.Status))!;
        var column = property.GetRelationalTypeMapping();

        Assert.Equal("nvarchar(20)", column.StoreType);
        Assert.NotNull(column.Converter);
        Assert.Equal(storedValue, column.Converter.ConvertToProvider(status));
        Assert.Equal(status, column.Converter.ConvertFromProvider(storedValue));
    }
}

namespace GeoSensePlus.Core.UnitTest.Services;

using GeoSensePlus.Core.Services;
using GeoSensePlus.Data.DatabaseModels.Messaging;
using GeoSensePlus.Data.DbContexts;
using GeoSensePlus.Mqtt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

public class DataPointServiceTests
{
    ITestOutputHelper _output;

    private readonly Mock<ILogger<DataPointService>> _mockLogger;

    public DataPointServiceTests(ITestOutputHelper output)
    {
        _output = output;
        _mockLogger = new Mock<ILogger<DataPointService>>();
    }

    private ApplicationDbContext CreateTestContext()
    {
        return ApplicationDbContext.CreateTestContext();
    }

    private DataPointService CreateService(ApplicationDbContext context)
    {
        return new DataPointService(context, _mockLogger.Object, new PointGroupService(context, Mock.Of<ILogger<PointGroupService>>(), Mock.Of<IMqttClientService>(), Mock.Of<IServiceScopeFactory>()));
    }

    [Fact]
    public async Task AddPointsAsync_AddsPointsToGroup()
    {
        // Arrange
        int groupId;
        using (var arrangeContext = CreateTestContext())
        {
            var group = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            arrangeContext.Add(group);
            await arrangeContext.SaveChangesAsync();
            groupId = group.Id;
        }

        // Act
        List<DataPoint> points;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            points = await service.AddPointsAsync(["P1", "P2"], groupId);
        }

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var group = await assertContext.PointGroups.Include(g => g.DataPoints).FirstOrDefaultAsync(g => g.Id == groupId);
            Assert.NotNull(group);
            Assert.Equal(2, group.DataPoints.Count);
            Assert.All(group.DataPoints, p => Assert.Equal(groupId, p.ParentId));
        }

        // Verify logging
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString().Contains("Skipping duplicate point name")),
                It.IsAny<Exception>(),
                It.Is<Func<It.IsAnyType, Exception, string>>((v, t) => true)
            ),Times.Never);
    }

    [Fact]
    public async Task CreatePointAsync_CreatesPointWithAllFields()
    {
        // Arrange
        int groupId;
        using (var arrangeContext = CreateTestContext())
        {
            var group = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            arrangeContext.Add(group);
            await arrangeContext.SaveChangesAsync();
            groupId = group.Id;
        }

        // Act
        DataPoint created;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            created = await service.CreatePointAsync("P1", groupId, "Test description", 1.23);
        }

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var point = await assertContext.DataPoints.FirstOrDefaultAsync(p => p.Id == created.Id);
            Assert.NotNull(point);
            Assert.Equal("P1", point.Name);
            Assert.Equal(groupId, point.ParentId);
            Assert.Equal("Test description", point.Description);
            Assert.Equal(1.23, point.ScalarValue);
        }
    }

    [Fact]
    public async Task CreatePointAsync_CreatesPointWithDefaultsWhenOptionalFieldsOmitted()
    {
        // Arrange
        int groupId;
        using (var arrangeContext = CreateTestContext())
        {
            var group = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            arrangeContext.Add(group);
            await arrangeContext.SaveChangesAsync();
            groupId = group.Id;
        }

        // Act
        DataPoint created;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            created = await service.CreatePointAsync("P1", groupId);
        }

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var point = await assertContext.DataPoints.FirstOrDefaultAsync(p => p.Id == created.Id);
            Assert.NotNull(point);
            Assert.Equal("P1", point.Name);
            Assert.Null(point.Description);
            Assert.Null(point.ScalarValue);
        }
    }

    [Fact]
    public async Task CreatePointAsync_ThrowsWhenParentGroupMissing()
    {
        // Act & Assert
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreatePointAsync("P1", -1));
    }

    [Fact]
    public async Task CreatePointAsync_ThrowsWhenNameAlreadyExistsUnderGroup()
    {
        // Arrange
        int groupId;
        using (var arrangeContext = CreateTestContext())
        {
            var group = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            arrangeContext.Add(group);
            arrangeContext.Add(new DataPoint { Name = "P1", Parent = group });
            await arrangeContext.SaveChangesAsync();
            groupId = group.Id;
        }

        // Act & Assert
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreatePointAsync("P1", groupId));
    }

    [Fact]
    public async Task UpdatePointAsync_UpdatesOnlyProvidedFields()
    {
        // Arrange
        int pointId;
        using (var arrangeContext = CreateTestContext())
        {
            var group = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            var point = new DataPoint { Name = "P1", Parent = group, Description = "Old description", ScalarValue = 1.0 };
            arrangeContext.Add(group);
            arrangeContext.Add(point);
            await arrangeContext.SaveChangesAsync();
            pointId = point.Id;
        }

        // Act - update name and scalar value, leave description untouched
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            var updated = await service.UpdatePointAsync(pointId, name: "P1_Renamed", scalarValue: 2.5);
            Assert.NotNull(updated);
        }

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var point = await assertContext.DataPoints.FirstOrDefaultAsync(p => p.Id == pointId);
            Assert.NotNull(point);
            Assert.Equal("P1_Renamed", point.Name);
            Assert.Equal("Old description", point.Description);
            Assert.Equal(2.5, point.ScalarValue);
        }
    }

    [Fact]
    public async Task UpdatePointAsync_ReturnsNullForUnknownPoint()
    {
        // Act
        DataPoint? result;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            result = await service.UpdatePointAsync(-1, name: "NewName");
        }

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task UpdatePointAsync_ThrowsWhenNewNameConflictsWithSibling()
    {
        // Arrange
        int p2Id;
        using (var arrangeContext = CreateTestContext())
        {
            var group = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            var p1 = new DataPoint { Name = "P1", Parent = group };
            var p2 = new DataPoint { Name = "P2", Parent = group };
            arrangeContext.Add(group);
            arrangeContext.AddRange(p1, p2);
            await arrangeContext.SaveChangesAsync();
            p2Id = p2.Id;
        }

        // Act & Assert
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePointAsync(p2Id, name: "P1"));
    }

    [Fact]
    public async Task RemovePointsAsync_RemovesCorrectPoints()
    {
        // Arrange
        int groupId;
        int[] pointIds;
        using (var arrangeContext = CreateTestContext())
        {
            var group = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            var points = new[] {
                new DataPoint { Name = "P1", Parent = group },
                new DataPoint { Name = "P2", Parent = group }
            };
            arrangeContext.Add(group);
            arrangeContext.AddRange(points);
            await arrangeContext.SaveChangesAsync();
            groupId = group.Id;
            pointIds = points.Select(p => p.Id).ToArray();
            Assert.Equal(2, group.DataPoints.Count);
        }

        // Act
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            await service.RemovePointsAsync(pointIds);
        }

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var group = await assertContext.PointGroups.Include(g => g.DataPoints).FirstOrDefaultAsync(g => g.Id == groupId);
            Assert.NotNull(group);
            Assert.Empty(group.DataPoints);
        }
    }

    [Fact]
    public async Task MovePointsAsync_MovesPointsToNewGroup()
    {
        // Arrange
        int g1Id, g2Id;
        int[] pointIds;
        using (var arrangeContext = CreateTestContext())
        {
            var g1 = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            var g2 = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            var points = new[] {
                new DataPoint { Name = "P1", Parent = g1 },
                new DataPoint { Name = "P2", Parent = g1 }
            };
            arrangeContext.AddRange(g1, g2);
            arrangeContext.AddRange(points);
            await arrangeContext.SaveChangesAsync();
            g1Id = g1.Id;
            g2Id = g2.Id;
            pointIds = points.Select(p => p.Id).ToArray();
            Assert.All(points, p => Assert.Equal(g1Id, p.ParentId));
        }

        // Act
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            await service.MovePointsAsync(pointIds, g2Id);
        }

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var points = await assertContext.DataPoints.Where(p => pointIds.Contains(p.Id)).ToListAsync();
            Assert.All(points, p => Assert.Equal(g2Id, p.ParentId));
        }
    }

    [Fact]
    public async Task GetFullPathOfPointAsync_ReturnsCorrectPath()
    {
        // Arrange
        int pointId;
        string rootName = $"Root_{Guid.NewGuid().ToString("N")[..6]}";
        using (var arrangeContext = CreateTestContext())
        {
            var root = new PointGroup { Name =  rootName};
            var child = new PointGroup { Name = "Child", Parent = root };
            var point = new DataPoint { Name = "Leaf", Parent = child };
            arrangeContext.AddRange(root, child, point);
            await arrangeContext.SaveChangesAsync();
            pointId = point.Id;
        }

        // Act
        string path;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            path = await service.GetFullPathOfPointAsync(pointId);
        }

        // Assert
        Assert.Equal($"{rootName}/Child/Leaf", path);
    }

    [Fact]
    public async Task FindPointByPathAsync_ReturnsCorrectPoint()
    {
        // Arrange
        DataPoint testPoint;
        string rootName = $"Root_{Guid.NewGuid().ToString("N")[..6]}";
        using (var arrangeContext = CreateTestContext())
        {
            var root = new PointGroup { Name = rootName };
            var child = new PointGroup { Name = "Child", Parent = root };
            testPoint = new DataPoint { Name = "TestPoint", Parent = child };
            arrangeContext.AddRange(root, child, testPoint);
            await arrangeContext.SaveChangesAsync();
        }

        // Act
        DataPoint foundPoint;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            foundPoint = await service.FindPointByPathAsync($"{rootName}/Child/TestPoint");
        }

        // Assert
        Assert.NotNull(foundPoint);
        Assert.Equal(testPoint.Id, foundPoint.Id);
        Assert.Equal(testPoint.Name, foundPoint.Name);
        Assert.Equal("Child", foundPoint.Parent.Name);
        Assert.Equal(rootName, foundPoint.Parent.Parent.Name);
    }

    [Fact]
    public async Task FindPointByPathAsync_ReturnsNullForInvalidPath()
    {
        // Arrange
        using (var arrangeContext = CreateTestContext())
        {
            var root = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            var child = new PointGroup { Name = "Child", Parent = root };
            var point = new DataPoint { Name = "TestPoint", Parent = child };
            arrangeContext.AddRange(root, child, point);
            await arrangeContext.SaveChangesAsync();
        }

        // Act
        DataPoint foundPoint;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            foundPoint = await service.FindPointByPathAsync("Root/Child/NonExistentPoint");
        }

        // Assert
        Assert.Null(foundPoint);
    }

    [Fact]
    public async Task FindPointByPathAsync_ReturnsNullForInvalidGroupPath()
    {
        // Arrange
        using (var arrangeContext = CreateTestContext())
        {
            var root = new PointGroup { Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}" };
            var child = new PointGroup { Name = "Child", Parent = root };
            var point = new DataPoint { Name = "TestPoint", Parent = child };
            arrangeContext.AddRange(root, child, point);
            await arrangeContext.SaveChangesAsync();
        }

        // Act
        DataPoint foundPoint;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            foundPoint = await service.FindPointByPathAsync("Root/InvalidGroup/TestPoint");
        }

        // Assert
        Assert.Null(foundPoint);
    }

    [Fact]
    public async Task GetPointsByGroupAsync_ReturnsOnlyPointsOfThatGroup()
    {
        // Arrange - two groups with disjoint points
        string rootName = $"Root_{Guid.NewGuid().ToString("N")[..6]}";
        int group1Id, group2Id;
        using (var arrangeContext = CreateTestContext())
        {
            var group1 = new PointGroup { Name = rootName };
            var group2 = new PointGroup { Name = rootName + "B" };
            var points1 = new[]
            {
                new DataPoint { Name = "P11", Parent = group1 },
                new DataPoint { Name = "P12", Parent = group1 }
            };
            var points2 = new[] { new DataPoint { Name = "P21", Parent = group2 } };
            arrangeContext.AddRange(group1, group2);
            arrangeContext.AddRange(points1);
            arrangeContext.AddRange(points2);
            await arrangeContext.SaveChangesAsync();
            group1Id = group1.Id;
            group2Id = group2.Id;
        }

        // Act
        List<DataPoint>? result1, result2;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            result1 = await service.GetPointsByGroupAsync(group1Id);
            result2 = await service.GetPointsByGroupAsync(group2Id);
        }

        // Assert
        Assert.NotNull(result1);
        Assert.Equal(2, result1.Count);
        Assert.All(result1, p => Assert.Equal(group1Id, p.ParentId));
        Assert.NotNull(result2);
        var single = Assert.Single(result2);
        Assert.Equal(group2Id, single.ParentId);
    }

    [Fact]
    public async Task GetPointsByGroupAsync_ReturnsNullForUnknownGroup()
    {
        // Act
        List<DataPoint>? result;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            result = await service.GetPointsByGroupAsync(-1);
        }

        // Assert
        Assert.Null(result);
    }
}

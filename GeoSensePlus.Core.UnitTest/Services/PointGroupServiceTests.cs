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

public class PointGroupServiceTests
{
    ITestOutputHelper _output;

    private readonly Mock<ILogger<PointGroupService>> _mockLogger;

    public PointGroupServiceTests(ITestOutputHelper output)
    {
        _output = output;
        _mockLogger = new Mock<ILogger<PointGroupService>>();
    }

    private ApplicationDbContext CreateTestContext()
    {
        return ApplicationDbContext.CreateTestContext();
    }

    private PointGroupService CreateService(ApplicationDbContext context)
    {
        return new PointGroupService(context, _mockLogger.Object, Mock.Of<IMqttClientService>(), CreateScopeFactory());
    }

    /// <summary>
    /// A real scope factory handing out test contexts, like the DI container does in the app:
    /// the MQTT message handler must get a fresh DbContext for every message.
    /// </summary>
    private static IServiceScopeFactory CreateScopeFactory()
    {
        return new ServiceCollection()
            .AddScoped(_ => ApplicationDbContext.CreateTestContext())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();
    }

    private static string NewRootName()
    {
        return $"Root_{Guid.NewGuid().ToString("N")[..6]}";
    }

    /// <summary>
    /// Regression test for GetAllChildGroupsFlatAsync: the recursive CTE passed to FromSqlRaw must return
    /// ALL columns mapped on PointGroup, otherwise EF Core's composed projection fails with Postgres 42703
    /// (e.g. "column g.created_at does not exist").
    /// Also verifies the tree contains groups only - data points must NOT be included.
    /// </summary>
    [Fact]
    public async Task GetNestedTreeAsync_ReturnsSubtreeWithoutPoints()
    {
        // Arrange - a point (with a channel) exists under the child group, to prove it is excluded
        int rootId;
        string rootName = $"Root_{Guid.NewGuid().ToString("N")[..6]}";
        using (var arrangeContext = CreateTestContext())
        {
            var root = new PointGroup { Name = rootName };
            var child = new PointGroup { Name = "Child", Parent = root };
            var point = new DataPoint { Name = "Leaf", Parent = child };
            var channel = new DataChannel { DataPoint = point };
            arrangeContext.AddRange(root, child, point, channel);
            await arrangeContext.SaveChangesAsync();
            rootId = root.Id;
        }

        // Act
        List<PointGroup> tree;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            tree = await service.GetNestedTreeAsync(rootId);
        }

        // Assert
        var rootNode = Assert.Single(tree);
        Assert.Equal(rootId, rootNode.Id);
        var childNode = Assert.Single(rootNode.Children);
        Assert.Equal("Child", childNode.Name);
        Assert.Empty(rootNode.DataPoints);
        Assert.Empty(childNode.DataPoints);
    }

    /// <summary>
    /// GetNestedTreeAsync without rootId (null) should return all root groups of the forest,
    /// each with its nested children populated.
    /// </summary>
    [Fact]
    public async Task GetNestedTreeAsync_WithoutRootId_ReturnsAllTrees()
    {
        // Arrange - create two distinct roots, each with a child
        string root1Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}";
        string root2Name = $"Root_{Guid.NewGuid().ToString("N")[..6]}";
        int root1Id, root2Id;
        using (var arrangeContext = CreateTestContext())
        {
            var root1 = new PointGroup { Name = root1Name };
            var root2 = new PointGroup { Name = root2Name };
            var child1 = new PointGroup { Name = "Child1", Parent = root1 };
            var child2 = new PointGroup { Name = "Child2", Parent = root2 };
            arrangeContext.AddRange(root1, root2, child1, child2);
            await arrangeContext.SaveChangesAsync();
            root1Id = root1.Id;
            root2Id = root2.Id;
        }

        // Act
        List<PointGroup> forest;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            forest = await service.GetNestedTreeAsync();
        }

        // Assert - the shared test DB may contain groups from other tests, so use "contains" assertions
        var node1 = forest.FirstOrDefault(g => g.Id == root1Id);
        var node2 = forest.FirstOrDefault(g => g.Id == root2Id);
        Assert.NotNull(node1);
        Assert.NotNull(node2);
        var childNode1 = Assert.Single(node1.Children);
        Assert.Equal("Child1", childNode1.Name);
        var childNode2 = Assert.Single(node2.Children);
        Assert.Equal("Child2", childNode2.Name);
    }

    [Fact]
    public async Task AddGroupAsync_ThrowsForDuplicateRootName()
    {
        // Arrange
        string rootName = $"Root_{Guid.NewGuid().ToString("N")[..6]}";
        using (var arrangeContext = CreateTestContext())
        {
            var root = new PointGroup { Name = rootName };
            arrangeContext.Add(root);
            await arrangeContext.SaveChangesAsync();
        }

        // Act & Assert
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AddGroupAsync(rootName));
            Assert.Contains($"A group with name '{rootName}' already exists", ex.Message);
        }
    }

    /// <summary>
    /// RemoveGroupAsync with default cascade must physically delete the subtree -
    /// rows removed from the database, not soft-deleted via IsDeleted.
    /// </summary>
    [Fact]
    public async Task RemoveGroupAsync_WithDefaultCascade_PhysicallyDeletesSubtree()
    {
        // Arrange
        string rootName = $"Root_{Guid.NewGuid().ToString("N")[..6]}";
        int rootId;
        using (var arrangeContext = CreateTestContext())
        {
            var root = new PointGroup { Name = rootName };
            var child = new PointGroup { Name = "Child", Parent = root };
            arrangeContext.AddRange(root, child);
            await arrangeContext.SaveChangesAsync();
            rootId = root.Id;
        }

        // Act - cascade left at its default (true)
        bool removed;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            removed = await service.RemoveGroupAsync(rootId, deleteWithChildren: true);
        }

        // Assert - rows are physically gone, not flagged
        Assert.True(removed);
        using (var assertContext = CreateTestContext())
        {
            Assert.False(await assertContext.Set<PointGroup>()
                .AnyAsync(g => g.Id == rootId || g.ParentId == rootId));
        }
    }

    [Fact]
    public async Task SubscribeAsync_SubscribesGroupPathPlusSingleLevelWildcard()
    {
        // Arrange
        string rootName = NewRootName();
        int groupId;
        using (var arrangeContext = CreateTestContext())
        {
            var root = new PointGroup { Name = rootName };
            var child = new PointGroup { Name = "Child", Parent = root };
            arrangeContext.AddRange(root, child);
            await arrangeContext.SaveChangesAsync();
            groupId = child.Id;
        }

        var mqttClients = new Mock<IMqttClientService>();
        mqttClients.Setup(m => m.SubscribeOnAllConnectionsAsync($"{rootName}/Child/+", It.IsAny<Func<MqttReceivedMessage, Task>>()))
                   .ReturnsAsync(new[] { "client_a", "client_b" });

        PointGroupSubscription subscription;
        using (var actContext = CreateTestContext())
        {
            var service = new PointGroupService(actContext, _mockLogger.Object, mqttClients.Object, CreateScopeFactory());
            subscription = await service.SubscribeAsync(groupId);
        }

        // Assert
        Assert.NotNull(subscription);
        Assert.Equal($"{rootName}/Child/+", subscription.Topic);
        Assert.Equal(new[] { "client_a", "client_b" }, subscription.OutboundClientIds);
    }

    [Fact]
    public async Task SubscribeAsync_UnknownGroup_ReturnsNullWithoutSubscribing()
    {
        // Arrange
        var mqttClients = new Mock<IMqttClientService>();

        // Act
        PointGroupSubscription subscription;
        using (var actContext = CreateTestContext())
        {
            var service = new PointGroupService(actContext, _mockLogger.Object, mqttClients.Object, CreateScopeFactory());
            subscription = await service.SubscribeAsync(-1);
        }

        // Assert
        Assert.Null(subscription);
        mqttClients.Verify(m => m.SubscribeOnAllConnectionsAsync(It.IsAny<string>(), It.IsAny<Func<MqttReceivedMessage, Task>>()), Times.Never);
    }

    /// <summary>
    /// A message on "path/Temperature" must update the direct point "Temperature" of the subscribed group
    /// and refresh its timestamp; the sibling point and the same-named point of the child group stay untouched.
    /// </summary>
    [Fact]
    public async Task SubscribedMessage_UpdatesMatchingDirectPointValue()
    {
        // Arrange
        var points = await ArrangePointsAsync();

        // an old timestamp, to tell whether the update refreshes it
        var staleTime = DateTimeOffset.UtcNow.AddDays(-1);
        using (var arrangeContext = CreateTestContext())
        {
            await arrangeContext.Set<DataPoint>()
                .Where(p => p.Id == points.TemperatureId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.UpdatedAt, staleTime));
        }

        var handler = await SubscribeAndCaptureHandlerAsync(points.GroupId, points.GroupPath);

        // Act
        await handler(new MqttReceivedMessage($"{points.GroupPath}/Temperature", """{"value": 23.5}"""));

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var temperature = await assertContext.Set<DataPoint>().AsNoTracking().SingleAsync(p => p.Id == points.TemperatureId);
            Assert.Equal(23.5, temperature.ScalarValue);
            Assert.True(temperature.UpdatedAt > staleTime);

            var pressure = await assertContext.Set<DataPoint>().AsNoTracking().SingleAsync(p => p.Id == points.PressureId);
            Assert.Null(pressure.ScalarValue);

            var nestedTemperature = await assertContext.Set<DataPoint>().AsNoTracking().SingleAsync(p => p.Id == points.NestedTemperatureId);
            Assert.Null(nestedTemperature.ScalarValue);
        }
    }

    [Fact]
    public async Task SubscribedMessage_WithNumericStringValue_UpdatesPointValue()
    {
        // Arrange
        var points = await ArrangePointsAsync();
        var handler = await SubscribeAndCaptureHandlerAsync(points.GroupId, points.GroupPath);

        // Act
        await handler(new MqttReceivedMessage($"{points.GroupPath}/Temperature", """{"value": "23.5"}"""));

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var temperature = await assertContext.Set<DataPoint>().AsNoTracking().SingleAsync(p => p.Id == points.TemperatureId);
            Assert.Equal(23.5, temperature.ScalarValue);
        }
    }

    [Theory]
    [InlineData("""{"value": "abc"}""")]    // string that isn't a number
    [InlineData("""{"value": true}""")]
    [InlineData("""{"value": null}""")]
    [InlineData("""{"other": 1}""")]        // no "value" field
    [InlineData("""[23.5]""")]              // not an object
    [InlineData("not json")]
    [InlineData("")]
    public async Task SubscribedMessage_WithoutNumericValue_LeavesPointsUntouched(string payload)
    {
        // Arrange
        var points = await ArrangePointsAsync();
        var handler = await SubscribeAndCaptureHandlerAsync(points.GroupId, points.GroupPath);

        // Act
        await handler(new MqttReceivedMessage($"{points.GroupPath}/Temperature", payload));

        // Assert
        using (var assertContext = CreateTestContext())
        {
            Assert.False(await assertContext.Set<DataPoint>()
                .AnyAsync(p => p.ParentId == points.GroupId && p.ScalarValue != null));
        }
    }

    [Fact]
    public async Task SubscribedMessage_ForUnknownPoint_LeavesPointsUntouched()
    {
        // Arrange
        var points = await ArrangePointsAsync();
        var handler = await SubscribeAndCaptureHandlerAsync(points.GroupId, points.GroupPath);

        // Act
        await handler(new MqttReceivedMessage($"{points.GroupPath}/Unknown", """{"value": 23.5}"""));

        // Assert - no point was updated or created
        using (var assertContext = CreateTestContext())
        {
            var groupPoints = await assertContext.Set<DataPoint>().AsNoTracking().Where(p => p.ParentId == points.GroupId).ToListAsync();
            Assert.Equal(2, groupPoints.Count);
            Assert.All(groupPoints, p => Assert.Null(p.ScalarValue));
        }
    }

    /// <summary>
    /// Creates the group tree used by the message tests: a group with the direct points "Temperature"
    /// and "Pressure", and a child group with its own "Temperature".
    /// </summary>
    private async Task<(int GroupId, string GroupPath, int TemperatureId, int PressureId, int NestedTemperatureId)> ArrangePointsAsync()
    {
        string rootName = NewRootName();
        using var context = CreateTestContext();
        var root = new PointGroup { Name = rootName };
        var child = new PointGroup { Name = "Child", Parent = root };
        var grandChild = new PointGroup { Name = "GrandChild", Parent = child };
        var temperature = new DataPoint { Name = "Temperature", Parent = child };
        var pressure = new DataPoint { Name = "Pressure", Parent = child };
        var nestedTemperature = new DataPoint { Name = "Temperature", Parent = grandChild };
        context.AddRange(root, child, grandChild, temperature, pressure, nestedTemperature);
        await context.SaveChangesAsync();
        return (child.Id, $"{rootName}/Child", temperature.Id, pressure.Id, nestedTemperature.Id);
    }

    /// <summary>
    /// Subscribes the group through a mocked MQTT client service and returns the message handler it registered.
    /// The service and its DbContext are disposed afterwards, like the request that resolved them,
    /// to prove the handler doesn't depend on them.
    /// </summary>
    private async Task<Func<MqttReceivedMessage, Task>> SubscribeAndCaptureHandlerAsync(int groupId, string groupPath)
    {
        Func<MqttReceivedMessage, Task> handler = null;
        var mqttClients = new Mock<IMqttClientService>();
        mqttClients.Setup(m => m.SubscribeOnAllConnectionsAsync($"{groupPath}/+", It.IsAny<Func<MqttReceivedMessage, Task>>()))
                   .Callback<string, Func<MqttReceivedMessage, Task>>((_, captured) => handler = captured)
                   .ReturnsAsync(Array.Empty<string>());

        using (var context = CreateTestContext())
        {
            var service = new PointGroupService(context, _mockLogger.Object, mqttClients.Object, CreateScopeFactory());
            await service.SubscribeAsync(groupId);
        }

        Assert.NotNull(handler);
        return handler;
    }
}

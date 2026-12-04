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
using System.Text.Json;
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

    #region ApplyTemplateAsync

    /// <summary>
    /// A sample template definition: the root (whose "name" is ignored on apply, the applied group
    /// takes its name from the request) with one direct point and one "hvac" child group, which itself
    /// has one point and one "chiller" child group with one point.
    /// </summary>
    private const string SampleTemplateDefinition = """
        {
          "name": "ignoredRootName",
          "description": "A facility monitoring subtree",
          "points": [ { "name": "uptime" } ],
          "groups": [
            {
              "name": "hvac",
              "points": [ { "name": "power", "description": "HVAC power in kW" } ],
              "groups": [ { "name": "chiller", "points": [ { "name": "supplyTemp" } ] } ]
            }
          ]
        }
        """;

    /// <summary>
    /// The whole template subtree - root group plus nested groups and points at every level - is
    /// materialized under the parent group, named by the request (not by the template's root name).
    /// </summary>
    [Fact]
    public async Task ApplyTemplateAsync_CreatesSubtreeUnderParent()
    {
        // Arrange
        int parentId = await ArrangeParentWithChildrenAsync();
        int templateId = await ArrangeTemplateAsync(SampleTemplateDefinition);

        // Act
        List<PointGroup> createdRoots;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            createdRoots = await service.ApplyTemplateAsync(templateId, parentId, "Site");
        }

        // Assert - the returned tree
        var root = Assert.Single(createdRoots);
        Assert.Equal("Site", root.Name);
        Assert.Equal("A facility monitoring subtree", root.Description);
        Assert.Equal(parentId, root.ParentId);
        Assert.Equal("uptime", Assert.Single(root.DataPoints).Name);

        var hvac = Assert.Single(root.Children);
        Assert.Equal("hvac", hvac.Name);
        Assert.Equal("power", Assert.Single(hvac.DataPoints).Name);

        var chiller = Assert.Single(hvac.Children);
        Assert.Equal("chiller", chiller.Name);
        Assert.Equal("supplyTemp", Assert.Single(chiller.DataPoints).Name);

        // Assert - persisted: foreign keys wired, descriptions copied, values left null
        using (var assertContext = CreateTestContext())
        {
            var persistedRoot = await assertContext.Set<PointGroup>()
                .AsNoTracking()
                .Include(g => g.Children).ThenInclude(c => c.DataPoints)
                .Include(g => g.Children).ThenInclude(c => c.Children)
                .Include(g => g.DataPoints)
                .SingleAsync(g => g.Id == root.Id);

            Assert.Equal(parentId, persistedRoot.ParentId);

            var persistedUptime = Assert.Single(persistedRoot.DataPoints);
            Assert.Equal("uptime", persistedUptime.Name);
            Assert.Equal(persistedRoot.Id, persistedUptime.ParentId);
            Assert.Null(persistedUptime.ScalarValue);    // a template defines structure, not values

            var persistedHvac = Assert.Single(persistedRoot.Children);
            Assert.Equal(persistedRoot.Id, persistedHvac.ParentId);

            var persistedPower = Assert.Single(persistedHvac.DataPoints);
            Assert.Equal("power", persistedPower.Name);
            Assert.Equal("HVAC power in kW", persistedPower.Description);
            Assert.Equal(persistedHvac.Id, persistedPower.ParentId);

            var persistedChiller = Assert.Single(persistedHvac.Children);
            Assert.Equal(persistedHvac.Id, persistedChiller.ParentId);
        }
    }

    /// <summary>
    /// With number = 1, a name conflicting with an existing child group gets the first free " (k)"
    /// postfix, so the same template can be applied repeatedly.
    /// </summary>
    [Fact]
    public async Task ApplyTemplateAsync_WithConflictingName_AppendsPostfix()
    {
        // Arrange - the parent already has a child named "Site"
        int parentId = await ArrangeParentWithChildrenAsync("Site");
        int templateId = await ArrangeTemplateAsync(SampleTemplateDefinition);

        // Act & Assert - each apply takes the next free postfix
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            Assert.Equal("Site (1)", Assert.Single(await service.ApplyTemplateAsync(templateId, parentId, "Site")).Name);
        }

        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            Assert.Equal("Site (2)", Assert.Single(await service.ApplyTemplateAsync(templateId, parentId, "Site")).Name);
        }
    }

    /// <summary>
    /// With number > 1, that many instances are created, named "name 1" ... "name n",
    /// each with the full template subtree.
    /// </summary>
    [Fact]
    public async Task ApplyTemplateAsync_WithNumber_CreatesNumberedInstances()
    {
        // Arrange
        int parentId = await ArrangeParentWithChildrenAsync();
        int templateId = await ArrangeTemplateAsync(SampleTemplateDefinition);

        // Act
        List<PointGroup> createdRoots;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            createdRoots = await service.ApplyTemplateAsync(templateId, parentId, "Chiller", 3);
        }

        // Assert - one full subtree per instance
        Assert.Equal(new[] { "Chiller 1", "Chiller 2", "Chiller 3" }, createdRoots.Select(r => r.Name));
        Assert.All(createdRoots, r =>
        {
            Assert.Equal(parentId, r.ParentId);
            var hvac = Assert.Single(r.Children);
            Assert.Single(hvac.DataPoints);
            Assert.Single(Assert.Single(hvac.Children).DataPoints);
        });

        // Assert - persisted: 3 instances x 3 points (uptime, power, supplyTemp) = 9 points
        using (var assertContext = CreateTestContext())
        {
            var subtreeGroupIds = createdRoots
                .SelectMany(r => new[] { r.Id, r.Children[0].Id, r.Children[0].Children[0].Id })
                .ToList();
            Assert.Equal(9, await assertContext.Set<DataPoint>().CountAsync(p => subtreeGroupIds.Contains(p.ParentId)));
        }
    }

    /// <summary>
    /// With number > 1, only the instance whose generated name conflicts gets the " (k)" postfix.
    /// </summary>
    [Fact]
    public async Task ApplyTemplateAsync_WithNumber_AndConflict_PostfixesOnlyConflictingInstance()
    {
        // Arrange - the parent already has a child named "Chiller 2"
        int parentId = await ArrangeParentWithChildrenAsync("Chiller 2");
        int templateId = await ArrangeTemplateAsync(SampleTemplateDefinition);

        // Act
        List<PointGroup> createdRoots;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            createdRoots = await service.ApplyTemplateAsync(templateId, parentId, "Chiller", 3);
        }

        // Assert
        Assert.Equal(new[] { "Chiller 1", "Chiller 2 (1)", "Chiller 3" }, createdRoots.Select(r => r.Name));
    }

    [Fact]
    public async Task ApplyTemplateAsync_UnknownTemplate_ReturnsNull()
    {
        // Arrange
        int parentId = await ArrangeParentWithChildrenAsync();

        // Act & Assert
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        Assert.Null(await service.ApplyTemplateAsync(-1, parentId, "Site"));
    }

    [Fact]
    public async Task ApplyTemplateAsync_UnknownParent_Throws()
    {
        // Arrange
        int templateId = await ArrangeTemplateAsync(SampleTemplateDefinition);

        // Act & Assert
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ApplyTemplateAsync(templateId, -1, "Site"));
        Assert.Contains("Parent not found", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task ApplyTemplateAsync_WithoutName_Throws(string name)
    {
        // The name and number checks run before any database access, so no template is needed
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ApplyTemplateAsync(1, 1, name));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ApplyTemplateAsync_WithNumberLessThanOne_Throws(int number)
    {
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ApplyTemplateAsync(1, 1, "Site", number));
    }

    [Theory]
    [InlineData("""{ "groups": [ { "name": "" } ] }""")]                                  // nested group without a name
    [InlineData("""{ "groups": [ { "name": "a" }, { "name": "a" } ] }""")]                // duplicate group names
    [InlineData("""{ "points": [ { "name": "a" }, { "name": "a" } ] }""")]                // duplicate point names
    [InlineData("""{ "points": [ { "name": "a" } ], "groups": [ { "name": "a" } ] }""")]  // point name collides with child group name
    [InlineData("""{ "points": [ { "description": "nameless" } ] }""")]                   // point without a name
    [InlineData("""[1, 2, 3]""")]                                                          // not an object
    [InlineData("""null""")]                                                               // jsonb null
    public async Task ApplyTemplateAsync_WithInvalidDefinition_Throws(string definitionJson)
    {
        // Arrange
        int parentId = await ArrangeParentWithChildrenAsync();
        int templateId = await ArrangeTemplateAsync(definitionJson);

        // Act & Assert
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyTemplateAsync(templateId, parentId, "Site"));
    }

    #endregion

    /// <summary>
    /// Creates a root group with the given child group names and returns the root's ID.
    /// </summary>
    private async Task<int> ArrangeParentWithChildrenAsync(params string[] childNames)
    {
        using var context = CreateTestContext();
        var parent = new PointGroup { Name = NewRootName() };
        foreach (var childName in childNames)
            parent.Children.Add(new PointGroup { Name = childName });
        context.Add(parent);
        await context.SaveChangesAsync();
        return parent.Id;
    }

    /// <summary>
    /// Inserts a point group template with the given definition jsonb and returns its ID.
    /// </summary>
    private async Task<int> ArrangeTemplateAsync(string definitionJson)
    {
        using var context = CreateTestContext();
        var template = new PointGroupTemplate
        {
            Name = $"Template_{Guid.NewGuid().ToString("N")[..6]}",
            Definition = JsonDocument.Parse(definitionJson)
        };
        context.Add(template);
        await context.SaveChangesAsync();
        return template.Id;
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

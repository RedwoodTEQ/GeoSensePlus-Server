namespace GeoSensePlus.Core.UnitTest.Services;

using GeoSensePlus.Core.Services;
using GeoSensePlus.Data.DatabaseModels.Messaging;
using GeoSensePlus.Data.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

public class PointGroupTemplateServiceTests
{
    ITestOutputHelper _output;

    private readonly Mock<ILogger<PointGroupTemplateService>> _mockLogger;

    public PointGroupTemplateServiceTests(ITestOutputHelper output)
    {
        _output = output;
        _mockLogger = new Mock<ILogger<PointGroupTemplateService>>();
    }

    private ApplicationDbContext CreateTestContext()
    {
        return ApplicationDbContext.CreateTestContext();
    }

    private PointGroupTemplateService CreateService(ApplicationDbContext context)
    {
        return new PointGroupTemplateService(context, _mockLogger.Object);
    }

    private static string NewTemplateName()
    {
        return $"Template_{Guid.NewGuid().ToString("N")[..6]}";
    }

    /// <summary>
    /// A valid definition: the root with one direct point and one "hvac" child group,
    /// which itself has one point and one "chiller" child group with one point.
    /// Asserted structurally (not by raw text): PostgreSQL jsonb normalizes key order and whitespace.
    /// </summary>
    private const string SampleDefinition = """
        {
          "description": "A facility monitoring subtree",
          "points": [ { "name": "uptime" } ],
          "groups": [
            {
              "name": "hvac",
              "points": [ { "name": "power" } ],
              "groups": [ { "name": "chiller", "points": [ { "name": "supplyTemp" } ] } ]
            }
          ]
        }
        """;

    [Fact]
    public async Task CreateTemplateAsync_CreatesTemplate()
    {
        // Arrange
        string name = NewTemplateName();

        // Act
        PointGroupTemplate template;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            template = await service.CreateTemplateAsync(name, "Facility monitoring", JsonDocument.Parse(SampleDefinition));
        }

        // Assert - the returned template
        Assert.True(template.Id > 0);
        Assert.Equal(name, template.Name);

        // Assert - persisted, definition round-tripped as jsonb
        using (var assertContext = CreateTestContext())
        {
            var persisted = await assertContext.Set<PointGroupTemplate>().AsNoTracking().SingleAsync(t => t.Id == template.Id);
            Assert.Equal(name, persisted.Name);
            Assert.Equal("Facility monitoring", persisted.Description);

            var definition = persisted.Definition.RootElement;
            Assert.Equal("A facility monitoring subtree", definition.GetProperty("description").GetString());
            Assert.Equal("uptime", definition.GetProperty("points")[0].GetProperty("name").GetString());

            var hvac = definition.GetProperty("groups")[0];
            Assert.Equal("hvac", hvac.GetProperty("name").GetString());
            Assert.Equal("chiller", hvac.GetProperty("groups")[0].GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task CreateTemplateAsync_WithoutDescription_DefaultsToEmpty()
    {
        // Arrange
        string name = NewTemplateName();

        // Act
        PointGroupTemplate template;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            template = await service.CreateTemplateAsync(name, definition: JsonDocument.Parse(SampleDefinition));
        }

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var persisted = await assertContext.Set<PointGroupTemplate>().AsNoTracking().SingleAsync(t => t.Id == template.Id);
            Assert.Equal(string.Empty, persisted.Description);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task CreateTemplateAsync_WithoutName_Throws(string name)
    {
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateTemplateAsync(name, definition: JsonDocument.Parse(SampleDefinition)));
    }

    [Fact]
    public async Task CreateTemplateAsync_WithoutDefinition_Throws()
    {
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateTemplateAsync(NewTemplateName()));
    }

    [Theory]
    [InlineData("""{ "groups": [ { "name": "" } ] }""")]                                  // nested group without a name
    [InlineData("""{ "groups": [ { "name": "a" }, { "name": "a" } ] }""")]                // duplicate group names
    [InlineData("""{ "points": [ { "name": "a" }, { "name": "a" } ] }""")]                // duplicate point names
    [InlineData("""{ "points": [ { "name": "a" } ], "groups": [ { "name": "a" } ] }""")]  // point name collides with child group name
    [InlineData("""{ "points": [ { "description": "nameless" } ] }""")]                   // point without a name
    [InlineData("""[1, 2, 3]""")]                                                          // not an object
    [InlineData("""null""")]                                                               // jsonb null
    public async Task CreateTemplateAsync_WithInvalidDefinition_Throws(string definitionJson)
    {
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateTemplateAsync(NewTemplateName(), definition: JsonDocument.Parse(definitionJson)));
    }

    [Fact]
    public async Task GetAllTemplatesAsync_ReturnsCreatedTemplate()
    {
        // Arrange
        string name = NewTemplateName();
        int templateId;
        using (var arrangeContext = CreateTestContext())
        {
            var service = CreateService(arrangeContext);
            templateId = (await service.CreateTemplateAsync(name, definition: JsonDocument.Parse(SampleDefinition))).Id;
        }

        // Act & Assert - the shared test DB may contain templates from other tests, so use "contains" assertions
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            var template = (await service.GetAllTemplatesAsync()).SingleOrDefault(t => t.Id == templateId);
            Assert.NotNull(template);
            Assert.Equal(name, template.Name);
        }
    }

    [Fact]
    public async Task GetTemplateByIdAsync_ReturnsTemplateWithDefinition()
    {
        // Arrange
        string name = NewTemplateName();
        int templateId;
        using (var arrangeContext = CreateTestContext())
        {
            var service = CreateService(arrangeContext);
            templateId = (await service.CreateTemplateAsync(name, definition: JsonDocument.Parse(SampleDefinition))).Id;
        }

        // Act & Assert
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            var template = await service.GetTemplateByIdAsync(templateId);
            Assert.NotNull(template);
            Assert.Equal(name, template.Name);
            Assert.Equal("hvac", template.Definition.RootElement.GetProperty("groups")[0].GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task GetTemplateByIdAsync_UnknownId_ReturnsNull()
    {
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        Assert.Null(await service.GetTemplateByIdAsync(-1));
    }

    [Fact]
    public async Task UpdateTemplateAsync_UpdatesOnlyProvidedFields()
    {
        // Arrange
        string name = NewTemplateName();
        int templateId;
        using (var arrangeContext = CreateTestContext())
        {
            var service = CreateService(arrangeContext);
            templateId = (await service.CreateTemplateAsync(name, "old description", JsonDocument.Parse(SampleDefinition))).Id;
        }

        // Act - update name and description only; the definition stays
        string newName = NewTemplateName();
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            var updated = await service.UpdateTemplateAsync(templateId, name: newName, description: "new description");
            Assert.Equal(newName, updated.Name);
        }

        // Assert - persisted: new values, definition untouched
        using (var assertContext = CreateTestContext())
        {
            var persisted = await assertContext.Set<PointGroupTemplate>().AsNoTracking().SingleAsync(t => t.Id == templateId);
            Assert.Equal(newName, persisted.Name);
            Assert.Equal("new description", persisted.Description);
            Assert.Equal("hvac", persisted.Definition.RootElement.GetProperty("groups")[0].GetProperty("name").GetString());
        }

        // Act - update the definition only; name and description stay
        var otherDefinition = JsonDocument.Parse("""{ "points": [ { "name": "totalLoad" } ] }""");
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            await service.UpdateTemplateAsync(templateId, definition: otherDefinition);
        }

        // Assert
        using (var assertContext = CreateTestContext())
        {
            var persisted = await assertContext.Set<PointGroupTemplate>().AsNoTracking().SingleAsync(t => t.Id == templateId);
            Assert.Equal(newName, persisted.Name);
            Assert.Equal("new description", persisted.Description);
            Assert.Equal("totalLoad", persisted.Definition.RootElement.GetProperty("points")[0].GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task UpdateTemplateAsync_UnknownId_ReturnsNull()
    {
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        Assert.Null(await service.UpdateTemplateAsync(-1, name: NewTemplateName()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task UpdateTemplateAsync_WithEmptyName_Throws(string name)
    {
        // Arrange
        int templateId;
        using (var arrangeContext = CreateTestContext())
        {
            var service = CreateService(arrangeContext);
            templateId = (await service.CreateTemplateAsync(NewTemplateName(), definition: JsonDocument.Parse(SampleDefinition))).Id;
        }

        // Act & Assert
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateTemplateAsync(templateId, name: name));
        }
    }

    [Theory]
    [InlineData("""{ "groups": [ { "name": "" } ] }""")]
    [InlineData("""{ "points": [ { "name": "a" }, { "name": "a" } ] }""")]
    public async Task UpdateTemplateAsync_WithInvalidDefinition_Throws(string definitionJson)
    {
        // Arrange
        int templateId;
        using (var arrangeContext = CreateTestContext())
        {
            var service = CreateService(arrangeContext);
            templateId = (await service.CreateTemplateAsync(NewTemplateName(), definition: JsonDocument.Parse(SampleDefinition))).Id;
        }

        // Act & Assert
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.UpdateTemplateAsync(templateId, definition: JsonDocument.Parse(definitionJson)));
        }
    }

    [Fact]
    public async Task RemoveTemplateAsync_DeletesTemplate()
    {
        // Arrange
        int templateId;
        using (var arrangeContext = CreateTestContext())
        {
            var service = CreateService(arrangeContext);
            templateId = (await service.CreateTemplateAsync(NewTemplateName(), definition: JsonDocument.Parse(SampleDefinition))).Id;
        }

        // Act
        bool removed;
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            removed = await service.RemoveTemplateAsync(templateId);
        }

        // Assert - the row is physically gone, and a second remove reports not found
        Assert.True(removed);
        using (var assertContext = CreateTestContext())
        {
            Assert.False(await assertContext.Set<PointGroupTemplate>().AnyAsync(t => t.Id == templateId));
        }
        using (var actContext = CreateTestContext())
        {
            var service = CreateService(actContext);
            Assert.False(await service.RemoveTemplateAsync(templateId));
        }
    }

    [Fact]
    public async Task RemoveTemplateAsync_UnknownId_ReturnsFalse()
    {
        using var actContext = CreateTestContext();
        var service = CreateService(actContext);
        Assert.False(await service.RemoveTemplateAsync(-1));
    }
}

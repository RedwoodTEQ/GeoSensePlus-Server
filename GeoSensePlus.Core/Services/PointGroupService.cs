using GeoSensePlus.Data.DatabaseModels.Messaging;
using GeoSensePlus.Data.DbContexts;
using GeoSensePlus.Mqtt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace GeoSensePlus.Core.Services;

/// <summary>
/// Result of <see cref="IPointGroupService.SubscribeAsync"/>.
/// </summary>
/// <param name="Topic">The subscribed topic filter: the group's path followed by "/+".</param>
/// <param name="OutboundClientIds">Client ids of the MQTT connections the topic was subscribed on when subscribing.
/// Connections established later subscribe it as well.</param>
public record PointGroupSubscription(string Topic, IReadOnlyList<string> OutboundClientIds);

public interface IPointGroupService
{
    Task<PointGroup> AddGroupAsync(string name, int? parentId = null);
    /// <summary>
    /// Applies a point group template to a parent group: materializes the template's root node
    /// (with all its child groups and data points) as child group(s) under the parent group.
    /// The root group's name comes from <paramref name="name"/>, not from the template.
    /// </summary>
    /// <param name="templateId">ID of the template to apply</param>
    /// <param name="parentId">ID of the parent group to add the generated group(s) under</param>
    /// <param name="name">
    /// Name of the generated root group: with number = 1 the group is named accordingly (a " (k)"
    /// postfix is appended when it conflicts with an existing child group); with number &gt; 1 that many
    /// groups are created, named "name 1", "name 2", ... (same postfix rule per instance)
    /// </param>
    /// <param name="number">How many instances of the template to generate, 1 by default</param>
    /// <returns>The created root groups (with nested Children populated), or null if the template was not found</returns>
    /// <exception cref="ArgumentException">Thrown if name is empty, number is less than 1, or the parent group doesn't exist</exception>
    /// <exception cref="InvalidOperationException">Thrown if the template definition is invalid</exception>
    Task<List<PointGroup>> ApplyTemplateAsync(int templateId, int parentId, string name, int number = 1);
    Task<PointGroup> FindGroupByPathAsync(string path);
    Task<string> GetFullPathOfGroupAsync(int groupId);
    /// <summary>
    /// Gets a nested tree structure starting from rootId, or all trees (forest) when rootId is null.
    /// Data points are not included.
    /// </summary>
    Task<List<PointGroup>> GetNestedTreeAsync(int? rootId = null);
    Task<bool> MoveGroupAsync(int groupId, int? newParentId);
    Task<bool> RemoveGroupAsync(int id, bool deleteWithChildren = false, bool cascade = true);
    /// <summary>
    /// Subscribes the group's path followed by "/+" as an MQTT topic filter on all MQTT client connections,
    /// the current ones and every one connected later. Each message on the group's path followed by
    /// "/" and a point name updates the value of the group's direct point with that name.
    /// </summary>
    /// <param name="groupId">ID of the group</param>
    /// <returns>The subscription, or null if the group was not found</returns>
    Task<PointGroupSubscription> SubscribeAsync(int groupId);
}

public class PointGroupService : IPointGroupService
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<PointGroupService> _logger;
    private readonly IMqttClientService _mqttClients;
    private readonly IServiceScopeFactory _scopeFactory;

    public PointGroupService(ApplicationDbContext context, ILogger<PointGroupService> logger, IMqttClientService mqttClients, IServiceScopeFactory scopeFactory)
    {
        _context = context;
        _logger = logger;
        _mqttClients = mqttClients;
        _scopeFactory = scopeFactory;
    }

    /// <summary>
    /// Creates a new point group with optional parent group
    /// </summary>
    /// <param name="name">Name of the new group</param>
    /// <param name="parentId">Optional parent group ID</param>
    /// <returns>The created PointGroup</returns>
    /// <exception cref="ArgumentException">Thrown if parent group doesn't exist</exception>
    private async Task<bool> GroupNameExistsAsync(string name, int? parentId)
    {
        return await _context.Set<PointGroup>()
            .AnyAsync(g => g.Name == name && g.ParentId == parentId && !g.IsDeleted);
    }


    public async Task<PointGroup> AddGroupAsync(string name, int? parentId = null)
    {
        if (parentId.HasValue && !await _context.Set<PointGroup>().AnyAsync(g => g.Id == parentId))
            throw new ArgumentException("Parent not found");

        if (await GroupNameExistsAsync(name, parentId))
            throw new InvalidOperationException($"A group with name '{name}' already exists under this parent");

        var group = new PointGroup { Name = name, ParentId = parentId };
        _context.Set<PointGroup>().Add(group);
        await _context.SaveChangesAsync();
        return group;
    }

    /// <inheritdoc cref="IPointGroupService.ApplyTemplateAsync"/>
    public async Task<List<PointGroup>> ApplyTemplateAsync(int templateId, int parentId, string name, int number = 1)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name is required", nameof(name));

        if (number < 1)
            throw new ArgumentException("Number must be at least 1", nameof(number));

        var template = await _context.Set<PointGroupTemplate>().FindAsync(templateId);
        if (template == null)
            return null;

        var rootTemplate = TemplateGroup.Parse(template.Definition);

        if (!await _context.Set<PointGroup>().AnyAsync(g => g.Id == parentId))
            throw new ArgumentException("Parent not found");

        /**
         * Name conflicts with existing child groups are resolved by postfixes instead of failures,
         * so a template can be applied repeatedly:
         * - number == 1: "name", then "name (1)", "name (2)", ... while taken
         * - number > 1:  "name 1", "name 2", ..., with the same " (k)" postfix rule per instance
         */
        var existingNames = (await _context.Set<PointGroup>()
            .Where(g => g.ParentId == parentId && !g.IsDeleted)
            .Select(g => g.Name)
            .ToListAsync())
            .ToHashSet();

        string UniqueName(string baseName)
        {
            if (existingNames.Add(baseName))    // HashSet.Add returns false when the name was already there
                return baseName;

            for (var k = 1; ; k++)
            {
                var candidate = $"{baseName} ({k})";
                if (existingNames.Add(candidate))
                    return candidate;
            }
        }

        var createdRoots = new List<PointGroup>(number);
        for (var i = 1; i <= number; i++)
        {
            var baseName = number == 1 ? name : $"{name} {i}";
            var rootGroup = Materialize(rootTemplate, UniqueName(baseName), parentId);
            _context.Set<PointGroup>().Add(rootGroup);
            createdRoots.Add(rootGroup);
        }

        await _context.SaveChangesAsync();
        return createdRoots;
    }

    /// <summary>
    /// Builds the group (and its whole subtree of child groups and data points) described by a template
    /// node, unattached. Relationships below the root are wired through navigation properties only:
    /// EF Core fixes up the foreign keys when the tree is inserted by SaveChangesAsync.
    /// </summary>
    private static PointGroup Materialize(TemplateGroup node, string name, int? parentId = null)
    {
        var group = new PointGroup { Name = name, Description = node.Description, ParentId = parentId };

        foreach (var point in node.Points)
            group.DataPoints.Add(new DataPoint { Name = point.Name, Description = point.Description });

        foreach (var child in node.Groups)
            group.Children.Add(Materialize(child, child.Name!));

        return group;
    }

    /// <summary>
    /// Removes a point group and optionally its children
    /// </summary>
    /// <param name="id">ID of group to remove</param>
    /// <param name="deleteWithChildren">If true, removes child groups recursively</param>
    /// <param name="cascade">Defaults to true: physically deletes records. If false, soft-deletes by setting IsDeleted (reserved for future use, not the default)</param>
    /// <returns>True if group was found and removed</returns>
    /// <exception cref="InvalidOperationException">Thrown if group has children but deleteWithChildren=false</exception>
    public async Task<bool> RemoveGroupAsync(int id, bool deleteWithChildren = false, bool cascade = true)
    {
        var group = await _context.Set<PointGroup>()
            .Include(g => g.Children)
            .FirstOrDefaultAsync(g => g.Id == id);

        if (group == null)
            return false;

        if (group.Children.Any() && !deleteWithChildren)
            throw new InvalidOperationException("Group has children. Set deleteWithChildren = true to remove.");

        if (deleteWithChildren)
        {
            var subtree = await GetAllChildGroupsFlatAsync(id);

            if (cascade)
            {
                _context.Set<PointGroup>().RemoveRange(subtree);
            }
            else
            {
                foreach (var g in subtree)
                    g.IsDeleted = true;
            }
        }
        else
        {
            if (cascade)
                _context.Set<PointGroup>().Remove(group);
            else
                group.IsDeleted = true;
        }

        await _context.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Moves a group to be under a new parent group
    /// </summary>
    /// <param name="groupId">ID of group to move</param>
    /// <param name="newParentId">ID of new parent group (null for root)</param>
    /// <returns>True if group was found and moved</returns>
    /// <exception cref="ArgumentException">Thrown if trying to move under itself</exception>
    /// <exception cref="InvalidOperationException">Thrown if trying to move under descendant</exception>
    public async Task<bool> MoveGroupAsync(int groupId, int? newParentId)
    {
        var group = await _context.Set<PointGroup>().FindAsync(groupId);
        if (group == null) return false;

        if (newParentId == group.Id)
            throw new ArgumentException("Cannot move under itself.");

        if (newParentId.HasValue)
        {
            var subtree = await GetAllChildGroupsFlatAsync(groupId);
            if (subtree.Any(g => g.Id == newParentId))
                throw new InvalidOperationException("Cannot move under its descendant.");
        }

        group.ParentId = newParentId;
        await _context.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Gets the full path of a group as a string (e.g. "Root/Child/Grandchild")
    /// </summary>
    /// <param name="groupId">ID of group to get path for</param>
    /// <returns>Full path string or null if group not found</returns>
    public async Task<string> GetFullPathOfGroupAsync(int groupId)
    {
        /**
         * See comment in <see cref="GetAllChildGroupsFlatAsync(int?)"/>
         */
        var sql = @"
            WITH RECURSIVE path_to_root AS (
                SELECT id, name, parent_id FROM messaging.point_group WHERE id = {0}
                UNION ALL
                SELECT g.id, g.name, g.parent_id
                FROM messaging.point_group g
                INNER JOIN path_to_root pt ON pt.parent_id = g.id
            )
            SELECT name FROM path_to_root
        ";

        var names = await _context.Database.SqlQueryRaw<string>(sql, groupId).ToListAsync();
        if (!names.Any()) return null;

        names.Reverse();
        return string.Join('/', names);
    }

    /// <summary>
    /// Gets all groups in a subtree (flat list) starting from rootId, or all groups when rootId is null
    /// </summary>
    /// <param name="rootId">ID of root group, or null to load all groups</param>
    /// <returns>List of all groups in subtree including root</returns>
    private async Task<List<PointGroup>> GetAllChildGroupsFlatAsync(int? rootId)
    {
        /**
         * NOTE 1: Don't add ';' at the end of SQL queries in FromSqlRaw, otherwise when used with Include(),
         * it will throw an exception.
         *
         * NOTE 2: Reason of using "SELECT *" in the SQL statement:
         * When EF Core composes over Set<PointGroup>().FromSqlRaw it projects every column of entity PointGroup,
         * and any missing column surfaces as a Postgres 42703 "column does not exist" error at query time.
         *
         * That is different from Database.SqlQueryRaw<string> in method <see cref="GetFullPathOfGroupAsync(int)"/>,
         * which is a raw SQL query that returns a single column of type string, and EF Core does not project any
         * columns of an entity.
         *
         * _todo: CTE may need to have a maximum recursion depth limit to avoid infinite loops in case of circular references. Postgres has a default limit of 100, but it can be changed with "SET max_recursion_depth = N;".
         */
        var sql = @"
            WITH RECURSIVE group_tree AS (
                SELECT * FROM messaging.point_group WHERE id = {0}
                UNION ALL
                SELECT g.*
                FROM messaging.point_group g
                INNER JOIN group_tree gt ON g.parent_id = gt.id
            )
            SELECT * FROM group_tree
        ";

        /**
         * NOTE 3: When rootId is null (load all groups), the recursive CTE is unnecessary - a plain
         * Set<PointGroup>() query is used instead, since the tree is assembled in memory anyway.
         */
        var groupQuery = rootId.HasValue
            ? _context.Set<PointGroup>().FromSqlRaw(sql, rootId.Value)
            : _context.Set<PointGroup>();

        return await groupQuery.ToListAsync();
    }

    /// <summary>
    /// Gets a nested tree structure starting from rootId, or all trees (forest) when rootId is null.
    /// Data points are not included; points are managed separately via <see cref="IDataPointService"/>.
    /// </summary>
    /// <param name="rootId">ID of root group, or null to return all root groups</param>
    /// <returns>List of root groups with Children populated</returns>
    public async Task<List<PointGroup>> GetNestedTreeAsync(int? rootId = null)
    {
        var flat = await GetAllChildGroupsFlatAsync(rootId);
        var dict = flat.ToDictionary(g => g.Id);

        foreach (var group in flat)
        {
            group.Children = new List<PointGroup>();
        }

        foreach (var group in flat)
        {
            if (group.ParentId.HasValue && dict.TryGetValue(group.ParentId.Value, out var parent))
            {
                parent.Children.Add(group);
            }
        }

        return flat.Where(g => g.Id == rootId || g.ParentId == null).ToList();
    }

    /// <summary>
    /// Finds a group by its full path (e.g. "Root/Child/Grandchild")
    /// </summary>
    /// <param name="path">Full path to group</param>
    /// <returns>Found group or null</returns>
    public async Task<PointGroup> FindGroupByPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return null;

        PointGroup current = null;

        foreach (var name in segments)
        {
            current = await _context.Set<PointGroup>()
                .Where(g => g.Name == name && g.ParentId == (current == null ? null : current.Id))
                .FirstOrDefaultAsync();

            if (current == null)
                return null;
        }

        return current;
    }

    public async Task<PointGroupSubscription> SubscribeAsync(int groupId)
    {
        var path = await GetFullPathOfGroupAsync(groupId);
        if (path == null)
            return null;

        var topic = $"{path}/+";

        /**
         * The message handler outlives this service. The service is transient and its DbContext dies with
         * the request that resolved it, so the handler must not capture "this": it is a static method that
         * only receives long-lived dependencies and opens a new DI scope per message.
         */
        var scopeFactory = _scopeFactory;
        var logger = _logger;
        var outboundClientIds = await _mqttClients.SubscribeOnAllConnectionsAsync(topic,
            message => HandleMqttMessageAsync(scopeFactory, logger, groupId, message));

        return new PointGroupSubscription(topic, outboundClientIds);
    }

    /// <summary>
    /// Sets the value of the group's direct point named by the last topic level to the numeric "value"
    /// field of the JSON payload. Messages that can't be used are logged and skipped: this runs on the
    /// receive loop of an MQTT connection, so it must never throw.
    /// </summary>
    private static async Task HandleMqttMessageAsync(IServiceScopeFactory scopeFactory, ILogger logger, int groupId, MqttReceivedMessage message)
    {
        try
        {
            // the subscribed topic filter ends with "/+", so the last level is the point name
            var pointName = message.Topic[(message.Topic.LastIndexOf('/') + 1)..];

            if (!TryReadValue(message.Payload, out var value))
            {
                logger.LogWarning("Ignored MQTT message on topic '{Topic}': the payload has no numeric 'value' field", message.Topic);
                return;
            }

            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            /**
             * ExecuteUpdateAsync bypasses SaveChanges, so UpdatedAt must be written here -
             * ApplicationDbContext.PopulateTimestamps() is not involved.
             */
            var updated = await context.Set<DataPoint>()
                .Where(p => p.ParentId == groupId && p.Name == pointName)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.ScalarValue, value)
                                           .SetProperty(p => p.UpdatedAt, DateTimeOffset.UtcNow));

            if (updated == 0)
                logger.LogWarning("Ignored MQTT message on topic '{Topic}': group {GroupId} has no direct point named '{PointName}'", message.Topic, groupId, pointName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to process MQTT message on topic '{Topic}'", message.Topic);
        }
    }

    /// <summary>
    /// Reads the "value" field of a JSON object payload, which must be a number or a string holding a number.
    /// </summary>
    private static bool TryReadValue(string payload, out double value)
    {
        value = 0;

        if (string.IsNullOrEmpty(payload))
            return false;

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("value", out var element))
                return false;

            return element.ValueKind switch
            {
                JsonValueKind.Number => element.TryGetDouble(out value),
                JsonValueKind.String => double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
                _ => false
            };
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace GeoSensePlus.Data.DatabaseModels.Messaging;

public class PointGroupTemplateEntity : BaseEntity<int>
{
    [Column("definition")]
    public JsonDocument Definition { get; set; } = JsonDocument.Parse("{}");
}

/// <summary>
/// A reusable blueprint of a point group subtree. The jsonb <see cref="Definition"/> document is the
/// root group node of the template: when the template is applied to a parent group, the root node is
/// materialized as a single new child group under it (named by the apply request, not by the template),
/// together with all its child groups and data points.
/// </summary>
[Table("point_group_template", Schema = SchemaNames.messaging)]
public class PointGroupTemplate : PointGroupTemplateEntity
{
}

public class PointGroupTemplateConfiguration : BaseEntityConfiguration<PointGroupTemplate, int>
{
    public override void Configure(EntityTypeBuilder<PointGroupTemplate> builder)
    {
        base.Configure(builder);

        builder.Property(x => x.Definition).HasColumnType("jsonb").IsRequired();
    }
}

/// <summary>
/// A group node of a template definition tree. The jsonb document itself is the root node: its name is
/// optional and not used - the applied root group takes its name from the apply request - while every
/// nested group must have a non-empty name, unique within its parent group.
/// </summary>
public class TemplateGroup
{
    public string Name { get; set; }    // nullable annotations are not enabled in this project; null means "not set"

    public string Description { get; set; }

    public List<TemplatePoint> Points { get; set; } = new List<TemplatePoint>();

    public List<TemplateGroup> Groups { get; set; } = new List<TemplateGroup>();

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Type-safely parses a template definition jsonb document into its root <see cref="TemplateGroup"/> node.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the document doesn't deserialize into a valid template tree
    /// </exception>
    public static TemplateGroup Parse(JsonDocument definition)
    {
        TemplateGroup root;
        try
        {
            root = definition.RootElement.Deserialize<TemplateGroup>(SerializerOptions)
                ?? throw new JsonException("The definition is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Invalid template definition: {ex.Message}", ex);
        }

        Validate(root, isRoot: true, path: "root");
        return root;
    }

    /// <summary>
    /// Recursively validates a node: nested groups and points must have non-empty names, unique within
    /// their parent group. Child group names and point names share one namespace, since they form
    /// point paths ("Group/.../Name") together.
    /// </summary>
    private static void Validate(TemplateGroup node, bool isRoot, string path)
    {
        if (!isRoot && string.IsNullOrWhiteSpace(node.Name))
            throw new InvalidOperationException($"Template group at '{path}' must have a non-empty name.");

        var memberNames = new HashSet<string>();

        for (var i = 0; i < node.Groups.Count; i++)
        {
            var group = node.Groups[i];
            Validate(group, isRoot: false, $"{path}.groups[{i}]");
            if (!memberNames.Add(group.Name!))
                throw new InvalidOperationException($"Duplicate group name '{group.Name}' under '{path}'");
        }

        for (var i = 0; i < node.Points.Count; i++)
        {
            var point = node.Points[i];
            if (string.IsNullOrWhiteSpace(point.Name))
                throw new InvalidOperationException($"Template point at '{path}.points[{i}]' must have a non-empty name.");
            if (!memberNames.Add(point.Name))
                throw new InvalidOperationException($"Duplicate name '{point.Name}' under '{path}': child groups and points must be uniquely named within the same group");
        }
    }
}

/// <summary>
/// A data point node of a template definition tree. A materialized point starts without a value;
/// a template defines structure, not runtime state.
/// </summary>
public class TemplatePoint
{
    public string Name { get; set; }

    public string Description { get; set; }
}
